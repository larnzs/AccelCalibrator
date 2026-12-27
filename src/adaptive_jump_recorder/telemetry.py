from __future__ import annotations

import json
import math
import queue
import threading
import time
import uuid
from collections import deque
from dataclasses import asdict, dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


@dataclass(slots=True)
class MouseSample:
    timestamp_ns: int
    device_handle: str | None
    elapsed_s: float
    dt_ms: float
    dx: int
    dy: int
    speed_counts_ms: float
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
    notes: str = "Mouse movement only. No keyboard, click, screen, or game-memory capture."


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
    """Writes mouse telemetry to JSONL off the UI/input callback thread."""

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
        sample = MouseSample(
            timestamp_ns=now_ns,
            device_handle=(f"0x{device_handle:X}" if device_handle else None),
            elapsed_s=elapsed_s,
            dt_ms=dt_ms,
            dx=int(dx),
            dy=int(dy),
            **metrics,
        )

        self._previous_event_ns = now_ns
        self._previous_speed = sample.speed_counts_ms
        self._previous_acceleration = sample.acceleration_counts_ms2
        if sample.angle_deg is not None:
            self._previous_angle = sample.angle_deg

        with self._lock:
            self.samples.append(sample)
        self._total_sample_count += 1

        try:
            self._queue.put_nowait(asdict(sample))
        except queue.Full:
            self._dropped_samples += 1

        return sample

    def snapshot(self) -> list[MouseSample]:
        with self._lock:
            return list(self.samples)

    def stop(self) -> Path | None:
        if not self._recording:
            return self._session_dir

        self._recording = False
        self._queue.put(None)
        if self._writer_thread is not None:
            self._writer_thread.join()

        if self._jsonl_file is not None:
            self._jsonl_file.flush()
            self._jsonl_file.close()
            self._jsonl_file = None

        if self._session_dir and self.current_metadata:
            summary = {
                "session_id": self.current_metadata.session_id,
                "ended_at_utc": datetime.now(timezone.utc).isoformat(),
                "sample_count": self._total_sample_count,
                "dropped_samples": self._dropped_samples,
                "telemetry_file": "telemetry.jsonl",
            }
            (self._session_dir / "summary.json").write_text(
                json.dumps(summary, indent=2), encoding="utf-8"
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
