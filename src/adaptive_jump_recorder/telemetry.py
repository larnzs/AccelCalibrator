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

from .calibration_math import mouse_counts_to_cm
from .mousepad_analysis import accumulate_segment, create_heatmap_grid, summarize_mousepad_usage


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


@dataclass(slots=True)
class MouseSample:
    timestamp_ns: int
    device_handle: str | None
    elapsed_s: float
    dt_ms: float
    dx: int
    dy: int
    speed_counts_ms: float
    speed_cm_s: float
    step_distance_cm: float
    step_distance_mm: float
    acceleration_counts_ms2: float
    jerk_counts_ms3: float
    angle_deg: float | None
    direction_change_deg: float | None
    mousepad_x_cm: float | None = None
    mousepad_y_cm: float | None = None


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
    capture_method: str = "Windows Raw Input (relative mouse deltas)"
    notes: str = (
        "Raw relative mouse movement only. Physical distance is estimated from "
        "user-entered DPI; no keyboard, click, screen, or game-memory capture."
    )
    mousepad_width_cm: float | None = None
    mousepad_height_cm: float | None = None
    mousepad_start_x_cm: float | None = None
    mousepad_start_y_cm: float | None = None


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
        self._queue: queue.Queue[tuple[str, dict[str, Any]] | None] = queue.Queue(maxsize=50000)
        self._writer_thread: threading.Thread | None = None
        self._raw_file = None
        self._aggregate_file = None
        self._session_dir: Path | None = None
        self._started_ns = 0
        self._previous_event_ns: int | None = None
        self._previous_speed: float | None = None
        self._previous_acceleration: float | None = None
        self._previous_angle: float | None = None
        self._recording = False
        self._dropped_samples = 0
        self._dropped_aggregate_records = 0
        self._total_sample_count = 0
        self._aggregate_record_count = 0
        self.current_metadata: SessionMetadata | None = None
        self._dpi = 400
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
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
    def dominant_50ms_band(self) -> str | None:
        return _dominant_band(self._window_histograms["50ms"])

    def start(self, metadata: SessionMetadata) -> Path:
        if self._recording:
            raise RuntimeError("A session is already recording")

        self.sessions_root.mkdir(parents=True, exist_ok=True)
        safe_stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
        self._session_dir = self.sessions_root / f"{safe_stamp}_{metadata.session_id[:8]}"
        self._session_dir.mkdir(parents=True, exist_ok=False)
        (self._session_dir / "session.json").write_text(
            json.dumps(asdict(metadata), indent=2, ensure_ascii=False), encoding="utf-8"
        )

        self._raw_file = gzip.open(
            self._session_dir / "telemetry.jsonl.gz",
            mode="wt",
            encoding="utf-8",
            compresslevel=6,
            newline="\n",
        )
        self._aggregate_file = (self._session_dir / "motion_aggregates.jsonl").open(
            "a", encoding="utf-8", buffering=1
        )
        self._queue = queue.Queue(maxsize=50000)
        self.samples.clear()
        self._started_ns = time.perf_counter_ns()
        self._previous_event_ns = None
        self._previous_speed = None
        self._previous_acceleration = None
        self._previous_angle = None
        self._dropped_samples = 0
        self._dropped_aggregate_records = 0
        self._total_sample_count = 0
        self._aggregate_record_count = 0
        self._dpi = max(1, int(metadata.mouse_dpi))
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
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
        self, dx: int, dy: int, timestamp_ns: int | None = None, device_handle: int | None = None
    ) -> MouseSample | None:
        if not self._recording or (dx == 0 and dy == 0):
            return None

        now_ns = timestamp_ns or time.perf_counter_ns()
        if self._previous_event_ns is None:
            dt_ms = 1.0
        else:
            dt_ms = (now_ns - self._previous_event_ns) / 1_000_000.0
            # Avoid pathological derivative spikes after idle periods or timer anomalies.
            dt_ms = min(max(dt_ms, 0.05), 100.0)

        metrics = calculate_sample_metrics(
            dx,
            dy,
            dt_ms,
            self._previous_speed,
            self._previous_acceleration,
            self._previous_angle,
        )
        elapsed_s = (now_ns - self._started_ns) / 1_000_000_000.0
        step_cm = mouse_counts_to_cm(dx, dy, self._dpi)
        mousepad_x_cm = None
        mousepad_y_cm = None
        if (
            self._pad_grid is not None
            and self._pad_width_cm is not None
            and self._pad_height_cm is not None
            and self._pad_position_x_cm is not None
            and self._pad_position_y_cm is not None
        ):
            next_x_cm = self._pad_position_x_cm + int(dx) * 2.54 / self._dpi
            next_y_cm = self._pad_position_y_cm + int(dy) * 2.54 / self._dpi
            mapped_cm = accumulate_segment(
                self._pad_grid,
                self._pad_position_x_cm,
                self._pad_position_y_cm,
                next_x_cm,
                next_y_cm,
                self._pad_width_cm,
                self._pad_height_cm,
                step_cm,
            )
            self._pad_mapped_path_distance_cm += mapped_cm
            self._pad_position_x_cm = next_x_cm
            self._pad_position_y_cm = next_y_cm
            mousepad_x_cm = next_x_cm
            mousepad_y_cm = next_y_cm
        speed_cm_s = float(metrics["speed_counts_ms"] or 0.0) * 1000.0 * 2.54 / self._dpi
        sample = MouseSample(
            timestamp_ns=now_ns,
            device_handle=(f"0x{device_handle:X}" if device_handle else None),
            elapsed_s=elapsed_s,
            dt_ms=dt_ms,
            dx=int(dx),
            dy=int(dy),
            speed_cm_s=speed_cm_s,
            step_distance_cm=step_cm,
            step_distance_mm=step_cm * 10.0,
            **metrics,
            mousepad_x_cm=mousepad_x_cm,
            mousepad_y_cm=mousepad_y_cm,
        )

        self._previous_event_ns = now_ns
        self._previous_speed = sample.speed_counts_ms
        self._previous_acceleration = sample.acceleration_counts_ms2
        if sample.angle_deg is not None:
            self._previous_angle = sample.angle_deg

        self._total_dx_counts += int(dx)
        self._total_dy_counts += int(dy)
        self._total_path_distance_cm += step_cm
        self._aggregate_samples.append(sample)
        with self._lock:
            self.samples.append(sample)
        self._total_sample_count += 1

        try:
            self._queue.put_nowait(("raw", asdict(sample)))
        except queue.Full:
            self._dropped_samples += 1

        # Keep the rolling window bounded even if the UI timer is delayed.
        cutoff_ns = now_ns - 500_000_000
        while self._aggregate_samples and self._aggregate_samples[0].timestamp_ns < cutoff_ns:
            self._aggregate_samples.popleft()
        return sample

    def flush_aggregates(self, timestamp_ns: int | None = None) -> None:
        """Write one timestamped record with 50/100/250/500 ms rolling windows."""
        if not self._recording or not self._aggregate_samples:
            return
        now_ns = timestamp_ns or time.perf_counter_ns()
        if self._last_aggregate_ns is not None:
            if now_ns - self._last_aggregate_ns < AGGREGATE_INTERVAL_NS:
                return
        self._last_aggregate_ns = now_ns

        cutoff_ns = now_ns - 500_000_000
        while self._aggregate_samples and self._aggregate_samples[0].timestamp_ns < cutoff_ns:
            self._aggregate_samples.popleft()
        windows: dict[str, dict[str, Any]] = {}

        for window_ms in AGGREGATE_WINDOWS_MS:
            start_ns = now_ns - window_ms * 1_000_000
            selected = [
                sample
                for sample in self._aggregate_samples
                if sample.timestamp_ns >= start_ns
            ]
            sum_dx = sum(sample.dx for sample in selected)
            sum_dy = sum(sample.dy for sample in selected)
            path_cm = sum(sample.step_distance_cm for sample in selected)
            net_cm = mouse_counts_to_cm(sum_dx, sum_dy, self._dpi) if selected else 0.0
            speed_values = [sample.speed_cm_s for sample in selected]
            acceleration_values = [
                sample.acceleration_counts_ms2 * 2.54 * 1_000_000.0 / self._dpi
                for sample in selected
            ]
            direction_values = [
                sample.direction_change_deg
                for sample in selected
                if sample.direction_change_deg is not None
            ]
            windows[f"{window_ms}ms"] = {
                "sample_count": len(selected),
                "dx_counts": sum_dx,
                "dy_counts": sum_dy,
                "path_distance_cm": round(path_cm, 2),
                "path_distance_mm": round(path_cm * 10.0, 2),
                "net_displacement_cm": round(net_cm, 2),
                "net_displacement_mm": round(net_cm * 10.0, 2),
                "mean_speed_cm_s": round(sum(speed_values) / len(speed_values), 2)
                if speed_values else 0.0,
                "max_speed_cm_s": round(max(speed_values), 2) if speed_values else 0.0,
                "mean_acceleration_cm_s2": round(
                    sum(acceleration_values) / len(acceleration_values), 2
                ) if acceleration_values else 0.0,
                "max_abs_acceleration_cm_s2": round(
                    max((abs(value) for value in acceleration_values), default=0.0), 2
                ),
                "mean_direction_change_deg": round(
                    sum(direction_values) / len(direction_values), 2
                ) if direction_values else None,
            }
            if selected:
                label = _distance_band(path_cm)
                self._window_histograms[f"{window_ms}ms"][label] += 1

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

        if self._session_dir and self.current_metadata:
            net_cm = self.net_displacement_cm
            mousepad_usage = None
            if (
                self._pad_grid is not None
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
                    max(0.0, self._total_path_distance_cm - self._pad_mapped_path_distance_cm),
                )
            summary = {
                "session_id": self.current_metadata.session_id,
                "ended_at_utc": datetime.now(timezone.utc).isoformat(),
                "sample_count": self._total_sample_count,
                "dropped_samples": self._dropped_samples,
                "dropped_aggregate_records": self._dropped_aggregate_records,
                "telemetry_file": "telemetry.jsonl.gz",
                "motion_aggregates_file": "motion_aggregates.jsonl",
                "aggregate_interval_ms": 50,
                "aggregate_windows_ms": list(AGGREGATE_WINDOWS_MS),
                "aggregate_record_count": self._aggregate_record_count,
                "mousepad_usage": mousepad_usage,
                "mouse_physical_movement": {
                    "measurement_basis": (
                        "Raw Input counts divided by user-entered hardware DPI; "
                        "an estimate of physical mouse travel."
                    ),
                    "dpi": self._dpi,
                    "total_path_distance_cm": round(self._total_path_distance_cm, 2),
                    "total_path_distance_mm": round(self._total_path_distance_cm * 10.0, 2),
                    "net_displacement_cm": round(net_cm, 2),
                    "net_displacement_mm": round(net_cm * 10.0, 2),
                    "window_distance_histograms": self._window_histograms,
                    "most_common_50ms_distance_band_cm": _dominant_band(
                        self._window_histograms["50ms"]
                    ),
                    "histogram_note": (
                        "Counts are overlapping rolling-window observations, not independent "
                        "hand gestures. Use the timestamps and raw data for event-level segmentation."
                    ),
                },
            }
            (self._session_dir / "summary.json").write_text(
                json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8"
            )
        return self._session_dir

    def _writer_loop(self) -> None:
        assert self._raw_file is not None
        assert self._aggregate_file is not None
        raw_batch: list[str] = []
        aggregate_batch: list[str] = []

        def flush_raw() -> None:
            if raw_batch:
                self._raw_file.write("\n".join(raw_batch) + "\n")
                raw_batch.clear()

        def flush_aggregates() -> None:
            if aggregate_batch:
                self._aggregate_file.write("\n".join(aggregate_batch) + "\n")
                aggregate_batch.clear()

        while True:
            item = self._queue.get()
            if item is None:
                flush_raw()
                flush_aggregates()
                break

            stream, payload = item
            serialized = json.dumps(payload, separators=(",", ":"), ensure_ascii=False)
            if stream == "raw":
                raw_batch.append(serialized)
                if len(raw_batch) >= 100:
                    flush_raw()
            else:
                aggregate_batch.append(serialized)
                if len(aggregate_batch) >= 20:
                    flush_aggregates()
