import json
import time
from datetime import datetime, timezone

from adaptive_jump_recorder.environment_bridge import normalize_environment_event
from adaptive_jump_recorder.telemetry import SessionMetadata, SessionRecorder


def _game_event(event_type, game_session_id, timestamp_ns, received_ns, **extra):
    payload = {
        "schema_version": 2,
        "event_type": event_type,
        "timestamp_ns": (timestamp_ns // 100) * 100,
        "game_session_id": game_session_id,
        "clock_domain": "windows_qpc",
        "clock_frequency_hz": 10_000_000,
        "clock_timestamp_ticks": timestamp_ns // 100,
        "process_id": 4321,
        "mode_key": "sensfinder",
        "session_kind": "sensfinder",
        **extra,
    }
    return normalize_environment_event(payload, received_timestamp_ns=received_ns)


def test_recorder_writes_link_manifest_and_only_marks_matching_qpc_as_comparable(
    tmp_path, monkeypatch
):
    monkeypatch.setattr(
        "adaptive_jump_recorder.telemetry.monotonic_clock_info",
        lambda: {
            "clock_domain": "windows_qpc",
            "clock_frequency_hz": 10_000_000,
            "clock_timestamp_unit": "nanoseconds",
            "cross_process_clock_comparable": True,
        },
    )
    metadata = SessionMetadata(
        session_id="12345678-1234-5678-1234-567812345678",
        started_at_utc=datetime.now(timezone.utc).isoformat(),
        application_name="ValTrainer.exe",
        executable=None,
        process_id=4321,
        mouse_dpi=400,
        polling_rate_hz=1000,
        rawaccel_driver_detected=True,
        rawaccel_driver_version="1.7.0",
        rawaccel_config_path=None,
        rawaccel_config_snapshot={"profile_name": "Synchronous"},
        rawaccel_selected_profile_snapshot_sha256="a" * 64,
        rawaccel_settings_file_sha256="b" * 64,
    )
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(metadata)
    base = (time.perf_counter_ns() // 100) * 100
    game_id = "fedcba9876543210fedcba9876543210"

    events = [
        _game_event("game_session_start", game_id, base, base + 2_000_000),
        _game_event("game_session_heartbeat", game_id, base + 2_000_000_000, base + 2_003_000_000),
        _game_event("game_session_end", game_id, base + 4_000_000_000, base + 4_005_000_000,
                    status="completed"),
    ]
    for event in events:
        assert recorder.add_environment_event(event)
    recorder.stop()

    paired = json.loads((session_dir / "paired_game_sessions.json").read_text(encoding="utf-8"))
    assert paired["recorder_session_id"] == metadata.session_id
    assert len(paired["linked_game_sessions"]) == 1
    link = paired["linked_game_sessions"][0]
    assert link["game_session_id"] == game_id
    assert link["mode_key"] == "sensfinder"
    assert link["start_event_seen"] is True
    assert link["end_event_seen"] is True
    assert link["heartbeat_count"] == 1
    assert link["clock_comparable"] is True
    assert link["transport_latency_ns"]["sample_count"] == 3
    assert link["transport_latency_ns"]["min"] == 2_000_000
    assert link["transport_latency_ns"]["max"] == 5_000_000

    summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
    assert summary["clock"]["domain"] == "windows_qpc"
    assert summary["rawaccel_configuration_fingerprints"]["active_driver_profile_verified"] is False
    assert summary["linked_game_sessions"][0]["game_session_id"] == game_id


def test_recorder_refuses_direct_comparison_when_qpc_frequencies_differ(tmp_path, monkeypatch):
    monkeypatch.setattr(
        "adaptive_jump_recorder.telemetry.monotonic_clock_info",
        lambda: {
            "clock_domain": "windows_qpc",
            "clock_frequency_hz": 10_000_000,
            "clock_timestamp_unit": "nanoseconds",
            "cross_process_clock_comparable": True,
        },
    )
    metadata = SessionMetadata(
        session_id="87654321-4321-8765-4321-876543218765",
        started_at_utc=datetime.now(timezone.utc).isoformat(),
        application_name="ValTrainer.exe",
        executable=None,
        process_id=4321,
        mouse_dpi=400,
        polling_rate_hz=None,
        rawaccel_driver_detected=False,
        rawaccel_driver_version=None,
        rawaccel_config_path=None,
        rawaccel_config_snapshot=None,
    )
    recorder = SessionRecorder(tmp_path)
    session_dir = recorder.start(metadata)
    timestamp = (time.perf_counter_ns() // 100) * 100
    event = _game_event(
        "game_session_start", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        timestamp, timestamp + 1000,
    )
    event["clock_frequency_hz"] = 20_000_000
    assert recorder.add_environment_event(event)
    recorder.stop()

    paired = json.loads((session_dir / "paired_game_sessions.json").read_text(encoding="utf-8"))
    link = paired["linked_game_sessions"][0]
    assert link["clock_comparable"] is False
    assert link["clock_mismatch_event_count"] == 1
    assert link["transport_latency_ns"]["sample_count"] == 0
