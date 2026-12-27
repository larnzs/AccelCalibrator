import gzip
import json
import zipfile

from adaptive_jump_recorder.calibration_math import mouse_counts_to_cm, rounded_physical_units
from adaptive_jump_recorder.environment_bridge import normalize_environment_event
from adaptive_jump_recorder.session_export import export_analysis_bundle
from adaptive_jump_recorder.telemetry import SessionMetadata, SessionRecorder


def _metadata(
    dpi: int = 400,
    mousepad_width_cm: float | None = None,
    mousepad_height_cm: float | None = None,
    mousepad_start_x_cm: float | None = None,
    mousepad_start_y_cm: float | None = None,
    rawaccel_extra_info_user_confirmed: bool = True,
) -> SessionMetadata:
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
        mousepad_width_cm=mousepad_width_cm,
        mousepad_height_cm=mousepad_height_cm,
        mousepad_start_x_cm=mousepad_start_x_cm,
        mousepad_start_y_cm=mousepad_start_y_cm,
        rawaccel_extra_info_user_confirmed=rawaccel_extra_info_user_confirmed,
    )


def _pack_extra_info(x: int, y: int) -> int:
    return ((y & 0xFFFF) << 16) | (x & 0xFFFF)


def test_mouse_counts_convert_to_physical_distance():
    assert mouse_counts_to_cm(400, 0, 400) == 2.54
    assert round(mouse_counts_to_cm(400, 400, 400), 2) == 3.59
    assert rounded_physical_units(2.54) == {"cm": 2.54, "mm": 25.4}


def test_session_writes_losslessly_compressed_raw_and_time_aggregates(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(_metadata())
    start_ns = recorder._started_ns

    first = recorder.add_raw_motion(
        800, 0, start_ns + 1_000_000,
        extra_information=_pack_extra_info(400, 0),
        foreground_process_id=4242,
        physical_input_trusted=True,
    )
    second = recorder.add_raw_motion(
        0, 800, start_ns + 51_000_000,
        extra_information=_pack_extra_info(0, 400),
        physical_input_trusted=True,
    )

    assert first is not None
    assert second is not None
    assert first.step_distance_cm == 2.54
    assert first.step_distance_mm == 25.4
    assert first.output_dx == 800
    assert first.physical_dx == 400
    assert first.physical_input_source == "rawaccel_extra_info_user_confirmed"
    assert first.timing_valid is False
    assert second.timing_valid is True

    recorder.flush_aggregates(start_ns + 51_000_000)
    recorder.stop()

    raw_file = session_dir / "telemetry.jsonl.gz"
    assert raw_file.is_file()
    with gzip.open(raw_file, "rt", encoding="utf-8") as handle:
        raw_rows = [json.loads(line) for line in handle if line.strip()]
    assert len(raw_rows) == 2
    assert raw_rows[0]["dx"] == 800
    assert raw_rows[0]["physical_dx"] == 400
    assert raw_rows[0]["foreground_process_id"] == 4242
    assert raw_rows[1]["dy"] == 800
    assert raw_rows[1]["physical_dy"] == 400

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

    assert aggregate_rows[0]["windows"]["50ms"]["physical_input"]["path_distance_cm"] == 5.08
    assert round(aggregate_rows[0]["windows"]["100ms"]["physical_input"]["net_displacement_cm"], 2) == 3.59
    assert aggregate_rows[0]["windows"]["50ms"]["post_accel_output"]["path_distance_counts"] == 1600.0

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    movement = summary["mouse_physical_movement"]
    assert summary["sample_count"] == 2
    assert (session_dir / "movement_analysis.json").is_file()
    analysis = json.loads((session_dir / "movement_analysis.json").read_text(encoding="utf-8"))
    assert analysis["data_quality"]["status"] == "verified_dual_channel"
    assert analysis["aim_performance"]["available"] is False
    assert summary["telemetry_file"] == "telemetry.jsonl.gz"
    assert summary["motion_aggregates_file"] == "motion_aggregates.jsonl"
    assert movement["total_path_distance_cm"] == 5.08
    assert round(movement["net_displacement_cm"], 2) == 3.59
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
    (session_dir / "environment_events.jsonl").write_text('{"event_type":"hit"}\\n', encoding="utf-8")
    (session_dir / "movement_analysis.json").write_text('{"schema_version":1}', encoding="utf-8")
    export_analysis_bundle(session_dir, destination)
    with zipfile.ZipFile(destination) as archive:
        names = set(archive.namelist())
    assert "movement_analysis.json" in names
    assert "environment_events.jsonl" in names
    assert "analysis_manifest.json" in names
    assert "telemetry.jsonl.gz" not in names



def test_mousepad_positions_and_summary_are_saved_with_session(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(
        _metadata(
            mousepad_width_cm=20.0,
            mousepad_height_cm=15.0,
            mousepad_start_x_cm=5.0,
            mousepad_start_y_cm=5.0,
        )
    )
    start_ns = recorder._started_ns

    first = recorder.add_raw_motion(
        600, 0, start_ns + 1_000_000,
        extra_information=_pack_extra_info(400, 0),
        physical_input_trusted=True,
    )
    second = recorder.add_raw_motion(
        0, 600, start_ns + 2_000_000,
        extra_information=_pack_extra_info(0, 400),
        physical_input_trusted=True,
    )

    assert first is not None and second is not None
    assert first.mousepad_x_cm == 7.54
    assert first.mousepad_y_cm == 5.0
    assert second.mousepad_x_cm == 7.54
    assert second.mousepad_y_cm == 7.54

    recorder.stop()

    session = json.loads((session_dir / "session.json").read_text(encoding="utf-8"))
    assert session["mousepad_width_cm"] == 20.0
    assert session["mousepad_start_x_cm"] == 5.0

    rows = [json.loads(line) for line in gzip.open(
        session_dir / "telemetry.jsonl.gz", "rt", encoding="utf-8"
    )]
    assert rows[0]["mousepad_x_cm"] == 7.54
    assert rows[1]["mousepad_y_cm"] == 7.54

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    usage = summary["mousepad_usage"]
    assert usage["enabled"] is True
    assert usage["pad_width_cm"] == 20.0
    assert usage["mapped_path_distance_cm"] == 5.08
    assert usage["most_frequent_x_range_cm"] is not None
    assert usage["most_frequent_y_range_cm"] is not None
    assert usage["heatmap"]["grid_path_distance_cm"]



def test_environment_events_are_saved_and_axis_profile_is_interpreted(tmp_path):
    metadata = _metadata()
    metadata.rawaccel_config_snapshot = {
        "file_version": "1.7.0",
        "profile_name": "default",
        "input_speed": {"combined": False},
        "horizontal": {"mode": "jump", "jump_input": 5.0, "jump_output": 2.0},
        "vertical": {"mode": "noaccel"},
        "yx_output_dpi_ratio": 2.0,
    }
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(metadata)
    start_ns = recorder._started_ns

    target_event = normalize_environment_event(
        {
            "event_type": "target_spawn",
            "timestamp_ns": start_ns + 2_000_000,
            "trial_id": "trial-01",
            "target_id": "target-01",
            "target_distance_m": 1.0,
            "coordinate_space": "normalized_screen",
            "target_position": {"x": 0.75, "y": 0.5},
            "target_velocity": {"x": -0.1, "y": 0.0},
            "target_radius": 0.025,
        },
        received_timestamp_ns=start_ns + 2_100_000,
    )
    crosshair_event = normalize_environment_event(
        {
            "event_type": "crosshair_position",
            "timestamp_ns": start_ns + 3_000_000,
            "trial_id": "trial-01",
            "coordinate_space": "normalized_screen",
            "crosshair_position": {"x": 0.48, "y": 0.51},
            "viewport": {"width": 1.0, "height": 1.0},
        },
        received_timestamp_ns=start_ns + 3_100_000,
    )
    assert recorder.add_environment_event(target_event) is True
    assert recorder.add_environment_event(crosshair_event) is True
    recorder.add_raw_motion(5, 0, start_ns + 4_000_000)
    recorder.stop()

    event_file = session_dir / "environment_events.jsonl"
    event_rows = [json.loads(line) for line in event_file.read_text(encoding="utf-8").splitlines()]
    assert len(event_rows) == 2
    assert event_rows[0]["event_type"] == "target_spawn"
    assert event_rows[0]["session_id"] == "test-session-001"
    assert event_rows[0]["sequence"] == 1
    assert event_rows[1]["event_type"] == "crosshair_position"
    assert event_rows[1]["sequence"] == 2

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    assert summary["environment_event_count"] == 2
    assert summary["dropped_environment_events"] == 0
    assert summary["environment_bridge"]["loopback_only"] is True

    analysis = json.loads((session_dir / "movement_analysis.json").read_text(encoding="utf-8"))
    axis_config = analysis["rawaccel_axis_configuration"]
    assert axis_config["application_mode"] == "by_component"
    assert axis_config["x_mode"] == "jump"
    assert axis_config["y_mode"] == "noaccel"
    assert axis_config["y_independent_curve_active"] is False
    assert axis_config["y_output_ratio"] == 2.0
    assert axis_config["settings_are_file_snapshot_only"] is True


def test_zero_extra_information_is_not_accepted_as_verified_original_input(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(_metadata())
    sample = recorder.add_raw_motion(
        12,
        -3,
        timestamp_ns=recorder._started_ns + 1_000_000,
        extra_information=0,
        physical_input_trusted=True,
    )

    assert sample is not None
    assert sample.output_dx == 12
    assert sample.physical_dx is None
    assert recorder.physical_input_available is False
    recorder.stop()
    analysis = json.loads(
        (session_dir / "movement_analysis.json").read_text(encoding="utf-8")
    )
    assert analysis["data_quality"]["status"] == "output_only"



def test_long_idle_gap_is_excluded_from_timing_but_kept_in_path_totals(tmp_path):
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(_metadata())
    start_ns = recorder._started_ns

    first = recorder.add_raw_motion(
        10, 0, start_ns + 1_000_000,
        extra_information=_pack_extra_info(10, 0),
        physical_input_trusted=True,
    )
    second = recorder.add_raw_motion(
        10, 0, start_ns + 2_000_000,
        extra_information=_pack_extra_info(10, 0),
        physical_input_trusted=True,
    )
    after_idle = recorder.add_raw_motion(
        10, 0, start_ns + 203_000_000,
        extra_information=_pack_extra_info(10, 0),
        physical_input_trusted=True,
    )

    assert first is not None and second is not None and after_idle is not None
    assert [first.timing_valid, second.timing_valid, after_idle.timing_valid] == [
        False, True, False
    ]
    recorder.stop()
    analysis = json.loads(
        (session_dir / "movement_analysis.json").read_text(encoding="utf-8")
    )
    hand = analysis["physical_hand_input"]
    assert hand["sample_count"] == 3
    assert hand["timed_sample_count"] == 1
    assert hand["path_distance_counts"] == 30.0



def test_live_sample_cache_is_bounded_for_long_recordings(tmp_path):
    recorder = SessionRecorder(tmp_path)
    recorder.start(_metadata())

    for _ in range(10_005):
        recorder.add_raw_motion(1, 0)

    assert recorder.total_sample_count == 10_005
    assert len(recorder.snapshot()) == 10_000
    recorder.stop()
