from __future__ import annotations

import gzip
import json
import math
from pathlib import Path
from typing import Any, Iterable


ANALYSIS_SCHEMA_VERSION = 1
SPEED_BANDS = (
    (0.0, 2.0, "0–2 counts/ms"),
    (2.0, 5.0, "2–5 counts/ms"),
    (5.0, 10.0, "5–10 counts/ms"),
    (10.0, 20.0, "10–20 counts/ms"),
    (20.0, float("inf"), "20+ counts/ms"),
)


class _AxisAccumulator:
    """Bounded-memory signed movement and timing metrics for one axis."""

    def __init__(self, *, dpi: int | None = None) -> None:
        self.dpi = dpi
        self.samples = 0
        self.timed_samples = 0
        self.delta_counts = 0
        self.absolute_delta_counts = 0
        self.positive_sample_count = 0
        self.negative_sample_count = 0
        self.zero_sample_count = 0
        self.direction_reversal_count = 0
        self._previous_sign: int | None = None
        self._previous_velocity: float | None = None
        self._previous_acceleration: float | None = None
        self.active_time_ms = 0.0
        self.speed_time_sum = 0.0
        self.max_abs_speed = 0.0
        self._speed_histogram = [0] * 8193
        self._speed_histogram_step = 0.5
        self.speed_histogram_overflow_samples = 0
        self.acceleration_sq_sum = 0.0
        self.acceleration_count = 0
        self.acceleration_abs_max = 0.0
        self.jerk_sq_sum = 0.0
        self.jerk_count = 0
        self.jerk_abs_max = 0.0

    def add(self, delta: int, dt_ms: float, *, timing_valid: bool) -> None:
        value = int(delta)
        self.samples += 1
        self.delta_counts += value
        self.absolute_delta_counts += abs(value)
        if value > 0:
            self.positive_sample_count += 1
        elif value < 0:
            self.negative_sample_count += 1
        else:
            self.zero_sample_count += 1

        if not timing_valid:
            # Do not infer a sign reversal or derivative across a long idle gap.
            self._previous_sign = None
            self._previous_velocity = None
            self._previous_acceleration = None
            return

        safe_dt = max(0.001, float(dt_ms))
        sign = 1 if value > 0 else -1 if value < 0 else None
        if sign is not None:
            if self._previous_sign is not None and sign != self._previous_sign:
                self.direction_reversal_count += 1
            self._previous_sign = sign

        velocity = value / safe_dt
        speed = abs(velocity)
        self.timed_samples += 1
        self.active_time_ms += safe_dt
        self.speed_time_sum += speed * safe_dt
        self.max_abs_speed = max(self.max_abs_speed, speed)
        speed_bin = min(
            len(self._speed_histogram) - 1,
            int(speed / self._speed_histogram_step),
        )
        self._speed_histogram[speed_bin] += 1
        if speed_bin == len(self._speed_histogram) - 1:
            self.speed_histogram_overflow_samples += 1

        if self._previous_velocity is not None:
            acceleration = (velocity - self._previous_velocity) / safe_dt
            self.acceleration_sq_sum += acceleration * acceleration
            self.acceleration_count += 1
            self.acceleration_abs_max = max(
                self.acceleration_abs_max, abs(acceleration)
            )
            if self._previous_acceleration is not None:
                jerk = (acceleration - self._previous_acceleration) / safe_dt
                self.jerk_sq_sum += jerk * jerk
                self.jerk_count += 1
                self.jerk_abs_max = max(self.jerk_abs_max, abs(jerk))
            self._previous_acceleration = acceleration
        else:
            self._previous_acceleration = 0.0
        self._previous_velocity = velocity

    def result(self) -> dict[str, Any]:
        mean_speed = (
            self.speed_time_sum / self.active_time_ms
            if self.active_time_ms > 0 else None
        )
        p95_speed = (
            _histogram_percentile(
                self._speed_histogram,
                self._speed_histogram_step,
                self.timed_samples,
                0.95,
            )
            if self.timed_samples else None
        )
        result = {
            "sample_count": self.samples,
            "timed_sample_count": self.timed_samples,
            "delta_counts": self.delta_counts,
            "absolute_delta_counts": self.absolute_delta_counts,
            "positive_sample_count": self.positive_sample_count,
            "negative_sample_count": self.negative_sample_count,
            "zero_sample_count": self.zero_sample_count,
            "direction_reversal_count": self.direction_reversal_count,
            "active_movement_time_ms": round(self.active_time_ms, 3),
            "mean_abs_speed_counts_ms": round(mean_speed, 4) if mean_speed is not None else None,
            "p95_abs_speed_counts_ms": round(p95_speed, 4) if p95_speed is not None else None,
            "max_abs_speed_counts_ms": round(self.max_abs_speed, 4) if self.timed_samples else None,
            "speed_histogram_overflow_samples": self.speed_histogram_overflow_samples,
            "acceleration_rms_counts_ms2": (
                round(math.sqrt(self.acceleration_sq_sum / self.acceleration_count), 5)
                if self.acceleration_count else None
            ),
            "max_abs_acceleration_counts_ms2": (
                round(self.acceleration_abs_max, 5) if self.acceleration_count else None
            ),
            "jerk_rms_counts_ms3": (
                round(math.sqrt(self.jerk_sq_sum / self.jerk_count), 5)
                if self.jerk_count else None
            ),
            "max_abs_jerk_counts_ms3": (
                round(self.jerk_abs_max, 5) if self.jerk_count else None
            ),
        }
        if self.dpi and self.dpi > 0:
            result["absolute_path_cm"] = round(
                self.absolute_delta_counts * 2.54 / self.dpi, 4
            )
            result["net_displacement_cm"] = round(
                abs(self.delta_counts) * 2.54 / self.dpi, 4
            )
        return result


class _ChannelAccumulator:
    def __init__(self, *, dpi: int | None = None, jitter_tau_ms: float = 30.0) -> None:
        self.dpi = dpi
        self.jitter_tau_ms = max(1.0, float(jitter_tau_ms))
        self.samples = 0
        self.timed_samples = 0
        self.axis_x = _AxisAccumulator(dpi=dpi)
        self.axis_y = _AxisAccumulator(dpi=dpi)
        self.sum_dx = 0
        self.sum_dy = 0
        self.sum_abs_x = 0
        self.sum_abs_y = 0
        self.path_counts = 0.0
        self.net_counts_x = 0
        self.net_counts_y = 0
        self.active_time_ms = 0.0
        self.speed_time_sum = 0.0
        self.speed_max = 0.0
        # Fixed-size histogram spans 0–4096 counts/ms at 0.5-count/ms resolution.
        # The final bin is an explicit overflow bucket rather than silently
        # clipping common high-DPI/high-speed movement at 200 counts/ms.
        self._speed_histogram = [0] * 8193
        self._speed_histogram_step = 0.5
        self.acceleration_sq_sum = 0.0
        self.acceleration_count = 0
        self.acceleration_abs_max = 0.0
        self.jerk_sq_sum = 0.0
        self.jerk_count = 0
        self.jerk_abs_max = 0.0
        self.direction_change_sum = 0.0
        self.direction_change_count = 0
        self.direction_reversals = 0
        self._previous_speed: float | None = None
        self._previous_acceleration: float | None = None
        self._previous_vector: tuple[float, float] | None = None
        self._smoothed_vx: float | None = None
        self._smoothed_vy: float | None = None
        self._jitter_sq_time_sum = 0.0
        self._jitter_time_ms = 0.0
        self._mean_abs_velocity_time_sum = 0.0
        self._mean_abs_velocity_time_ms = 0.0
        self.speed_histogram_overflow_samples = 0

    def add(
        self,
        dx: int,
        dy: int,
        dt_ms: float,
        *,
        timing_valid: bool = True,
    ) -> tuple[float | None, float]:
        x = int(dx)
        y = int(dy)
        magnitude = math.hypot(x, y)

        self.samples += 1
        self.axis_x.add(x, dt_ms, timing_valid=timing_valid)
        self.axis_y.add(y, dt_ms, timing_valid=timing_valid)
        self.sum_dx += x
        self.sum_dy += y
        self.net_counts_x += x
        self.net_counts_y += y
        self.sum_abs_x += abs(x)
        self.sum_abs_y += abs(y)
        self.path_counts += magnitude

        speed: float | None = None
        if timing_valid:
            safe_dt = max(0.001, float(dt_ms))
            speed = magnitude / safe_dt
            self.timed_samples += 1
            self.active_time_ms += safe_dt
            self.speed_time_sum += speed * safe_dt
            self.speed_max = max(self.speed_max, speed)
            speed_bin = min(
                len(self._speed_histogram) - 1,
                int(speed / self._speed_histogram_step),
            )
            self._speed_histogram[speed_bin] += 1
            if speed_bin == len(self._speed_histogram) - 1:
                self.speed_histogram_overflow_samples += 1

            acceleration = 0.0
            if self._previous_speed is not None:
                acceleration = (speed - self._previous_speed) / safe_dt
                self.acceleration_sq_sum += acceleration * acceleration
                self.acceleration_count += 1
                self.acceleration_abs_max = max(
                    self.acceleration_abs_max, abs(acceleration)
                )
                if self._previous_acceleration is not None:
                    jerk = (acceleration - self._previous_acceleration) / safe_dt
                    self.jerk_sq_sum += jerk * jerk
                    self.jerk_count += 1
                    self.jerk_abs_max = max(self.jerk_abs_max, abs(jerk))
            self._previous_speed = speed
            self._previous_acceleration = acceleration

            vx = x / safe_dt
            vy = y / safe_dt
            if self._smoothed_vx is None or self._smoothed_vy is None:
                self._smoothed_vx, self._smoothed_vy = vx, vy
            else:
                alpha = 1.0 - math.exp(-safe_dt / self.jitter_tau_ms)
                self._smoothed_vx += alpha * (vx - self._smoothed_vx)
                self._smoothed_vy += alpha * (vy - self._smoothed_vy)
            residual = math.hypot(vx - self._smoothed_vx, vy - self._smoothed_vy)
            self._jitter_sq_time_sum += residual * residual * safe_dt
            self._jitter_time_ms += safe_dt
            self._mean_abs_velocity_time_sum += speed * safe_dt
            self._mean_abs_velocity_time_ms += safe_dt
        else:
            # The delta still contributes to distance and direction, but an
            # inter-event gap cannot be treated as the movement packet duration.
            # Reset time derivatives so speed/acceleration do not bridge idle gaps.
            self._previous_speed = None
            self._previous_acceleration = None
            self._previous_vector = None
            self._smoothed_vx = None
            self._smoothed_vy = None

        if magnitude > 0:
            vector = (float(x), float(y))
            if self._previous_vector is not None:
                px, py = self._previous_vector
                previous_magnitude = math.hypot(px, py)
                if previous_magnitude > 1.0 and magnitude > 1.0:
                    dot = px * x + py * y
                    cosine = max(-1.0, min(1.0, dot / (previous_magnitude * magnitude)))
                    angle = math.degrees(math.acos(cosine))
                    self.direction_change_sum += angle
                    self.direction_change_count += 1
                    if angle >= 120.0:
                        self.direction_reversals += 1
            self._previous_vector = vector

        return speed, magnitude

    def result(self) -> dict[str, Any]:
        net = math.hypot(self.net_counts_x, self.net_counts_y)
        path_efficiency = min(1.0, net / self.path_counts) if self.path_counts > 0 else None
        mean_speed = (
            self.speed_time_sum / self.active_time_ms
            if self.active_time_ms > 0 else None
        )
        p95_speed = (
            _histogram_percentile(
                self._speed_histogram,
                self._speed_histogram_step,
                self.timed_samples,
                0.95,
            )
            if self.timed_samples else None
        )
        jitter_rms = (
            math.sqrt(self._jitter_sq_time_sum / self._jitter_time_ms)
            if self._jitter_time_ms > 0 else None
        )
        mean_abs_velocity = (
            self._mean_abs_velocity_time_sum / self._mean_abs_velocity_time_ms
            if self._mean_abs_velocity_time_ms > 0 else 0.0
        )
        jitter_percent = (
            jitter_rms / mean_abs_velocity * 100.0
            if jitter_rms is not None and mean_abs_velocity > 0 else None
        )
        result = {
            "sample_count": self.samples,
            "timed_sample_count": self.timed_samples,
            "delta_counts": {"x": self.sum_dx, "y": self.sum_dy},
            "absolute_delta_counts": {"x": self.sum_abs_x, "y": self.sum_abs_y},
            "axis_metrics": {
                "x": self.axis_x.result(),
                "y": self.axis_y.result(),
            },
            "path_distance_counts": round(self.path_counts, 3),
            "net_displacement_counts": round(net, 3),
            "path_efficiency": round(path_efficiency, 5) if path_efficiency is not None else None,
            "active_movement_time_ms": round(self.active_time_ms, 3),
            "mean_speed_counts_ms": round(mean_speed, 4) if mean_speed is not None else None,
            "p95_speed_counts_ms": round(p95_speed, 4) if p95_speed is not None else None,
            "p95_speed_histogram_saturated": bool(
                p95_speed is not None and p95_speed >= len(self._speed_histogram) * self._speed_histogram_step - self._speed_histogram_step / 2
            ),
            "speed_histogram_overflow_samples": self.speed_histogram_overflow_samples,
            "max_speed_counts_ms": round(self.speed_max, 4) if self.timed_samples else None,
            "acceleration_rms_counts_ms2": (
                round(math.sqrt(self.acceleration_sq_sum / self.acceleration_count), 5)
                if self.acceleration_count else None
            ),
            "max_abs_acceleration_counts_ms2": (
                round(self.acceleration_abs_max, 5) if self.acceleration_count else None
            ),
            "jerk_rms_counts_ms3": (
                round(math.sqrt(self.jerk_sq_sum / self.jerk_count), 5)
                if self.jerk_count else None
            ),
            "max_abs_jerk_counts_ms3": round(self.jerk_abs_max, 5) if self.jerk_count else None,
            "mean_direction_change_deg": (
                round(self.direction_change_sum / self.direction_change_count, 3)
                if self.direction_change_count else None
            ),
            "direction_reversal_count": self.direction_reversals,
            "high_frequency_velocity_residual_rms_counts_ms": (
                round(jitter_rms, 5) if jitter_rms is not None else None
            ),
            "high_frequency_velocity_residual_percent": (
                round(jitter_percent, 3) if jitter_percent is not None else None
            ),
            "high_frequency_metric_note": (
                "Low-pass velocity residual proxy; not target-relative jitter or aim error."
            ),
            "timing_note": (
                "Samples after the first packet and after long inter-event gaps are excluded "
                "from speed/acceleration statistics, but their movement deltas remain in path totals."
            ),
        }
        if self.dpi and self.dpi > 0:
            result["path_distance_cm"] = round(self.path_counts * 2.54 / self.dpi, 4)
            result["path_distance_mm"] = round(self.path_counts * 25.4 / self.dpi, 3)
            result["net_displacement_cm"] = round(net * 2.54 / self.dpi, 4)
            result["net_displacement_mm"] = round(net * 25.4 / self.dpi, 3)
            result["mean_speed_cm_s"] = (
                round(mean_speed * 1000.0 * 2.54 / self.dpi, 3)
                if mean_speed is not None else None
            )
            result["max_speed_cm_s"] = (
                round(self.speed_max * 1000.0 * 2.54 / self.dpi, 3)
                if self.timed_samples else None
            )
        return result


def _histogram_percentile(
    histogram: list[int], step: float, sample_count: int, fraction: float
) -> float:
    if sample_count <= 0:
        return 0.0
    target = max(1, int(math.ceil(sample_count * fraction)))
    cumulative = 0
    for index, count in enumerate(histogram):
        cumulative += count
        if cumulative >= target:
            return (index + 0.5) * step
    return len(histogram) * step


def _speed_band(speed: float) -> str:
    for lower, upper, label in SPEED_BANDS:
        if lower <= speed < upper:
            return label
    return SPEED_BANDS[-1][2]


def analyze_telemetry_rows(
    rows: Iterable[dict[str, Any]],
    *,
    dpi: int,
    expected_sample_count: int | None = None,
    physical_input_user_confirmed: bool = False,
) -> dict[str, Any]:
    input_metrics = _ChannelAccumulator(dpi=dpi)
    output_metrics = _ChannelAccumulator()
    input_samples = 0
    total_samples = 0
    input_speed_gain: dict[str, dict[str, float]] = {
        label: {"input_path_counts": 0.0, "output_path_counts": 0.0, "samples": 0.0}
        for _, _, label in SPEED_BANDS
    }
    previous_timestamp: int | None = None
    observed_device_paths: set[str] = set()
    foreground_process_counts: dict[str, int] = {}
    previous_foreground_pid: str | None = None
    foreground_switch_count = 0
    physical_input_device_paths: set[str] = set()
    paired_output_path_counts = 0.0
    paired_output_abs = {"x": 0.0, "y": 0.0}
    axis_input_abs = {"x": 0.0, "y": 0.0}

    for row in rows:
        if not isinstance(row, dict):
            continue
        total_samples += 1
        device_path = row.get("device_path")
        if device_path:
            observed_device_paths.add(str(device_path))
        foreground_pid = row.get("foreground_process_id")
        if foreground_pid is not None:
            foreground_key = str(int(foreground_pid))
            foreground_process_counts[foreground_key] = (
                foreground_process_counts.get(foreground_key, 0) + 1
            )
            if previous_foreground_pid is not None and foreground_key != previous_foreground_pid:
                foreground_switch_count += 1
            previous_foreground_pid = foreground_key
        timestamp = int(row.get("timestamp_ns") or 0)
        dt_ms = float(row.get("dt_ms") or 0.0)
        if dt_ms <= 0 and previous_timestamp is not None and timestamp > previous_timestamp:
            dt_ms = (timestamp - previous_timestamp) / 1_000_000.0
        if dt_ms <= 0:
            dt_ms = 1.0
        previous_timestamp = timestamp or previous_timestamp

        out_x = int(row.get("output_dx", row.get("dx", 0)) or 0)
        out_y = int(row.get("output_dy", row.get("dy", 0)) or 0)
        timing_valid = bool(row.get("timing_valid", True))
        out_speed, out_path = output_metrics.add(
            out_x, out_y, dt_ms, timing_valid=timing_valid
        )

        input_x = row.get("physical_dx")
        input_y = row.get("physical_dy")
        if input_x is None or input_y is None:
            continue
        in_x = int(input_x)
        in_y = int(input_y)
        input_samples += 1
        if device_path:
            physical_input_device_paths.add(str(device_path))
        paired_output_path_counts += out_path
        paired_output_abs["x"] += abs(out_x)
        paired_output_abs["y"] += abs(out_y)
        in_speed, in_path = input_metrics.add(
            in_x, in_y, dt_ms, timing_valid=timing_valid
        )
        axis_input_abs["x"] += abs(in_x)
        axis_input_abs["y"] += abs(in_y)
        if in_path > 0 and in_speed is not None:
            band = input_speed_gain[_speed_band(in_speed)]
            band["input_path_counts"] += in_path
            band["output_path_counts"] += out_path
            band["samples"] += 1

    coverage = input_samples / total_samples if total_samples else 0.0
    input_available = input_samples > 0 and physical_input_user_confirmed
    input_result = input_metrics.result() if input_available else None
    output_result = output_metrics.result()
    sample_count_matches = (
        total_samples == expected_sample_count
        if expected_sample_count is not None else None
    )

    speed_bands = {}
    for label, values in input_speed_gain.items():
        input_path = values["input_path_counts"]
        speed_bands[label] = {
            "sample_count": int(values["samples"]),
            "input_path_counts": round(input_path, 3),
            "output_path_counts": round(values["output_path_counts"], 3),
            "output_to_input_path_ratio": (
                round(values["output_path_counts"] / input_path, 5)
                if input_path > 0 else None
            ),
        }

    transform = None
    if input_available:
        input_path = float(input_result["path_distance_counts"])
        transform = {
            "paired_sample_count": input_samples,
            "paired_output_path_counts": round(paired_output_path_counts, 3),
            "overall_output_to_input_path_ratio": (
                round(paired_output_path_counts / input_path, 5) if input_path > 0 else None
            ),
            "x_absolute_counts_ratio": (
                round(paired_output_abs["x"] / axis_input_abs["x"], 5)
                if axis_input_abs["x"] > 0 else None
            ),
            "y_absolute_counts_ratio": (
                round(paired_output_abs["y"] / axis_input_abs["y"], 5)
                if axis_input_abs["y"] > 0 else None
            ),
            "speed_band_path_ratios": speed_bands,
            "interpretation": (
                "Observed post-driver path divided by the original input path. "
                "This is an empirical packet-path ratio, not the driver's exact instantaneous sensitivity."
            ),
        }

    return {
        "schema_version": ANALYSIS_SCHEMA_VERSION,
        "data_quality": {
            "total_output_samples": total_samples,
            "physical_input_samples": input_samples,
            "physical_input_coverage_fraction": round(coverage, 5),
            "expected_sample_count": expected_sample_count,
            "sample_count_matches_expected": (
                total_samples == expected_sample_count if expected_sample_count is not None else None
            ),
            "unique_device_path_count": len(observed_device_paths),
            "physical_input_device_count": len(physical_input_device_paths),
            "multiple_physical_input_devices": len(physical_input_device_paths) > 1,
            "physical_input_user_confirmed": bool(physical_input_user_confirmed),
            "status": (
                "incomplete_dual_channel"
                if input_available and sample_count_matches is False
                else "mixed_device_input"
                if input_available and len(physical_input_device_paths) > 1
                else "verified_dual_channel"
                if input_available and coverage >= 0.999
                else "partial_dual_channel"
                if input_available
                else "output_only"
            ),
            "warning": (
                "Multiple physical input devices contributed to this session; their movement is combined."
                if input_available and len(physical_input_device_paths) > 1 else
                "The raw packet count does not match the recorder's received-sample count; results may be incomplete."
                if input_available and sample_count_matches is False else
                None if input_available and coverage >= 0.999 else
                "Physical input coverage is partial; only trusted matching-device samples are included."
                if input_available else
                "Original physical input was not trusted. Output-channel movement cannot be treated as hand movement."
            ),
        },
        "physical_hand_input": input_result,
        "post_accel_output": output_result,
        "observed_acceleration_response": transform,
        "foreground_context": {
            "process_sample_counts": foreground_process_counts,
            "unique_process_count": len(foreground_process_counts),
            "observed_focus_switch_count": foreground_switch_count,
            "sampling_note": (
                "Foreground PID is sampled by a lightweight 50 ms timer and attached to mouse packets; "
                "a focus change may therefore be attributed within approximately one timer interval."
            ),
        },
        "movement_only_diagnostics": {
            "input_direction_reversals": (
                input_result["direction_reversal_count"] if input_result else None
            ),
            "output_direction_reversals": output_result["direction_reversal_count"],
            "input_high_frequency_variation_percent": (
                input_result["high_frequency_velocity_residual_percent"] if input_result else None
            ),
            "output_high_frequency_variation_percent": output_result["high_frequency_velocity_residual_percent"],
            "aim_quality_status": "not_measured",
            "reason": (
                "Target position, crosshair position, shot/hit events, and target motion are not present in this recording."
            ),
        },
        "aim_performance": {
            "available": False,
            "overshoot": None,
            "undershoot": None,
            "endpoint_error": None,
            "hit_rate": None,
            "tracking_error": None,
            "tracking_lag": None,
            "time_on_target": None,
            "recoil_control_error": None,
            "reason": "No target/environment event stream has been integrated yet.",
        },
        "optimization": {
            "status": "awaiting_task_performance_data",
            "automatic_parameter_recommendations": [],
            "reason": (
                "Movement telemetry describes hand motion and the driver's output, but cannot identify which profile aims better without target-relative outcomes."
            ),
        },
        "limitations": [
            "Physical input is only available when Raw Accel setExtraInfo is enabled for the matching device, applied in the driver, and explicitly confirmed by the user.",
            "Raw Accel packs original X/Y into signed 16-bit values in ExtraInformation; deltas outside the signed 16-bit range are truncated by that upstream interface.",
            "Speed, acceleration, jerk, reversals and the high-frequency variation proxy are derived from packet arrival timing; they are not target-relative aim metrics.",
            "The output-to-input ratio is empirical over packets and can be affected by integer rounding, driver carry, filtering, and packet grouping.",
            "Overshoot, undershoot, target hit rate, tracking error and recoil performance require timestamped environment labels.",
        ],
    }


def analyze_telemetry_file(
    telemetry_path: str | Path,
    *,
    dpi: int,
    expected_sample_count: int | None = None,
    physical_input_user_confirmed: bool = False,
) -> dict[str, Any]:
    path = Path(telemetry_path)
    with gzip.open(path, "rt", encoding="utf-8") as handle:
        rows = (json.loads(line) for line in handle if line.strip())
        return analyze_telemetry_rows(
            rows,
            dpi=dpi,
            expected_sample_count=expected_sample_count,
            physical_input_user_confirmed=physical_input_user_confirmed,
        )
