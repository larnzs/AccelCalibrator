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

from .calibration_math import (
    HAND_MOVEMENT_RANGES_CM,
    distance_bin_1m,
    hand_movement_range,
    meters_to_centimeters,
    meters_to_millimeters,
    mouse_counts_to_cm,
)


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
        "Raw mouse movement only. Visual frames are opt-in. No keyboard, click, "
        "or game-memory capture."
    )
    game_sensitivity: float = 0.75
    yaw_degrees_per_count: float = 0.022
    cm_per_360_base: float | None = None
    visual_capture: dict[str, Any] | None = None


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
    """Writes raw telemetry and compact physical-movement/trial aggregates."""

    BURST_IDLE_GAP_NS = 120_000_000

    def __init__(self, sessions_root: Path) -> None:
        self.sessions_root = sessions_root
        self.samples: deque[MouseSample] = deque(maxlen=10000)
        self._lock = threading.Lock()
        self._queue: queue.Queue[dict[str, Any] | None] = queue.Queue(maxsize=50000)
        self._writer_thread: threading.Thread | None = None
        self._jsonl_file = None
        self._trials_file = None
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
        self._active_trial: dict[str, Any] | None = None
        self.trials: list[dict[str, Any]] = []
        self._distance_bins: dict[int, dict[str, Any]] = {}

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
    def started_ns(self) -> int:
        return self._started_ns

    @property
    def current_trial(self) -> dict[str, Any] | None:
        return self._active_trial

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
        self._trials_file = (self._session_dir / "trials.jsonl").open(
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
        self._active_trial = None
        self.trials = []
        self._distance_bins = {
            distance: {
                "distance_bin_m": distance,
                "trial_count": 0,
                "sample_count": 0,
                "path_distance_cm": 0.0,
                "net_displacement_cm": 0.0,
            }
            for distance in range(1, 101)
        }
        self.current_metadata = metadata
        self._recording = True
        self._writer_thread = threading.Thread(
            target=self._writer_loop, name="telemetry-writer", daemon=True
        )
        self._writer_thread.start()
        return self._session_dir

    def begin_trial(self, target_distance_m: float) -> dict[str, Any]:
        if not self._recording:
            raise RuntimeError("Start a recording session before beginning a trial.")
        if self._active_trial is not None:
            raise RuntimeError("End the current trial before beginning another one.")

        distance = round(float(target_distance_m), 2)
        distance_bin = distance_bin_1m(distance)
        now_ns = time.perf_counter_ns()
        trial = {
            "trial_id": str(uuid.uuid4()),
            "target_distance_m": distance,
            "target_distance_cm": round(meters_to_centimeters(distance), 2),
            "target_distance_mm": round(meters_to_millimeters(distance), 2),
            "distance_bin_1m": distance_bin,
            "distance_source": "manual_user_label",
            "started_at_elapsed_s": round((now_ns - self._started_ns) / 1e9, 6),
            "started_at_monotonic_ns": now_ns,
            "sample_count": 0,
            "path_distance_cm": 0.0,
            "dx_counts": 0,
            "dy_counts": 0,
            "speed_sum_cm_s": 0.0,
            "max_speed_cm_s": 0.0,
            "movement_burst_count": 0,
            "movement_range_histogram": _empty_hand_histogram(),
        }
        self._active_trial = trial
        return dict(trial)

    def end_trial(self) -> dict[str, Any] | None:
        if self._active_trial is None:
            return None
        self._finalize_movement_burst()
        trial = self._active_trial
        now_ns = time.perf_counter_ns()
        duration_s = max(
            0.0, (now_ns - trial["started_at_monotonic_ns"]) / 1_000_000_000.0
        )
        net_cm = mouse_counts_to_cm(
            trial["dx_counts"], trial["dy_counts"], self._dpi
        )
        sample_count = int(trial["sample_count"])
        histogram = dict(trial["movement_range_histogram"])
        completed = {
            **trial,
            "ended_at_elapsed_s": round((now_ns - self._started_ns) / 1e9, 6),
            "duration_s": round(duration_s, 3),
            "net_displacement_cm": round(net_cm, 2),
            "net_displacement_mm": round(net_cm * 10.0, 2),
            "path_distance_cm": round(trial["path_distance_cm"], 2),
            "path_distance_mm": round(trial["path_distance_cm"] * 10.0, 2),
            "mean_packet_speed_cm_s": round(
                trial["speed_sum_cm_s"] / sample_count, 2
            ) if sample_count else 0.0,
            "max_speed_cm_s": round(trial["max_speed_cm_s"], 2),
            "dominant_hand_movement_range_cm": _dominant_range(histogram),
            "movement_range_histogram": histogram,
            "overshoot_analysis": {
                "status": "pending_visual_analysis",
                "note": "Requires target/crosshair localisation in synchronized visual frames.",
            },
            "undershoot_analysis": {
                "status": "pending_visual_analysis",
                "note": "Requires target/crosshair localisation in synchronized visual frames.",
            },
        }
        completed.pop("started_at_monotonic_ns", None)
        completed.pop("speed_sum_cm_s", None)
        completed.pop("dx_counts", None)
        completed.pop("dy_counts", None)
        self.trials.append(completed)
        if self._trials_file is not None:
            self._trials_file.write(
                json.dumps(completed, separators=(",", ":"), ensure_ascii=False) + "\n"
            )
            self._trials_file.flush()

        distance_bin = self._distance_bins[completed["distance_bin_1m"]]
        distance_bin["trial_count"] += 1
        distance_bin["sample_count"] += completed["sample_count"]
        distance_bin["path_distance_cm"] += completed["path_distance_cm"]
        distance_bin["net_displacement_cm"] += completed["net_displacement_cm"]
        self._active_trial = None
        return completed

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
        if self._active_trial is not None:
            trial = self._active_trial
            trial["sample_count"] += 1
            trial["path_distance_cm"] += step_cm
            trial["dx_counts"] += int(dx)
            trial["dy_counts"] += int(dy)
            trial["speed_sum_cm_s"] += speed_cm_s
            trial["max_speed_cm_s"] = max(trial["max_speed_cm_s"], speed_cm_s)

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
                "start_elapsed_s": sample.elapsed_s,
                "start_timestamp_ns": sample.timestamp_ns,
                "end_timestamp_ns": sample.timestamp_ns,
                "path_distance_cm": 0.0,
                "dx_counts": 0,
                "dy_counts": 0,
                "sample_count": 0,
                "max_speed_cm_s": 0.0,
                "trial_id": (
                    self._active_trial["trial_id"] if self._active_trial is not None else None
                ),
            }
        burst = self._current_burst
        burst["end_timestamp_ns"] = sample.timestamp_ns
        burst["path_distance_cm"] += sample.step_distance_cm
        burst["dx_counts"] += sample.dx
        burst["dy_counts"] += sample.dy
        burst["sample_count"] += 1
        burst["max_speed_cm_s"] = max(burst["max_speed_cm_s"], sample.speed_cm_s)

    def _finalize_movement_burst(self) -> None:
        burst = self._current_burst
        if burst is None:
            return
        path_cm = float(burst["path_distance_cm"])
        label = hand_movement_range(path_cm)
        self._hand_histogram[label] += 1
        trial = self._active_trial
        if trial is not None and burst["trial_id"] == trial["trial_id"]:
            trial["movement_burst_count"] += 1
            trial["movement_range_histogram"][label] += 1
        self._current_burst = None

    def snapshot(self) -> list[MouseSample]:
        with self._lock:
            return list(self.samples)

    def stop(self) -> Path | None:
        if not self._recording:
            return self._session_dir

        if self._active_trial is not None:
            self.end_trial()
        self._finalize_movement_burst()
        self._recording = False
        self._queue.put(None)
        if self._writer_thread is not None:
            self._writer_thread.join()

        if self._jsonl_file is not None:
            self._jsonl_file.flush()
            self._jsonl_file.close()
            self._jsonl_file = None
        if self._trials_file is not None:
            self._trials_file.flush()
            self._trials_file.close()
            self._trials_file = None

        if self._session_dir and self.current_metadata:
            net_cm = mouse_counts_to_cm(
                self._total_dx_counts, self._total_dy_counts, self._dpi
            )
            bins = []
            for distance in range(1, 101):
                item = dict(self._distance_bins[distance])
                item["path_distance_cm"] = round(item["path_distance_cm"], 2)
                item["path_distance_mm"] = round(item["path_distance_cm"] * 10.0, 2)
                item["net_displacement_cm"] = round(item["net_displacement_cm"], 2)
                bins.append(item)
            summary = {
                "session_id": self.current_metadata.session_id,
                "ended_at_utc": datetime.now(timezone.utc).isoformat(),
                "sample_count": self._total_sample_count,
                "dropped_samples": self._dropped_samples,
                "telemetry_file": "telemetry.jsonl",
                "trials_file": "trials.jsonl",
                "trial_count": len(self.trials),
                "mouse_physical_movement": {
                    "measurement_basis": "Raw Input counts divided by user-entered hardware DPI",
                    "dpi": self._dpi,
                    "total_path_distance_cm": round(self._total_path_distance_cm, 2),
                    "total_path_distance_mm": round(self._total_path_distance_cm * 10.0, 2),
                    "net_displacement_cm": round(net_cm, 2),
                    "net_displacement_mm": round(net_cm * 10.0, 2),
                    "movement_burst_histogram": dict(self._hand_histogram),
                    "dominant_hand_movement_range_cm": _dominant_range(self._hand_histogram),
                },
                "distance_breakdown_1m": bins,
                "trials": self.trials,
                "visual_analysis": {
                    "status": "frames_pending_offline_detection",
                    "overshoot_undershoot": (
                        "Not computed from mouse input alone. Use synchronized visual frames "
                        "to locate the crosshair and target before assigning these metrics."
                    ),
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
