import json
import math
import zipfile

from adaptive_jump_recorder.calibration_math import (
    hand_movement_range,
    mouse_counts_to_cm,
    rounded_physical_units,
)
from adaptive_jump_recorder.session_export import export_analysis_bundle
from adaptive_jump_recorder.telemetry import SessionMetadata, SessionRecorder


def _metadata(dpi: int = 400) -> SessionMetadata:
    return SessionMetadata(
        session_id="test-session-001",
        started_at_utc="2026-12-27T00:00:00+00:00",
        application_name="test-app",
        executable=None,
        process_id=None,
        mouse_dpi=dpi,
        polling_rate_hz=1000,
        rawaccel_driver_detected=False,
        rawaccel_driver_version=None,
        rawaccel_config_path=None,
        rawaccel_config_snapshot=None,
    )


def test_mouse_counts_convert_to_physical_distance():
    assert mouse_counts_to_cm(400, 0, 400) == 2.54
    assert round(mouse_counts_to_cm(400, 400, 400), 2) == 3.59
    assert rounded_physical_units(2.54) == {"cm": 2.54, "mm": 25.4}


def test_movement_range_classification():
    assert hand_movement_range(0.5) == "0–1 cm"
    assert hand_movement_range(1.5) == "1–2 cm"
    assert hand_movement_range(3.0) == "2–5 cm"
    assert hand_movement_range(6.0) == "5–10 cm"
    assert hand_movement_range(55.0) == "40+ cm"


def test_session_summary_distinguishes_path_from_net_displacement(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(_metadata())
    start_ns = recorder._started_ns

    first = recorder.add_raw_motion(400, 0, start_ns + 1_000_000)
    second = recorder.add_raw_motion(0, 400, start_ns + 51_000_000)

    assert first is not None
    assert second is not None
    assert first.step_distance_cm == 2.54
    assert first.step_distance_mm == 25.4
    recorder.stop()

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    movement = summary["mouse_physical_movement"]
    assert movement["total_path_distance_cm"] == 5.08
    assert movement["net_displacement_cm"] == 3.59
    assert movement["movement_burst_histogram"]["5–10 cm"] == 1
    assert movement["dominant_movement_range_cm"] == "5–10 cm"


def test_analysis_bundle_excludes_raw_packet_telemetry(tmp_path):
    session_dir = tmp_path / "session"
    session_dir.mkdir()
    (session_dir / "session.json").write_text("{}", encoding="utf-8")
    (session_dir / "summary.json").write_text("{}", encoding="utf-8")
    (session_dir / "telemetry.jsonl").write_text('{"dx":1}\\n', encoding="utf-8")
    destination = tmp_path / "analysis.zip"

    export_analysis_bundle(session_dir, destination)

    with zipfile.ZipFile(destination) as archive:
        names = set(archive.namelist())
    assert "session.json" in names
    assert "summary.json" in names
    assert "analysis_manifest.json" in names
    assert "telemetry.jsonl" not in names
