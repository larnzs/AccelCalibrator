from adaptive_jump_recorder.telemetry import calculate_sample_metrics


def test_speed_is_counts_per_ms():
    result = calculate_sample_metrics(3, 4, 1.0)
    assert result["speed_counts_ms"] == 5.0


def test_acceleration_uses_previous_speed():
    result = calculate_sample_metrics(6, 8, 2.0, previous_speed=3.0)
    assert result["speed_counts_ms"] == 5.0
    assert result["acceleration_counts_ms2"] == 1.0


def test_direction_change_wraps_across_180_degrees():
    result = calculate_sample_metrics(-1, -0.01, 1.0, previous_angle=179.0)
    assert result["direction_change_deg"] is not None
    assert result["direction_change_deg"] < 5.0


def test_session_recorder_writes_session_and_telemetry(tmp_path):
    import gzip
    import json
    import time
    from datetime import datetime, timezone

    from adaptive_jump_recorder.telemetry import SessionMetadata, SessionRecorder

    recorder = SessionRecorder(tmp_path)
    metadata = SessionMetadata(
        session_id="12345678-1234-5678-1234-567812345678",
        started_at_utc=datetime.now(timezone.utc).isoformat(),
        application_name="test-game.exe",
        executable=None,
        process_id=123,
        mouse_dpi=400,
        polling_rate_hz=1000,
        rawaccel_driver_detected=False,
        rawaccel_driver_version=None,
        rawaccel_config_path=None,
        rawaccel_config_snapshot=None,
    )
    session_dir = recorder.start(metadata)
    recorder.add_raw_motion(10, 0, timestamp_ns=time.perf_counter_ns(), device_handle=77)
    recorder.add_raw_motion(0, 10, timestamp_ns=time.perf_counter_ns() + 1_000_000, device_handle=77)
    recorder.stop()

    assert (session_dir / "session.json").is_file()
    assert (session_dir / "telemetry.jsonl.gz").is_file()
    assert (session_dir / "summary.json").is_file()
    with gzip.open(session_dir / "telemetry.jsonl.gz", "rt", encoding="utf-8") as handle:
        rows = [json.loads(line) for line in handle if line.strip()]
    assert len(rows) == 2
    assert rows[0]["device_handle"] == "0x4D"
    summary = json.loads((session_dir / "summary.json").read_text())
    assert summary["sample_count"] == 2
