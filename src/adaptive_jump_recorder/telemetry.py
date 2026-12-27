from __future__ import annotations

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

from .calibration_math import HAND_MOVEMENT_RANGES_CM, hand_movement_range, mouse_counts_to_cm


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


def _empty_hand_histogram() -> dict[str, int]:
    return {label: 0 for _, _, label in HAND_MOVEMENT_RANGES_CM}


def _dominant_range(histogram: dict[str, int]) -> str | None:
    if not histogram or max(histogram.values(), default=0) == 0:
        return None
    return max(histogram, key=histogram.get)


class SessionRecorder:
    """Writes raw mouse telemetry and compact physical-movement aggregates."""

    BURST_IDLE_GAP_NS = 120_000_000

    def __init__(self, sessions_root: Path) -> None:
        self.sessions_root = sessions_root
        self.samples: deque[MouseSample] = deque(maxlen=10000)
        self._lock = threading.Lock()
        self._queue: queue.Queue[dict[str, Any] | None] = queue.Queue(maxsize=50000)
        self._writer_thread: threading.Thread | None = None
        self._jsonl_file = None
        self._session_dir: Path | None = None
        self._started_ns = 0
        self._previous_event_ns: int | None = None
        self._previous_speed: float | None = None
        self._previous_acceleration: float | None = None
        self._previous_angle: float | None = None
        self._recording = False
        self._dropped_samples = 0
        self._total_sample_count = 0
        self.current_metadata: SessionMetadata | None = None
        self._dpi = 400
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
        self._hand_histogram = _empty_hand_histogram()
        self._current_burst: dict[str, Any] | None = None

    @property
    def recording(self) -> bool:
        return self._recording

    @property
    def dropped_samples(self) -> int:
        return self._dropped_samples

    @property
    def total_sample_count(self) -> int:
        return self._total_sample_count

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
    def dominant_movement_range(self) -> str | None:
        return _dominant_range(self._hand_histogram)

    @property
    def movement_range_histogram(self) -> dict[str, int]:
        return dict(self._hand_histogram)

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

        self._jsonl_file = (self._session_dir / "telemetry.jsonl").open(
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
        self._total_sample_count = 0
        self._dpi = max(1, int(metadata.mouse_dpi))
        self._total_dx_counts = 0
        self._total_dy_counts = 0
        self._total_path_distance_cm = 0.0
        self._hand_histogram = _empty_hand_histogram()
        self._current_burst = None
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
        gap_ns = (
            now_ns - self._previous_event_ns
            if self._previous_event_ns is not None
            else 0
        )
        if self._current_burst is not None and gap_ns > self.BURST_IDLE_GAP_NS:
            self._finalize_movement_burst()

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
        )

        self._previous_event_ns = now_ns
        self._previous_speed = sample.speed_counts_ms
        self._previous_acceleration = sample.acceleration_counts_ms2
        if sample.angle_deg is not None:
            self._previous_angle = sample.angle_deg

        self._total_dx_counts += int(dx)
        self._total_dy_counts += int(dy)
        self._total_path_distance_cm += step_cm
        self._accumulate_movement_burst(sample)
        with self._lock:
            self.samples.append(sample)
        self._total_sample_count += 1

        try:
            self._queue.put_nowait(asdict(sample))
        except queue.Full:
            self._dropped_samples += 1

        return sample

    def _accumulate_movement_burst(self, sample: MouseSample) -> None:
        if self._current_burst is None:
            self._current_burst = {
                "start_timestamp_ns": sample.timestamp_ns,
                "end_timestamp_ns": sample.timestamp_ns,
                "path_distance_cm": 0.0,
                "dx_counts": 0,
                "dy_counts": 0,
                "sample_count": 0,
            }
        burst = self._current_burst
        burst["end_timestamp_ns"] = sample.timestamp_ns
        burst["path_distance_cm"] += sample.step_distance_cm
        burst["dx_counts"] += sample.dx
        burst["dy_counts"] += sample.dy
        burst["sample_count"] += 1

    def _finalize_movement_burst(self) -> None:
        burst = self._current_burst
        if burst is None:
            return
        label = hand_movement_range(float(burst["path_distance_cm"]))
        self._hand_histogram[label] += 1
        self._current_burst = None

    def snapshot(self) -> list[MouseSample]:
        with self._lock:
            return list(self.samples)

    def stop(self) -> Path | None:
        if not self._recording:
            return self._session_dir

        self._finalize_movement_burst()
        self._recording = False
        self._queue.put(None)
        if self._writer_thread is not None:
            self._writer_thread.join()

        if self._jsonl_file is not None:
            self._jsonl_file.flush()
            self._jsonl_file.close()
            self._jsonl_file = None

        if self._session_dir and self.current_metadata:
            net_cm = self.net_displacement_cm
            histogram = dict(self._hand_histogram)
            summary = {
                "session_id": self.current_metadata.session_id,
                "ended_at_utc": datetime.now(timezone.utc).isoformat(),
                "sample_count": self._total_sample_count,
                "dropped_samples": self._dropped_samples,
                "telemetry_file": "telemetry.jsonl",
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
                    "movement_burst_histogram": histogram,
                    "dominant_movement_range_cm": _dominant_range(histogram),
                },
            }
            (self._session_dir / "summary.json").write_text(
                json.dumps(summary, indent=2, ensure_ascii=False), encoding="utf-8"
            )
        return self._session_dir

    def _writer_loop(self) -> None:
        assert self._jsonl_file is not None
        batch: list[str] = []
        while True:
            item = self._queue.get()
            if item is None:
                if batch:
                    self._jsonl_file.write("\n".join(batch) + "\n")
                break
            batch.append(json.dumps(item, separators=(",", ":"), ensure_ascii=False))
            if len(batch) >= 100:
                self._jsonl_file.write("\n".join(batch) + "\n")
                batch.clear()
