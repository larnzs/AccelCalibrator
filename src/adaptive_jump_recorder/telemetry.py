from __future__ import annotations

import gzip
import json
import math
import queue
import threading
import time
from collections import deque
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from .calibration_math import calculate_base_cm360, mouse_counts_to_cm
from .clock_sync import monotonic_clock_info
from .environment_bridge import (
    DEFAULT_ENVIRONMENT_BRIDGE_HOST,
    DEFAULT_ENVIRONMENT_BRIDGE_PORT,
)
from .input_channels import (
    decode_rawaccel_extra_information,
    resolve_rawaccel_device_configuration,
)
from .mousepad_analysis import accumulate_segment, create_heatmap_grid, summarize_mousepad_usage
from .motion_analysis import analyze_telemetry_file
from .distance_analysis import analyze_distance_condition_files
from .rawaccel_replay import analyze_rawaccel_replay_file
from .game_input_analysis import analyze_end_to_end_input


AGGREGATE_WINDOWS_MS = (50, 100, 250, 500)
AGGREGATE_INTERVAL_NS = 50_000_000
DISTANCE_BANDS_CM = (
    (0.0, 0.05, "0–0.05 cm"),
    (0.05, 0.10, "0.05–0.10 cm"),
    (0.10, 0.25, "0.10–0.25 cm"),
    (0.25, 0.50, "0.25–0.50 cm"),
    (0.50, 1.0, "0.50–1 cm"),
    (1.0, 2.0, "1–2 cm"),
    (2.0, 5.0, "2–5 cm"),
    (5.0, 10.0, "5–10 cm"),
    (10.0, float("inf"), "10+ cm"),
)


def _empty_window_histograms() -> dict[str, dict[str, int]]:
    return {
        f"{window_ms}ms": {label: 0 for _, _, label in DISTANCE_BANDS_CM}
        for window_ms in AGGREGATE_WINDOWS_MS
    }


def _distance_band(distance_cm: float) -> str:
    value = max(0.0, float(distance_cm))
    for lower, upper, label in DISTANCE_BANDS_CM:
        if lower <= value < upper:
            return label
    return DISTANCE_BANDS_CM[-1][2]


def _dominant_band(histogram: dict[str, int]) -> str | None:
    if not histogram or max(histogram.values(), default=0) == 0:
        return None
    return max(histogram, key=histogram.get)


def _build_turn_calibration(
    metadata: "SessionMetadata",
    rawaccel_snapshot: dict[str, Any] | None,
    device_configs_by_path: dict[str, dict[str, Any]],
) -> dict[str, Any]:
    """Build a transparent unaccelerated cm/360 baseline or explain missing inputs."""
    snapshot = rawaccel_snapshot if isinstance(rawaccel_snapshot, dict) else {}
    output_dpi = snapshot.get("output_dpi")
    device_dpi: float | None = None
    normalization_source = "unresolved"

    if len(device_configs_by_path) == 1:
        resolved = next(iter(device_configs_by_path.values()))
        if resolved.get("resolved"):
            try:
                device_dpi = float(resolved.get("dpi") or 0.0)
                normalization_source = str(resolved.get("source") or "matched_device")
            except (TypeError, ValueError):
                device_dpi = None
    elif len(device_configs_by_path) == 0 and not (snapshot.get("devices") or []):
        default_config = snapshot.get("default_device_config") or {}
        try:
            device_dpi = float(default_config.get("dpi") or 0.0)
            normalization_source = "default_device_config"
        except (TypeError, ValueError):
            device_dpi = None
    elif len(device_configs_by_path) > 1:
        normalization_source = "multiple_mouse_devices"
    else:
        normalization_source = "per_device_mapping_not_resolved"

    game_sensitivity = metadata.game_sensitivity
    game_yaw = metadata.game_yaw_deg_per_count
    missing: list[str] = []
    if game_sensitivity is None or float(game_sensitivity) <= 0:
        missing.append("game sensitivity")
    if game_yaw is None or float(game_yaw) <= 0:
        missing.append("game yaw (degrees per count)")
    if output_dpi is None or float(output_dpi) <= 0:
        missing.append("Raw Accel Output DPI")
    if device_dpi is None:
        missing.append("matched Raw Accel device DPI normalization")
    if not metadata.mouse_dpi or metadata.mouse_dpi <= 0:
        missing.append("hardware mouse DPI")

    baseline = None
    if not missing:
        try:
            baseline = calculate_base_cm360(
                metadata.mouse_dpi,
                float(game_sensitivity),
                float(game_yaw),
                rawaccel_output_dpi=float(output_dpi),
                rawaccel_device_dpi=device_dpi or 0.0,
            )
        except (TypeError, ValueError) as exc:
            missing.append(str(exc))

    return {
        "available": baseline is not None,
        "model": "unaccelerated_base_sensitivity",
        "hardware_dpi": metadata.mouse_dpi,
        "game_sensitivity": game_sensitivity,
        "game_yaw_deg_per_count": game_yaw,
        "rawaccel_output_dpi": output_dpi,
        "rawaccel_device_dpi": device_dpi,
        "rawaccel_device_dpi_source": normalization_source,
        "base_cm360": baseline.get("cm_per_360") if baseline else None,
        "base_mm360": baseline.get("mm_per_360") if baseline else None,
        "effective_output_dpi": baseline.get("effective_output_dpi") if baseline else None,
        "rawaccel_output_multiplier": baseline.get("rawaccel_output_multiplier") if baseline else None,
        "rawaccel_device_normalization_factor": (
            baseline.get("rawaccel_device_normalization_factor") if baseline else None
        ),
        "acceleration_multiplier_assumed": 1.0,
        "missing_inputs": missing,
        "note": (
            "This is the no-acceleration baseline only. A Raw Accel Jump/LUT curve changes effective "
            "cm/360 as input speed changes; use the per-distance empirical speed-band ratios for those values. "
            "The game sensitivity, yaw, hardware DPI, profile Output DPI and matched device DPI setting must be correct."
        ),
    }


@dataclass(slots=True)
class MouseSample:
    timestamp_ns: int
    device_handle: str | None
    elapsed_s: float
    dt_ms: float
    timing_valid: bool
    dx: int
    dy: int
    speed_counts_ms: float
    speed_cm_s: float | None
    step_distance_cm: float | None
    step_distance_mm: float | None
    acceleration_counts_ms2: float
    jerk_counts_ms3: float
    angle_deg: float | None
    direction_change_deg: float | None
    mousepad_x_cm: float | None = None
    mousepad_y_cm: float | None = None
    output_dx: int = 0
    output_dy: int = 0
    physical_dx: int | None = None
    physical_dy: int | None = None
    candidate_physical_dx: int | None = None
    candidate_physical_dy: int | None = None
    rawaccel_extra_information: int | None = None
    device_path: str | None = None
    foreground_process_id: int | None = None
    physical_input_source: str = "unavailable"
    input_speed_counts_ms: float | None = None
    input_speed_cm_s: float | None = None
    input_acceleration_counts_ms2: float | None = None
    input_jerk_counts_ms3: float | None = None
    input_angle_deg: float | None = None
    input_direction_change_deg: float | None = None
    physical_step_distance_cm: float | None = None
    physical_step_distance_mm: float | None = None
    output_step_distance_counts: float = 0.0


@dataclass(slots=True)
class SessionMetadata:
    session_id: str
    started_at_utc: str
    application_name: str | None
    executable: str | None
    process_id: int | None
    mouse_dpi: int
    polling_rate_hz: int | None
    rawaccel_driver_detected: bool
    rawaccel_driver_version: str | None
    rawaccel_config_path: str | None
    rawaccel_config_snapshot: dict[str, Any] | None
    capture_method: str = (
        "Windows Raw Input post-driver deltas; optional Raw Accel setExtraInfo "
        "signed-16-bit original input channel."
    )
    notes: str = (
        "Physical hand input is only trusted when Raw Accel setExtraInfo is configured "
        "for the matching device, applied in the driver, and explicitly confirmed. "
        "Post-driver output is always stored separately. No keyboard, click, screen, "
        "or game-memory capture; target-relative aim outcomes require a future environment event stream."
    )
    mousepad_width_cm: float | None = None
    mousepad_height_cm: float | None = None
    mousepad_start_x_cm: float | None = None
    mousepad_start_y_cm: float | None = None
    rawaccel_extra_info_user_confirmed: bool = False
    game_sensitivity: float | None = None
    game_yaw_deg_per_count: float | None = 0.022
    target_distance_min_m: int = 1
    target_distance_max_m: int = 100
    target_distance_step_m: int = 1
    rawaccel_settings_file_sha256: str | None = None
    rawaccel_selected_profile_snapshot_sha256: str | None = None
    clock_domain: str | None = None
    clock_frequency_hz: int | None = None
    clock_timestamp_unit: str = "nanoseconds"
    cross_process_clock_comparable: bool = False
    started_at_monotonic_ns: int | None = None


def calculate_sample_metrics(
    dx: int,
    dy: int,
    dt_ms: float,
    previous_speed: float | None = None,
    previous_acceleration: float | None = None,
    previous_angle: float | None = None,
) -> dict[str, float | None]:
    """Calculate packet-level motion metrics using counts and milliseconds."""
    safe_dt = max(float(dt_ms), 1e-6)
    speed = math.hypot(dx, dy) / safe_dt
    acceleration = 0.0 if previous_speed is None else (speed - previous_speed) / safe_dt
    jerk = (
        0.0
        if previous_acceleration is None
        else (acceleration - previous_acceleration) / safe_dt
    )
    angle = math.degrees(math.atan2(dy, dx)) if dx or dy else None

    direction_change = None
    if angle is not None and previous_angle is not None:
        raw_delta = (angle - previous_angle + 180.0) % 360.0 - 180.0
        direction_change = abs(raw_delta)

    return {
        "speed_counts_ms": speed,
        "acceleration_counts_ms2": acceleration,
        "jerk_counts_ms3": jerk,
        "angle_deg": angle,
        "direction_change_deg": direction_change,
    }


class SessionRecorder:
    """Writes lossless compressed raw telemetry and lower-rate motion aggregates."""

    def __init__(self, sessions_root: Path) -> None:
        self.sessions_root = sessions_root
        self.samples: deque[MouseSample] = deque(maxlen=10000)
        self._lock = threading.Lock()
        self._queue: queue.Queue[tuple[str, dict[str, Any]] | None] = queue.Queue(maxsize=16384)
        self._writer_thread: threading.Thread | None = None
        self._raw_file = None
        self._aggregate_file = None
        self._environment_file = None
        self._session_dir: Path | None = None
        self._started_ns = 0
        self._previous_event_ns: int | None = None
        self._previous_speed: float | None = None
        self._previous_acceleration: float | None = None
        self._previous_angle: float | None = None
        self._previous_input_speed: float | None = None
        self._previous_input_acceleration: float | None = None
        self._previous_input_angle: float | None = None
        self._recording = False
        self._dropped_samples = 0
        self._dropped_aggregate_records = 0
        self._total_sample_count = 0
        self._aggregate_record_count = 0
        self._environment_event_count = 0
        self._dropped_environment_events = 0
        self._environment_event_lock = threading.Lock()
        self.current_metadata: SessionMetadata | None = None
        self._dpi = 400
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
        self._input_total_dx_counts = 0
        self._input_total_dy_counts = 0
        self._input_total_path_counts = 0.0
        self._output_total_dx_counts = 0
        self._output_total_dy_counts = 0
        self._output_total_path_counts = 0.0
        self._physical_input_sample_count = 0
        self._aggregate_samples: deque[MouseSample] = deque()
        self._last_aggregate_ns: int | None = None
        self._window_histograms = _empty_window_histograms()
        self._pad_width_cm: float | None = None
        self._pad_height_cm: float | None = None
        self._pad_grid: list[list[float]] | None = None
        self._pad_start_x_cm: float | None = None
        self._pad_start_y_cm: float | None = None
        self._pad_position_x_cm: float | None = None
        self._pad_position_y_cm: float | None = None
        self._pad_mapped_path_distance_cm = 0.0
        self._rawaccel_device_config_by_path: dict[str, dict[str, Any]] = {}
        self._linked_game_sessions: dict[str, dict[str, Any]] = {}

    @property
    def recording(self) -> bool:
        return self._recording

    @property
    def dropped_samples(self) -> int:
        return self._dropped_samples

    @property
    def dropped_aggregate_records(self) -> int:
        return self._dropped_aggregate_records

    @property
    def total_sample_count(self) -> int:
        return self._total_sample_count

    @property
    def aggregate_record_count(self) -> int:
        return self._aggregate_record_count

    @property
    def session_dir(self) -> Path | None:
        return self._session_dir

    @property
    def total_path_distance_cm(self) -> float:
        return self._total_path_distance_cm

    @property
    def net_displacement_cm(self) -> float:
        return mouse_counts_to_cm(self._total_dx_counts, self._total_dy_counts, self._dpi)

    @property
    def physical_input_sample_count(self) -> int:
        return self._physical_input_sample_count

    @property
    def physical_input_available(self) -> bool:
        return self._physical_input_sample_count > 0

    @property
    def output_path_counts(self) -> float:
        return self._output_total_path_counts

    @property
    def dominant_50ms_band(self) -> str | None:
        return _dominant_band(self._window_histograms["50ms"])

    def start(self, metadata: SessionMetadata) -> Path:
        if self._recording:
            raise RuntimeError("A session is already recording")

        self.sessions_root.mkdir(parents=True, exist_ok=True)
        safe_stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
        self._session_dir = self.sessions_root / f"{safe_stamp}_{metadata.session_id[:8]}"
        self._session_dir.mkdir(parents=True, exist_ok=False)
        clock = monotonic_clock_info()
        metadata.clock_domain = str(clock["clock_domain"])
        metadata.clock_frequency_hz = int(clock["clock_frequency_hz"])
        metadata.clock_timestamp_unit = str(clock["clock_timestamp_unit"])
        metadata.cross_process_clock_comparable = bool(clock["cross_process_clock_comparable"])
        self._started_ns = time.perf_counter_ns()
        metadata.started_at_monotonic_ns = self._started_ns
        self._linked_game_sessions.clear()
        (self._session_dir / "session.json").write_text(
            json.dumps(asdict(metadata), indent=2, ensure_ascii=False), encoding="utf-8"
        )

        self._raw_file = gzip.open(
            self._session_dir / "telemetry.jsonl.gz",
            mode="wt",
            encoding="utf-8",
            compresslevel=1,
            newline="\n",
        )
        self._aggregate_file = (self._session_dir / "motion_aggregates.jsonl").open(
            "a", encoding="utf-8", buffering=1
        )
        self._environment_file = (self._session_dir / "environment_events.jsonl").open(
            "a", encoding="utf-8", buffering=1
        )
        self._queue = queue.Queue(maxsize=16384)
        self.samples.clear()
        self._previous_event_ns = None
        self._previous_speed = None
        self._previous_acceleration = None
        self._previous_angle = None
        self._previous_input_speed = None
        self._previous_input_acceleration = None
        self._previous_input_angle = None
        self._dropped_samples = 0
        self._dropped_aggregate_records = 0
        self._total_sample_count = 0
        self._aggregate_record_count = 0
        with self._environment_event_lock:
            self._environment_event_count = 0
            self._dropped_environment_events = 0
        self._dpi = max(1, int(metadata.mouse_dpi))
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
        self._input_total_dx_counts = 0
        self._input_total_dy_counts = 0
        self._input_total_path_counts = 0.0
        self._output_total_dx_counts = 0
        self._output_total_dy_counts = 0
        self._output_total_path_counts = 0.0
        self._physical_input_sample_count = 0
        self._aggregate_samples.clear()
        self._last_aggregate_ns = None
        self._window_histograms = _empty_window_histograms()
        self._pad_width_cm = None
        self._pad_height_cm = None
        self._pad_grid = None
        self._pad_start_x_cm = None
        self._pad_start_y_cm = None
        self._pad_position_x_cm = None
        self._pad_position_y_cm = None
        self._pad_mapped_path_distance_cm = 0.0
        self._rawaccel_device_config_by_path.clear()
        pad_width = metadata.mousepad_width_cm
        pad_height = metadata.mousepad_height_cm
        if (
            pad_width is not None
            and pad_height is not None
            and math.isfinite(float(pad_width))
            and math.isfinite(float(pad_height))
            and float(pad_width) > 0
            and float(pad_height) > 0
        ):
            self._pad_width_cm = float(pad_width)
            self._pad_height_cm = float(pad_height)
            self._pad_grid = create_heatmap_grid(self._pad_width_cm, self._pad_height_cm)
            start_x = metadata.mousepad_start_x_cm
            start_y = metadata.mousepad_start_y_cm
            self._pad_start_x_cm = (
                min(self._pad_width_cm, max(0.0, float(start_x)))
                if start_x is not None and math.isfinite(float(start_x))
                else self._pad_width_cm / 2.0
            )
            self._pad_start_y_cm = (
                min(self._pad_height_cm, max(0.0, float(start_y)))
                if start_y is not None and math.isfinite(float(start_y))
                else self._pad_height_cm / 2.0
            )
            self._pad_position_x_cm = self._pad_start_x_cm
            self._pad_position_y_cm = self._pad_start_y_cm
        self.current_metadata = metadata
        self._recording = True
        self._writer_thread = threading.Thread(
            target=self._writer_loop, name="telemetry-writer", daemon=True
        )
        self._writer_thread.start()
        return self._session_dir

    def add_raw_motion(
        self,
        dx: int,
        dy: int,
        timestamp_ns: int | None = None,
        device_handle: int | None = None,
        extra_information: int | None = None,
        device_path: str | None = None,
        foreground_process_id: int | None = None,
        physical_input_trusted: bool = False,
    ) -> MouseSample | None:
        """Record post-driver output and, only when trusted, original physical input.

        dx/dy are the values exposed by Windows Raw Input after the mouse class
        filter stack. Raw Accel's setExtraInfo optionally preserves the original
        signed 16-bit input pair in ulExtraInformation.
        """
        if not self._recording:
            return None
        if device_path and self.current_metadata is not None:
            path_key = str(device_path)
            if path_key not in self._rawaccel_device_config_by_path:
                self._rawaccel_device_config_by_path[path_key] = (
                    resolve_rawaccel_device_configuration(
                        self.current_metadata.rawaccel_config_snapshot,
                        path_key,
                    )
                )
        if dx == 0 and dy == 0 and (
            not physical_input_trusted or extra_information in (None, 0)
        ):
            # Do not turn arbitrary device-specific ExtraInformation values
            # into zero-motion telemetry when Raw Accel is not verified.
            return None

        now_ns = timestamp_ns or time.perf_counter_ns()
        raw_dt_ms = (
            1.0 if self._previous_event_ns is None
            else max(0.001, (now_ns - self._previous_event_ns) / 1_000_000.0)
        )
        timing_valid = self._previous_event_ns is not None and raw_dt_ms <= 100.0
        idle_gap = not timing_valid
        if timing_valid:
            dt_ms = min(max(raw_dt_ms, 0.05), 100.0)
        else:
            polling_rate = (
                self.current_metadata.polling_rate_hz
                if self.current_metadata is not None else None
            )
            dt_ms = max(0.05, 1000.0 / polling_rate) if polling_rate else 1.0
        if idle_gap:
            self._previous_speed = None
            self._previous_acceleration = None
            self._previous_angle = None
            self._previous_input_speed = None
            self._previous_input_acceleration = None
            self._previous_input_angle = None

        output_dx = int(dx)
        output_dy = int(dy)
        output_metrics = calculate_sample_metrics(
            output_dx,
            output_dy,
            dt_ms,
            self._previous_speed,
            self._previous_acceleration,
            self._previous_angle,
        )
        output_path_counts = math.hypot(output_dx, output_dy)

        candidate_x = None
        candidate_y = None
        if extra_information is not None:
            candidate_x, candidate_y = decode_rawaccel_extra_information(extra_information)

        physical_channel_valid = (
            physical_input_trusted
            and extra_information not in (None, 0)
            and candidate_x is not None
            and candidate_y is not None
        )
        physical_dx = candidate_x if physical_channel_valid else None
        physical_dy = candidate_y if physical_channel_valid else None
        input_metrics: dict[str, float | None] = {
            "speed_counts_ms": None,
            "acceleration_counts_ms2": None,
            "jerk_counts_ms3": None,
            "angle_deg": None,
            "direction_change_deg": None,
        }
        physical_step_cm = None
        physical_step_mm = None
        mousepad_x_cm = None
        mousepad_y_cm = None

        if physical_dx is not None and physical_dy is not None:
            input_metrics = calculate_sample_metrics(
                physical_dx,
                physical_dy,
                dt_ms,
                self._previous_input_speed,
                self._previous_input_acceleration,
                self._previous_input_angle,
            )
            physical_step_cm = mouse_counts_to_cm(physical_dx, physical_dy, self._dpi)
            physical_step_mm = physical_step_cm * 10.0
            if (
                self._pad_grid is not None
                and self._pad_width_cm is not None
                and self._pad_height_cm is not None
                and self._pad_position_x_cm is not None
                and self._pad_position_y_cm is not None
            ):
                next_x_cm = self._pad_position_x_cm + physical_dx * 2.54 / self._dpi
                next_y_cm = self._pad_position_y_cm + physical_dy * 2.54 / self._dpi
                mapped_cm = accumulate_segment(
                    self._pad_grid,
                    self._pad_position_x_cm,
                    self._pad_position_y_cm,
                    next_x_cm,
                    next_y_cm,
                    self._pad_width_cm,
                    self._pad_height_cm,
                    physical_step_cm,
                )
                self._pad_mapped_path_distance_cm += mapped_cm
                self._pad_position_x_cm = next_x_cm
                self._pad_position_y_cm = next_y_cm
                mousepad_x_cm = next_x_cm
                mousepad_y_cm = next_y_cm

            self._previous_input_speed = float(input_metrics["speed_counts_ms"] or 0.0)
            self._previous_input_acceleration = float(input_metrics["acceleration_counts_ms2"] or 0.0)
            if input_metrics["angle_deg"] is not None:
                self._previous_input_angle = float(input_metrics["angle_deg"])
            self._input_total_dx_counts += physical_dx
            self._input_total_dy_counts += physical_dy
            self._input_total_path_counts += math.hypot(physical_dx, physical_dy)
            self._total_dx_counts += physical_dx
            self._total_dy_counts += physical_dy
            self._total_path_distance_cm += physical_step_cm
            self._physical_input_sample_count += 1
        else:
            # A missing physical channel breaks derivative continuity.
            self._previous_input_speed = None
            self._previous_input_acceleration = None
            self._previous_input_angle = None

        elapsed_s = (now_ns - self._started_ns) / 1_000_000_000.0
        output_speed = float(output_metrics["speed_counts_ms"] or 0.0)
        input_speed = input_metrics["speed_counts_ms"]
        input_speed_cm_s = (
            float(input_speed) * 1000.0 * 2.54 / self._dpi
            if input_speed is not None else None
        )
        sample = MouseSample(
            timestamp_ns=now_ns,
            device_handle=(f"0x{device_handle:X}" if device_handle else None),
            elapsed_s=elapsed_s,
            dt_ms=dt_ms,
            timing_valid=timing_valid,
            # Legacy dx/dy and speed fields are explicitly the post-driver channel.
            dx=output_dx,
            dy=output_dy,
            speed_counts_ms=output_speed,
            speed_cm_s=input_speed_cm_s,
            step_distance_cm=physical_step_cm,
            step_distance_mm=physical_step_mm,
            acceleration_counts_ms2=float(output_metrics["acceleration_counts_ms2"] or 0.0),
            jerk_counts_ms3=float(output_metrics["jerk_counts_ms3"] or 0.0),
            angle_deg=output_metrics["angle_deg"],
            direction_change_deg=output_metrics["direction_change_deg"],
            mousepad_x_cm=mousepad_x_cm,
            mousepad_y_cm=mousepad_y_cm,
            output_dx=output_dx,
            output_dy=output_dy,
            physical_dx=physical_dx,
            physical_dy=physical_dy,
            candidate_physical_dx=candidate_x,
            candidate_physical_dy=candidate_y,
            rawaccel_extra_information=(
                int(extra_information) & 0xFFFFFFFF if extra_information is not None else None
            ),
            device_path=device_path,
            foreground_process_id=foreground_process_id,
            physical_input_source=(
                "rawaccel_extra_info_user_confirmed"
                if physical_dx is not None else "unverified_or_unavailable"
            ),
            input_speed_counts_ms=input_speed,
            input_speed_cm_s=input_speed_cm_s,
            input_acceleration_counts_ms2=input_metrics["acceleration_counts_ms2"],
            input_jerk_counts_ms3=input_metrics["jerk_counts_ms3"],
            input_angle_deg=input_metrics["angle_deg"],
            input_direction_change_deg=input_metrics["direction_change_deg"],
            physical_step_distance_cm=physical_step_cm,
            physical_step_distance_mm=physical_step_mm,
            output_step_distance_counts=output_path_counts,
        )

        self._previous_event_ns = now_ns
        self._previous_speed = output_speed
        self._previous_acceleration = sample.acceleration_counts_ms2
        if sample.angle_deg is not None:
            self._previous_angle = sample.angle_deg

        self._output_total_dx_counts += output_dx
        self._output_total_dy_counts += output_dy
        self._output_total_path_counts += output_path_counts
        self._aggregate_samples.append(sample)
        with self._lock:
            self.samples.append(sample)
        self._total_sample_count += 1

        try:
            self._queue.put_nowait(("raw", asdict(sample)))
        except queue.Full:
            self._dropped_samples += 1

        cutoff_ns = now_ns - 500_000_000
        while self._aggregate_samples and self._aggregate_samples[0].timestamp_ns < cutoff_ns:
            self._aggregate_samples.popleft()
        return sample

    def add_environment_event(self, event: dict[str, Any]) -> bool:
        """Queue one validated environment event for the session's JSONL event stream."""
        if not self._recording or self.current_metadata is None:
            return False
        received_ns = int(event.get("received_timestamp_ns") or time.perf_counter_ns())
        source_ns = event.get("source_timestamp_ns")
        event_record = dict(event)
        source_clock = event_record.get("clock_domain")
        source_frequency = event_record.get("clock_frequency_hz")
        same_qpc = (
            self.current_metadata.cross_process_clock_comparable
            and self.current_metadata.clock_domain == "windows_qpc"
            and source_clock == self.current_metadata.clock_domain
            and source_frequency == self.current_metadata.clock_frequency_hz
        )
        transport_latency = (
            received_ns - int(source_ns)
            if same_qpc and source_ns is not None and received_ns >= int(source_ns)
            else None
        )
        event_record.update(
            {
                "clock_comparison": "same_windows_qpc" if same_qpc else "not_comparable",
                "transport_latency_ns": transport_latency,
            }
        )
        with self._environment_event_lock:
            sequence = self._environment_event_count + 1
            event_record.update(
                {
                    "session_id": self.current_metadata.session_id,
                    "sequence": sequence,
                    "session_elapsed_s": round(
                        (received_ns - self._started_ns) / 1_000_000_000.0, 6
                    ),
                    "source_elapsed_s": (
                        round((int(source_ns) - self._started_ns) / 1_000_000_000.0, 6)
                        if source_ns is not None else None
                    ),
                }
            )
            try:
                self._queue.put_nowait(("environment", event_record))
            except queue.Full:
                self._dropped_environment_events += 1
                return False
            self._environment_event_count += 1
            if str(event_record.get("event_type", "")).startswith("game_session_"):
                self._update_linked_game_session(event_record)
        return True

    def _update_linked_game_session(self, event: dict[str, Any]) -> None:
        game_session_id = event.get("game_session_id")
        if not isinstance(game_session_id, str) or not game_session_id:
            return
        if game_session_id not in self._linked_game_sessions and len(self._linked_game_sessions) >= 64:
            return
        link = self._linked_game_sessions.setdefault(
            game_session_id,
            {
                "game_session_id": game_session_id,
                "mode_key": event.get("mode_key"),
                "session_kind": event.get("session_kind"),
                "process_id": event.get("process_id"),
                "rawaccel_profile_name": event.get("rawaccel_profile_name"),
                "rawaccel_base_sensitivity": event.get("rawaccel_base_sensitivity"),
                "clock_domain": event.get("clock_domain"),
                "clock_frequency_hz": event.get("clock_frequency_hz"),
                "first_seen_timestamp_ns": event.get("timestamp_ns"),
                "last_seen_timestamp_ns": event.get("timestamp_ns"),
                "start_timestamp_ns": None,
                "end_timestamp_ns": None,
                "start_event_seen": False,
                "end_event_seen": False,
                "end_status": None,
                "heartbeat_count": 0,
                "link_event_count": 0,
                "clock_comparable_event_count": 0,
                "clock_mismatch_event_count": 0,
                "transport_latency_samples_ns": [],
            },
        )
        timestamp = event.get("timestamp_ns")
        if isinstance(timestamp, int):
            link["first_seen_timestamp_ns"] = min(
                int(link["first_seen_timestamp_ns"] or timestamp), timestamp
            )
            link["last_seen_timestamp_ns"] = max(
                int(link["last_seen_timestamp_ns"] or timestamp), timestamp
            )
        link["link_event_count"] += 1
        if event.get("clock_comparison") == "same_windows_qpc":
            link["clock_comparable_event_count"] += 1
            latency = event.get("transport_latency_ns")
            if isinstance(latency, int):
                samples = link["transport_latency_samples_ns"]
                samples.append(latency)
                if len(samples) > 512:
                    del samples[0]
        else:
            link["clock_mismatch_event_count"] += 1
        event_type = event.get("event_type")
        if event_type == "game_session_start":
            link["start_event_seen"] = True
            link["start_timestamp_ns"] = timestamp
        elif event_type == "game_session_heartbeat":
            link["heartbeat_count"] += 1
        elif event_type == "game_session_end":
            link["end_event_seen"] = True
            link["end_timestamp_ns"] = timestamp
            link["end_status"] = event.get("status")

    def _build_linked_game_sessions(self) -> list[dict[str, Any]]:
        links: list[dict[str, Any]] = []
        for item in self._linked_game_sessions.values():
            link = dict(item)
            samples = sorted(link.pop("transport_latency_samples_ns", []))
            count = len(samples)

            def percentile(fraction: float) -> int | None:
                if not samples:
                    return None
                index = min(count - 1, max(0, math.ceil(fraction * count) - 1))
                return int(samples[index])

            link["clock_comparable"] = (
                link["link_event_count"] > 0
                and link["clock_comparable_event_count"] == link["link_event_count"]
            )
            link["transport_latency_ns"] = {
                "sample_count": count,
                "min": min(samples) if samples else None,
                "p50": percentile(0.50),
                "p95": percentile(0.95),
                "max": max(samples) if samples else None,
            }
            link["recorder_session_id"] = (
                self.current_metadata.session_id if self.current_metadata else None
            )
            links.append(link)
        return sorted(links, key=lambda item: int(item.get("first_seen_timestamp_ns") or 0))

    def flush_aggregates(self, timestamp_ns: int | None = None) -> None:
        """Write time windows with separate physical-input and post-driver channels."""
        if not self._recording or not self._aggregate_samples:
            return
        now_ns = timestamp_ns or time.perf_counter_ns()
        if self._last_aggregate_ns is not None and now_ns - self._last_aggregate_ns < AGGREGATE_INTERVAL_NS:
            return
        self._last_aggregate_ns = now_ns

        cutoff_ns = now_ns - 500_000_000
        while self._aggregate_samples and self._aggregate_samples[0].timestamp_ns < cutoff_ns:
            self._aggregate_samples.popleft()
        windows: dict[str, dict[str, Any]] = {}

        for window_ms in AGGREGATE_WINDOWS_MS:
            start_ns = now_ns - window_ms * 1_000_000
            selected = [
                sample for sample in self._aggregate_samples
                if sample.timestamp_ns >= start_ns
            ]
            output_dx = sum(sample.output_dx for sample in selected)
            output_dy = sum(sample.output_dy for sample in selected)
            output_path = sum(sample.output_step_distance_counts for sample in selected)
            output_speeds = [
                sample.speed_counts_ms for sample in selected if sample.timing_valid
            ]
            output_accels = [
                sample.acceleration_counts_ms2 for sample in selected if sample.timing_valid
            ]
            physical = [
                sample for sample in selected
                if sample.physical_dx is not None and sample.physical_dy is not None
            ]
            input_dx = sum(int(sample.physical_dx or 0) for sample in physical)
            input_dy = sum(int(sample.physical_dy or 0) for sample in physical)
            input_path_cm = sum(float(sample.physical_step_distance_cm or 0.0) for sample in physical)
            input_speeds = [
                float(sample.input_speed_counts_ms or 0.0) for sample in physical
                if sample.timing_valid and sample.input_speed_counts_ms is not None
            ]
            input_accels = [
                float(sample.input_acceleration_counts_ms2 or 0.0) for sample in physical
                if sample.timing_valid and sample.input_acceleration_counts_ms2 is not None
            ]
            input_directions = [
                sample.input_direction_change_deg for sample in physical
                if sample.input_direction_change_deg is not None
            ]
            output_directions = [
                sample.direction_change_deg for sample in selected
                if sample.direction_change_deg is not None
            ]

            windows[f"{window_ms}ms"] = {
                "sample_count": len(selected),
                "post_accel_output": {
                    "dx_counts": output_dx,
                    "dy_counts": output_dy,
                    "path_distance_counts": round(output_path, 3),
                    "net_displacement_counts": round(math.hypot(output_dx, output_dy), 3),
                    "mean_speed_counts_ms": round(sum(output_speeds) / len(output_speeds), 4)
                    if output_speeds else 0.0,
                    "max_speed_counts_ms": round(max(output_speeds), 4) if output_speeds else 0.0,
                    "mean_abs_acceleration_counts_ms2": round(
                        sum(abs(value) for value in output_accels) / len(output_accels), 5
                    ) if output_accels else 0.0,
                    "mean_direction_change_deg": round(
                        sum(output_directions) / len(output_directions), 2
                    ) if output_directions else None,
                },
                "physical_input": {
                    "available": bool(physical),
                    "verified_sample_count": len(physical),
                    "dx_counts": input_dx,
                    "dy_counts": input_dy,
                    "path_distance_cm": round(input_path_cm, 4),
                    "net_displacement_cm": round(
                        mouse_counts_to_cm(input_dx, input_dy, self._dpi), 4
                    ) if physical else None,
                    "mean_speed_counts_ms": round(
                        sum(input_speeds) / len(input_speeds), 4
                    ) if input_speeds else None,
                    "max_speed_counts_ms": round(max(input_speeds), 4) if input_speeds else None,
                    "mean_abs_acceleration_counts_ms2": round(
                        sum(abs(value) for value in input_accels) / len(input_accels), 5
                    ) if input_accels else None,
                    "mean_direction_change_deg": round(
                        sum(input_directions) / len(input_directions), 2
                    ) if input_directions else None,
                },
            }
            if physical:
                self._window_histograms[f"{window_ms}ms"][_distance_band(input_path_cm)] += 1

        record = {
            "timestamp_ns": now_ns,
            "elapsed_s": round((now_ns - self._started_ns) / 1_000_000_000.0, 6),
            "window_step_ms": 50,
            "windows": windows,
        }
        try:
            self._queue.put_nowait(("aggregate", record))
            self._aggregate_record_count += 1
        except queue.Full:
            self._dropped_aggregate_records += 1

    def snapshot(self) -> list[MouseSample]:
        with self._lock:
            return list(self.samples)

    def stop(self) -> Path | None:
        if not self._recording:
            return self._session_dir

        self.flush_aggregates()
        self._recording = False
        self._queue.put(None)
        if self._writer_thread is not None:
            self._writer_thread.join()

        if self._raw_file is not None:
            self._raw_file.flush()
            self._raw_file.close()
            self._raw_file = None
        if self._aggregate_file is not None:
            self._aggregate_file.flush()
            self._aggregate_file.close()
            self._aggregate_file = None
        if self._environment_file is not None:
            self._environment_file.flush()
            self._environment_file.close()
            self._environment_file = None

        if self._session_dir and self.current_metadata:
            analysis = analyze_telemetry_file(
                self._session_dir / "telemetry.jsonl.gz",
                dpi=self._dpi,
                expected_sample_count=self._total_sample_count,
                physical_input_user_confirmed=(
                    self.current_metadata.rawaccel_extra_info_user_confirmed
                ),
            )
            replay_validation_result: dict[str, Any]
            try:
                replay_validation_result = analyze_rawaccel_replay_file(
                    self._session_dir / "telemetry.jsonl.gz",
                    self.current_metadata.rawaccel_config_snapshot,
                    self._rawaccel_device_config_by_path,
                    physical_input_user_confirmed=(
                        self.current_metadata.rawaccel_extra_info_user_confirmed
                    ),
                )
                analysis["rawaccel_replay_validation"] = replay_validation_result
            except Exception as exc:
                # Replay validation is diagnostic only and must never prevent session export.
                replay_validation_result = {
                    "schema_version": 1,
                    "status": "analysis_error",
                    "message": f"Raw Accel replay validation could not complete: {exc}",
                    "active_driver_profile_verified": False,
                    "samples_compared": 0,
                }
                analysis["rawaccel_replay_validation"] = replay_validation_result
            try:
                analysis["end_to_end_input_analysis"] = analyze_end_to_end_input(
                    self._session_dir / "telemetry.jsonl.gz",
                    self._build_linked_game_sessions(),
                    recorder_clock_domain=self.current_metadata.clock_domain,
                    recorder_clock_frequency_hz=self.current_metadata.clock_frequency_hz,
                    recorder_clock_comparable=self.current_metadata.cross_process_clock_comparable,
                    physical_input_user_confirmed=(
                        self.current_metadata.rawaccel_extra_info_user_confirmed
                    ),
                    rawaccel_replay_validation=replay_validation_result,
                )
            except Exception as exc:
                # Cross-process correlation is diagnostic only and never blocks session export.
                analysis["end_to_end_input_analysis"] = {
                    "schema_version": 1,
                    "status": "analysis_error",
                    "message": f"End-to-end input analysis could not complete: {exc}",
                    "sessions": [],
                }
            analysis["recorder_integrity"] = {
                "dropped_samples": self._dropped_samples,
                "dropped_aggregate_records": self._dropped_aggregate_records,
                "environment_events": self._environment_event_count,
                "dropped_environment_events": self._dropped_environment_events,
            }
            axis_config = self.current_metadata.rawaccel_config_snapshot or {}
            combined = (axis_config.get("input_speed") or {}).get("combined")
            x_config = axis_config.get("horizontal") or {}
            y_config = axis_config.get("vertical") or {}
            yx_ratio = axis_config.get("yx_output_dpi_ratio")
            analysis["rawaccel_axis_configuration"] = {
                "profile_name": axis_config.get("profile_name"),
                "file_version": axis_config.get("file_version"),
                "application_mode": (
                    "whole" if combined is True else
                    "by_component" if combined is False else "unknown"
                ),
                "x_mode": x_config.get("mode"),
                "y_mode": y_config.get("mode"),
                "x_curve": x_config,
                "y_curve": y_config,
                "y_independent_curve_active": (
                    str(y_config.get("mode", "")).casefold() != "noaccel"
                    if combined is False and y_config.get("mode") is not None
                    else False if combined is True else None
                ),
                "y_effective_acceleration_source": (
                    "vertical_profile"
                    if combined is False and y_config.get("mode") is not None
                    and str(y_config.get("mode")).casefold() != "noaccel"
                    else "none"
                    if combined is False and str(y_config.get("mode", "")).casefold() == "noaccel"
                    else "shared_horizontal_profile"
                    if combined is True else "unknown"
                ),
                "y_output_ratio": yx_ratio,
                "settings_are_file_snapshot_only": True,
                "settings_file_sha256": self.current_metadata.rawaccel_settings_file_sha256,
                "selected_profile_snapshot_sha256": self.current_metadata.rawaccel_selected_profile_snapshot_sha256,
                "active_driver_profile_verified": False,
                "note": (
                    "This records the selected settings.json profile, not verified in-memory driver state. "
                    "In By Component mode X and Y have separate curves. In Whole mode the X curve is shared; "
                    "the vertical curve is not used independently. Y/X output scaling remains separate from "
                    "the vertical acceleration curve."
                ),
            }
            turn_calibration = _build_turn_calibration(
                self.current_metadata,
                axis_config,
                self._rawaccel_device_config_by_path,
            )
            analysis["turn_calibration"] = turn_calibration
            base_cm360_for_distance_bins = (
                {"cm_per_360": float(turn_calibration["base_cm360"])}
                if turn_calibration.get("available") else None
            )
            distance_analysis = analyze_distance_condition_files(
                self._session_dir / "telemetry.jsonl.gz",
                self._session_dir / "environment_events.jsonl",
                dpi=self._dpi,
                physical_input_user_confirmed=(
                    self.current_metadata.rawaccel_extra_info_user_confirmed
                ),
                base_cm360=base_cm360_for_distance_bins,
                yx_output_ratio=(
                    float(yx_ratio) if yx_ratio is not None else None
                ),
            )
            (self._session_dir / "distance_analysis.json").write_text(
                json.dumps(distance_analysis, indent=2, ensure_ascii=False),
                encoding="utf-8",
            )
            analysis["distance_condition_analysis"] = {
                "file": "distance_analysis.json",
                "coverage": distance_analysis["coverage"],
                "distance_bins": 100,
                "distance_is_a_context_label_not_a_driver_input": True,
            }
            (self._session_dir / "movement_analysis.json").write_text(
                json.dumps(analysis, indent=2, ensure_ascii=False), encoding="utf-8"
            )

            mousepad_usage: dict[str, Any]
            if (
                self._physical_input_sample_count > 0
                and self._pad_grid is not None
                and self._pad_width_cm is not None
                and self._pad_height_cm is not None
                and self._pad_start_x_cm is not None
                and self._pad_start_y_cm is not None
            ):
                mousepad_usage = summarize_mousepad_usage(
                    self._pad_grid,
                    self._pad_width_cm,
                    self._pad_height_cm,
                    self._pad_start_x_cm,
                    self._pad_start_y_cm,
                    self._pad_mapped_path_distance_cm,
                    max(
                        0.0,
                        self._total_path_distance_cm - self._pad_mapped_path_distance_cm,
                    ),
                )
            else:
                mousepad_usage = {
                    "enabled": False,
                    "reason": (
                        "Verified physical-input samples are unavailable. "
                        "Enable Raw Accel setExtraInfo for the matching device, apply it, "
                        "and confirm that setting before recording."
                    ),
                }

            summary = {
                "session_id": self.current_metadata.session_id,
                "ended_at_utc": datetime.now(timezone.utc).isoformat(),
                "sample_count": self._total_sample_count,
                "dropped_samples": self._dropped_samples,
                "dropped_aggregate_records": self._dropped_aggregate_records,
                "telemetry_schema_version": 2,
                "telemetry_file": "telemetry.jsonl.gz",
                "motion_aggregates_file": "motion_aggregates.jsonl",
                "environment_events_file": "environment_events.jsonl",
                "environment_event_schema_version": 2,
                "accepted_environment_event_schema_versions": [1, 2],
                "clock": {
                    "domain": self.current_metadata.clock_domain,
                    "frequency_hz": self.current_metadata.clock_frequency_hz,
                    "timestamp_unit": self.current_metadata.clock_timestamp_unit,
                    "cross_process_comparable": self.current_metadata.cross_process_clock_comparable,
                    "started_at_monotonic_ns": self.current_metadata.started_at_monotonic_ns,
                },
                "rawaccel_configuration_fingerprints": {
                    "settings_file_sha256": self.current_metadata.rawaccel_settings_file_sha256,
                    "selected_profile_snapshot_sha256": self.current_metadata.rawaccel_selected_profile_snapshot_sha256,
                    "profile_name": (self.current_metadata.rawaccel_config_snapshot or {}).get("profile_name"),
                    "file_snapshot_only": True,
                    "active_driver_profile_verified": False,
                },
                "environment_event_count": self._environment_event_count,
                "dropped_environment_events": self._dropped_environment_events,
                "environment_bridge": {
                    "transport": "udp",
                    "host": DEFAULT_ENVIRONMENT_BRIDGE_HOST,
                    "port": DEFAULT_ENVIRONMENT_BRIDGE_PORT,
                    "loopback_only": True,
                    "active_during_recording_only": True,
                },
                "paired_game_sessions_file": "paired_game_sessions.json",
                "linked_game_sessions": self._build_linked_game_sessions(),
                "movement_analysis_file": "movement_analysis.json",
                "distance_analysis_file": "distance_analysis.json",
                "distance_analysis_coverage": distance_analysis["coverage"],
                "turn_calibration": turn_calibration,
                "aggregate_interval_ms": 50,
                "aggregate_windows_ms": list(AGGREGATE_WINDOWS_MS),
                "aggregate_record_count": self._aggregate_record_count,
                "physical_input_samples": self._physical_input_sample_count,
                "post_accel_output_path_counts": round(self._output_total_path_counts, 3),
                "mousepad_usage": mousepad_usage,
                "movement_analysis": analysis,
                "mouse_physical_movement": {
                    "measurement_basis": (
                        "Raw Accel setExtraInfo signed 16-bit original input deltas, "
                        "converted using user-entered hardware DPI."
                    ),
                    "available": self._physical_input_sample_count > 0,
                    "verified_sample_count": self._physical_input_sample_count,
                    "dpi": self._dpi,
                    "total_path_distance_cm": round(self._total_path_distance_cm, 2)
                    if self._physical_input_sample_count else None,
                    "total_path_distance_mm": round(self._total_path_distance_cm * 10.0, 2)
                    if self._physical_input_sample_count else None,
                    "net_displacement_cm": round(self.net_displacement_cm, 2)
                    if self._physical_input_sample_count else None,
                    "net_displacement_mm": round(self.net_displacement_cm * 10.0, 2)
                    if self._physical_input_sample_count else None,
                    "window_distance_histograms": self._window_histograms,
                    "most_common_50ms_distance_band_cm": _dominant_band(
                        self._window_histograms["50ms"]
                    ),
                },
                "post_accel_output_movement": {
                    "measurement_basis": "Post-driver relative deltas exposed by Windows Raw Input.",
                    "total_path_distance_counts": round(self._output_total_path_counts, 3),
                    "net_displacement_counts": round(
                        math.hypot(self._output_total_dx_counts, self._output_total_dy_counts), 3
                    ),
                    "delta_counts": {
                        "x": self._output_total_dx_counts,
                        "y": self._output_total_dy_counts,
                    },
                },
            }
            paired_sessions = {
                "schema_version": 1,
                "recorder_session_id": self.current_metadata.session_id,
                "clock": summary["clock"],
                "linked_game_sessions": self._build_linked_game_sessions(),
                "note": (
                    "Join ValTrainer session files by game_session_id. QPC timestamps are directly "
                    "comparable only when clock_comparable is true. Game-applied input remains separate "
                    "from Raw Input output and verified setExtraInfo input."
                ),
            }
            (self._session_dir / "paired_game_sessions.json").write_text(
                json.dumps(paired_sessions, indent=2, ensure_ascii=False), encoding="utf-8"
            )
            (self._session_dir / "summary.json").write_text(
                json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8"
            )
        return self._session_dir

    def _writer_loop(self) -> None:
        assert self._raw_file is not None
        assert self._aggregate_file is not None
        assert self._environment_file is not None
        raw_batch: list[str] = []
        aggregate_batch: list[str] = []
        environment_batch: list[str] = []

        def flush_raw() -> None:
            if raw_batch:
                self._raw_file.write("\n".join(raw_batch) + "\n")
                raw_batch.clear()

        def flush_aggregates() -> None:
            if aggregate_batch:
                self._aggregate_file.write("\n".join(aggregate_batch) + "\n")
                aggregate_batch.clear()

        def flush_environment() -> None:
            if environment_batch:
                self._environment_file.write("\n".join(environment_batch) + "\n")
                environment_batch.clear()

        while True:
            item = self._queue.get()
            if item is None:
                flush_raw()
                flush_aggregates()
                flush_environment()
                break

            stream, payload = item
            serialized = json.dumps(payload, separators=(",", ":"), ensure_ascii=False)
            if stream == "raw":
                raw_batch.append(serialized)
                if len(raw_batch) >= 100:
                    flush_raw()
            elif stream == "aggregate":
                aggregate_batch.append(serialized)
                if len(aggregate_batch) >= 20:
                    flush_aggregates()
            elif stream == "environment":
                environment_batch.append(serialized)
                if len(environment_batch) >= 20:
                    flush_environment()
