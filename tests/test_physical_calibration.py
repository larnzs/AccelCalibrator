import gzip
import json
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


def test_legacy_distance_band_helper():
    assert hand_movement_range(0.5) == "0–1 cm"
    assert hand_movement_range(1.5) == "1–2 cm"
    assert hand_movement_range(3.0) == "2–5 cm"
    assert hand_movement_range(6.0) == "5–10 cm"
    assert hand_movement_range(55.0) == "40+ cm"


def test_session_writes_losslessly_compressed_raw_and_time_aggregates(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(_metadata())
    start_ns = recorder._started_ns

    first = recorder.add_raw_motion(400, 0, start_ns + 1_000_000)
    second = recorder.add_raw_motion(0, 400, start_ns + 51_000_000)

    assert first is not None
    assert second is not None
    assert first.step_distance_cm == 2.54
    assert first.step_distance_mm == 25.4

    recorder.flush_aggregates(start_ns + 51_000_000)
    recorder.stop()

    raw_file = session_dir / "telemetry.jsonl.gz"
    assert raw_file.is_file()
    with gzip.open(raw_file, "rt", encoding="utf-8") as handle:
        raw_rows = [json.loads(line) for line in handle if line.strip()]
    assert len(raw_rows) == 2
    assert raw_rows[0]["dx"] == 400
    assert raw_rows[1]["dy"] == 400

    aggregate_file = session_dir / "motion_aggregates.jsonl"
    assert aggregate_file.is_file()
    aggregate_rows = [
        json.loads(line)
        for line in aggregate_file.read_text(encoding="utf-8").splitlines()
        if line.strip()
    ]
    assert aggregate_rows
    for window in ("50ms", "100ms", "250ms", "500ms"):
        assert window in aggregate_rows[0]["windows"]

    assert aggregate_rows[0]["windows"]["50ms"]["path_distance_cm"] == 5.08
    assert aggregate_rows[0]["windows"]["100ms"]["net_displacement_cm"] == 3.59

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    movement = summary["mouse_physical_movement"]
    assert summary["sample_count"] == 2
    assert summary["telemetry_file"] == "telemetry.jsonl.gz"
    assert summary["motion_aggregates_file"] == "motion_aggregates.jsonl"
    assert movement["total_path_distance_cm"] == 5.08
    assert movement["net_displacement_cm"] == 3.59
    assert movement["most_common_50ms_distance_band_cm"] == "5–10 cm"


def test_analysis_bundle_includes_aggregates_but_excludes_raw_packets(tmp_path):
    session_dir = tmp_path / "session"
    session_dir.mkdir()
    (session_dir / "session.json").write_text("{}", encoding="utf-8")
    (session_dir / "summary.json").write_text("{}", encoding="utf-8")
    (session_dir / "motion_aggregates.jsonl").write_text('{"windows":{}}\\n', encoding="utf-8")
    with gzip.open(session_dir / "telemetry.jsonl.gz", "wt", encoding="utf-8") as handle:
        handle.write('{"dx":1}\\n')
    destination = tmp_path / "analysis.zip"

    export_analysis_bundle(session_dir, destination)

    with zipfile.ZipFile(destination) as archive:
        names = set(archive.namelist())
    assert "session.json" in names
    assert "summary.json" in names
    assert "motion_aggregates.jsonl" in names
    assert "analysis_manifest.json" in names
    assert "telemetry.jsonl.gz" not in names
