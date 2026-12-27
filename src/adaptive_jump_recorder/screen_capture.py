from __future__ import annotations

import json
import threading
import time
from pathlib import Path
from typing import Any


class ScreenFrameRecorder:
    """Optional monitor capture stored locally and timestamped against Raw Input."""

    def __init__(self) -> None:
        self._stop_event = threading.Event()
        self._thread: threading.Thread | None = None
        self._session_dir: Path | None = None
        self._started_ns = 0
        self._fps = 15
        self._max_width = 1280
        self._jpeg_quality = 62
        self.error: str | None = None
        self.frames_written = 0

    @property
    def running(self) -> bool:
        return self._thread is not None and self._thread.is_alive()

    def start(
        self,
        session_dir: Path,
        session_started_ns: int,
        fps: int = 15,
        max_width: int = 1280,
        jpeg_quality: int = 62,
    ) -> None:
        if self.running:
            raise RuntimeError("Visual frame capture is already running.")
        if fps not in {5, 10, 15, 30}:
            raise ValueError("Capture FPS must be one of 5, 10, 15, or 30.")
        self._session_dir = Path(session_dir)
        self._started_ns = int(session_started_ns)
        self._fps = int(fps)
        self._max_width = max(320, int(max_width))
        self._jpeg_quality = max(35, min(90, int(jpeg_quality)))
        self.error = None
        self.frames_written = 0
        self._stop_event.clear()

        visual_dir = self._session_dir / "visual"
        visual_dir.mkdir(parents=True, exist_ok=True)
        status = {
            "status": "starting",
            "method": "MSS primary-monitor capture",
            "fps_target": self._fps,
            "max_width": self._max_width,
            "jpeg_quality": self._jpeg_quality,
            "timestamps": "time.perf_counter_ns; aligned with telemetry timestamp_ns",
            "privacy": "Frames remain local unless the user exports and shares the analysis bundle.",
        }
        (visual_dir / "capture_status.json").write_text(
            json.dumps(status, indent=2), encoding="utf-8"
        )
        self._thread = threading.Thread(
            target=self._capture_loop,
            name="screen-frame-recorder",
            daemon=True,
        )
        self._thread.start()

    def stop(self) -> None:
        if self._thread is None:
            return
        self._stop_event.set()
        self._thread.join(timeout=10.0)
        if self._thread.is_alive():
            self.error = "Timed out while stopping screen capture."
        self._thread = None

    def _write_status(self, status: str, **extra: Any) -> None:
        if self._session_dir is None:
            return
        payload = {
            "status": status,
            "method": "MSS primary-monitor capture",
            "fps_target": self._fps,
            "frames_written": self.frames_written,
            "error": self.error,
            "timestamps": "time.perf_counter_ns; aligned with telemetry timestamp_ns",
            **extra,
        }
        path = self._session_dir / "visual" / "capture_status.json"
        path.write_text(json.dumps(payload, indent=2), encoding="utf-8")

    def _capture_loop(self) -> None:
        assert self._session_dir is not None
        visual_dir = self._session_dir / "visual"
        frames_dir = visual_dir / "frames"
        frames_dir.mkdir(parents=True, exist_ok=True)
        index_path = visual_dir / "frames.jsonl"
        interval_s = 1.0 / float(self._fps)
        next_frame_at = time.perf_counter()

        try:
            import mss
            from PIL import Image

            with mss.mss() as capture:
                monitor = capture.primary_monitor
                with index_path.open("a", encoding="utf-8", buffering=1) as index_file:
                    while not self._stop_event.is_set():
                        shot = capture.grab(monitor)
                        timestamp_ns = time.perf_counter_ns()
                        image = Image.frombytes("RGB", shot.size, shot.rgb)
                        original_width, original_height = image.size
                        if original_width > self._max_width:
                            scaled_height = max(
                                1, round(original_height * self._max_width / original_width)
                            )
                            image = image.resize(
                                (self._max_width, scaled_height),
                                Image.Resampling.BILINEAR,
                            )

                        frame_name = f"frame_{self.frames_written + 1:07d}.jpg"
                        image_path = frames_dir / frame_name
                        image.save(
                            image_path,
                            format="JPEG",
                            quality=self._jpeg_quality,
                            optimize=True,
                        )
                        elapsed_s = (timestamp_ns - self._started_ns) / 1_000_000_000.0
                        record = {
                            "frame_index": self.frames_written + 1,
                            "timestamp_ns": timestamp_ns,
                            "elapsed_s": round(elapsed_s, 6),
                            "file": f"frames/{frame_name}",
                            "width": image.width,
                            "height": image.height,
                            "source_width": original_width,
                            "source_height": original_height,
                            "monitor": "primary",
                        }
                        index_file.write(json.dumps(record, separators=(",", ":")) + "\n")
                        self.frames_written += 1

                        next_frame_at += interval_s
                        delay = next_frame_at - time.perf_counter()
                        if delay > 0:
                            self._stop_event.wait(delay)
                        else:
                            # Drop overdue capture slots instead of creating a burst of frames.
                            next_frame_at = time.perf_counter()

            self._write_status("stopped")
        except Exception as exc:
            self.error = f"{type(exc).__name__}: {exc}"
            self._write_status(
                "error",
                note="Raw mouse recording continues; visual capture failed independently.",
            )
