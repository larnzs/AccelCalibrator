from __future__ import annotations

import gzip
import json

from adaptive_jump_recorder.game_input_analysis import analyze_end_to_end_input


def _write_gzip_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(path, "wt", encoding="utf-8") as stream:
        json.dump(value, stream)


def _link(game_id, *, frequency=10_000_000, comparable=True):
    return {
        "game_session_id": game_id,
        "mode_key": "sensfinder",
        "session_kind": "sensfinder",
        "clock_domain": "windows_qpc",
        "clock_frequency_hz": frequency,
        "process_id": 4321,
        "clock_comparable": comparable,
        "start_event_seen": True,
        "end_event_seen": True,
        "heartbeat_count": 1,
        "start_timestamp_ns": 1_000_000_000,
        "end_timestamp_ns": 1_200_000_000,
    }


def _raw_rows():
    rows = []
    for index in range(10):
        timestamp = 1_010_000_000 + index * 10_000_000
        dx = 2 if index % 2 == 0 else 0
        dy = 1 if index % 3 == 0 else 0
        rows.append({
            "timestamp_ns": timestamp,
            "device_path": r"\\?\HID#VID_1234&PID_5678#A",
            "foreground_process_id": 4321,
            "output_dx": dx,
            "output_dy": dy,
            "physical_dx": dx,
            "physical_dy": dy,
            "physical_input_source": "rawaccel_extra_info_user_confirmed",
        })
    return rows


def _applied_events():
    events = []
    for index in range(10):
        timestamp = 1_010_000_000 + index * 10_000_000
        dx = 2 if index % 2 == 0 else 0
        dy = 1 if index % 3 == 0 else 0
        events.append({
            "MonotonicTimestampNs": timestamp,
            "Dx": dx,
            "Dy": dy,
            "CurrentSensitivity": 1.0,
            "ZoomSensitivityMultiplier": 1.0,
            "ViewZoom": 1.0,
            "BaseYawBefore": 0.0,
            "BasePitchBefore": 0.0,
            "BaseYawAfter": dx * 0.07,
            "BasePitchAfter": max(-89.0, min(89.0, -dy * 0.07)),
            "ViewYawBefore": 0.0,
            "ViewPitchBefore": 0.0,
            "ViewYaw": dx * 0.07,
            "ViewPitch": max(-89.0, min(89.0, -dy * 0.07)),
        })
    return events


def _make_fixture(tmp_path, *, frequency=10_000_000):
    game_id = "0123456789abcdef0123456789abcdef"
    game_root = tmp_path / "telemetry" / "sensfinder"
    filename = f"20261229_120000_sensfinder_{game_id[:8]}.json.gz"
    _write_gzip_json(game_root / filename, {
        "SchemaVersion": 2,
        "SessionId": game_id,
        "ModeKey": "sensfinder",
        "SessionKind": "sensfinder",
        "ClockDomain": "windows_qpc",
        "ClockFrequencyHz": frequency,
        "AppliedInputEvents": _applied_events(),
        "DroppedAppliedInputEvents": 0,
    })
    raw_path = tmp_path / "session" / "telemetry.jsonl.gz"
    raw_path.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(raw_path, "wt", encoding="utf-8") as stream:
        for row in _raw_rows():
            stream.write(json.dumps(row) + "\n")
    return game_id, raw_path


def test_joins_exact_valtrainer_session_and_checks_camera_transform(tmp_path):
    game_id, raw_path = _make_fixture(tmp_path)
    result = analyze_end_to_end_input(
        raw_path, [_link(game_id)],
        recorder_clock_domain="windows_qpc",
        recorder_clock_frequency_hz=10_000_000,
        recorder_clock_comparable=True,
        physical_input_user_confirmed=True,
        valtrainer_roots=[tmp_path],
    )

    assert result["status"] == "available"
    session = result["sessions"][0]
    assert session["status"] == "available"
    assert session["raw_input_post_driver"]["sample_count"] == 10
    assert session["valtrainer_applied_input"]["sample_count"] == 10
    assert session["post_driver_to_game"]["best_lag_ms"] == 0
    assert session["camera_transform"]["status"] == "validated"
    assert session["camera_transform"]["yaw_transform_error"]["max_abs_error_deg"] == 0
    assert session["physical_input_to_game"]["available"] is True
    assert session["performance_evaluation"]["status"] == "target_context_unavailable"
    assert session["empirical_response_shape"]["reason"] == "no_trusted_timed_physical_samples"
    assert session["model_sufficiency_decision"]["decision"] == "insufficient_physical_input_response_data"


def test_refuses_cross_clock_or_mismatched_qpc_frequency(tmp_path):
    game_id, raw_path = _make_fixture(tmp_path, frequency=20_000_000)
    result = analyze_end_to_end_input(
        raw_path, [_link(game_id)],
        recorder_clock_domain="windows_qpc",
        recorder_clock_frequency_hz=10_000_000,
        recorder_clock_comparable=True,
        physical_input_user_confirmed=True,
        valtrainer_roots=[tmp_path],
    )
    assert result["status"] == "clock_not_comparable"
    assert result["sessions"][0]["status"] == "clock_not_comparable"


def test_game_input_comparison_does_not_depend_on_original_input_confirmation(tmp_path):
    game_id, raw_path = _make_fixture(tmp_path)
    result = analyze_end_to_end_input(
        raw_path, [_link(game_id)],
        recorder_clock_domain="windows_qpc",
        recorder_clock_frequency_hz=10_000_000,
        recorder_clock_comparable=True,
        physical_input_user_confirmed=False,
        valtrainer_roots=[tmp_path],
    )
    session = result["sessions"][0]
    assert session["post_driver_to_game"]["available"] is True
    assert session["physical_input_to_game"]["available"] is False
    assert session["physical_input_to_game"]["trusted_sample_count"] == 0


def test_reports_when_matching_valtrainer_session_file_is_missing(tmp_path):
    game_id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    raw_path = tmp_path / "telemetry.jsonl.gz"
    raw_path.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(raw_path, "wt", encoding="utf-8"):
        pass
    result = analyze_end_to_end_input(
        raw_path, [_link(game_id)],
        recorder_clock_domain="windows_qpc",
        recorder_clock_frequency_hz=10_000_000,
        recorder_clock_comparable=True,
        physical_input_user_confirmed=False,
        valtrainer_roots=[tmp_path],
    )
    assert result["status"] == "valtrainer_session_file_not_found"


def test_ignores_raw_input_recorded_while_another_process_is_foreground(tmp_path):
    game_id, raw_path = _make_fixture(tmp_path)
    extra = {
        "timestamp_ns": 1_050_000_000,
        "device_path": r"\\?\HID#VID_1234&PID_5678#A",
        "foreground_process_id": 9999,
        "output_dx": 1000,
        "output_dy": 1000,
        "physical_dx": 1000,
        "physical_dy": 1000,
        "physical_input_source": "rawaccel_extra_info_user_confirmed",
    }
    with gzip.open(raw_path, "at", encoding="utf-8") as stream:
        stream.write(json.dumps(extra) + "\n")
    result = analyze_end_to_end_input(
        raw_path, [_link(game_id)],
        recorder_clock_domain="windows_qpc",
        recorder_clock_frequency_hz=10_000_000,
        recorder_clock_comparable=True,
        physical_input_user_confirmed=True,
        valtrainer_roots=[tmp_path],
    )
    session = result["sessions"][0]
    assert session["raw_input_foreground_filter"]["raw_samples_in_link_window"] == 11
    assert session["raw_input_foreground_filter"]["samples_matching_game_foreground"] == 10
    assert session["raw_input_foreground_filter"]["samples_with_other_foreground_pid"] == 1
    assert session["raw_input_post_driver"]["sample_count"] == 10
