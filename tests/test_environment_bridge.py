import json
import socket
import threading
import time

import pytest

from adaptive_jump_recorder.environment_bridge import (
    EnvironmentEventBridge,
    EnvironmentEventValidationError,
    normalize_environment_event,
)


def test_normalizes_crosshair_event_and_preserves_source_clock():
    event = normalize_environment_event(
        {
            "schema_version": 1,
            "event_type": "crosshair_position",
            "timestamp_ns": 123456789,
            "trial_id": "trial-1",
            "coordinate_space": "screen_pixels",
            "crosshair_position": {"x": 960, "y": 540},
            "viewport": {"width": 1920, "height": 1080},
        },
        received_timestamp_ns=123456999,
    )

    assert event["timestamp_ns"] == 123456789
    assert event["source_timestamp_ns"] == 123456789
    assert event["received_timestamp_ns"] == 123456999
    assert event["clock_source"] == "sender_monotonic"
    assert event["crosshair_position"] == {"x": 960.0, "y": 540.0}
    assert event["viewport"] == {"width": 1920.0, "height": 1080.0}


def test_validates_and_normalizes_valtrainer_qpc_session_link():
    timestamp = time.perf_counter_ns()
    event = normalize_environment_event(
        {
            "schema_version": 2,
            "event_type": "game_session_start",
            "timestamp_ns": (timestamp // 100) * 100,
            "game_session_id": "0123456789abcdef0123456789abcdef",
            "clock_domain": "windows_qpc",
            "clock_frequency_hz": 10_000_000,
            "clock_timestamp_ticks": timestamp // 100,
            "process_id": 4321,
            "mode_key": "sensfinder",
            "session_kind": "sensfinder",
            "rawaccel_profile_name": "Synchronous",
        },
        received_timestamp_ns=timestamp + 1_000_000,
    )

    assert event["game_session_id"] == "0123456789abcdef0123456789abcdef"
    assert event["clock_domain"] == "windows_qpc"
    assert event["clock_frequency_hz"] == 10_000_000
    assert event["process_id"] == 4321
    assert event["rawaccel_profile_name"] == "Synchronous"
    assert event["schema_version"] == 2


def test_game_session_link_requires_shared_qpc_clock_declaration():
    payload = {
        "schema_version": 2,
        "event_type": "game_session_start",
        "timestamp_ns": time.perf_counter_ns(),
        "game_session_id": "0123456789abcdef0123456789abcdef",
        "clock_domain": "process_local",
        "clock_frequency_hz": 10_000_000,
        "clock_timestamp_ticks": 100,
        "process_id": 4321,
        "mode_key": "drill",
        "session_kind": "drill",
    }
    with pytest.raises(EnvironmentEventValidationError, match="windows_qpc"):
        normalize_environment_event(payload)


def test_game_session_link_rejects_inconsistent_qpc_tick_conversion():
    timestamp = time.perf_counter_ns()
    payload = {
        "schema_version": 2,
        "event_type": "game_session_start",
        "timestamp_ns": timestamp + 10_000,
        "game_session_id": "0123456789abcdef0123456789abcdef",
        "clock_domain": "windows_qpc",
        "clock_frequency_hz": 10_000_000,
        "clock_timestamp_ticks": timestamp // 100,
        "process_id": 4321,
        "mode_key": "drill",
        "session_kind": "drill",
    }
    with pytest.raises(EnvironmentEventValidationError, match="does not match"):
        normalize_environment_event(payload)


def test_game_session_link_must_use_schema_v2():
    payload = {
        "schema_version": 1,
        "event_type": "game_session_start",
        "timestamp_ns": time.perf_counter_ns(),
        "game_session_id": "0123456789abcdef0123456789abcdef",
        "clock_domain": "windows_qpc",
        "clock_frequency_hz": 10_000_000,
        "clock_timestamp_ticks": 100,
        "process_id": 4321,
        "mode_key": "drill",
        "session_kind": "drill",
    }
    with pytest.raises(EnvironmentEventValidationError, match="schema_version 2"):
        normalize_environment_event(payload)


def test_target_update_requires_position_identifier_and_coordinate_space():
    with pytest.raises(EnvironmentEventValidationError, match="target_position"):
        normalize_environment_event(
            {
                "event_type": "target_update",
                "trial_id": "trial-1",
                "target_id": "target-1",
                "target_distance_m": 1.0,
                "coordinate_space": "screen_pixels",
            }
        )


def test_normalized_screen_coordinates_must_be_inside_viewport():
    with pytest.raises(EnvironmentEventValidationError, match="within 0..1"):
        normalize_environment_event(
            {
                "event_type": "target_spawn",
                "trial_id": "trial-1",
                "target_id": "target-1",
                "coordinate_space": "normalized_screen",
                "target_position": {"x": 1.2, "y": 0.5},
            }
        )


def test_rejects_non_finite_coordinates_and_unknown_event_types():
    with pytest.raises(EnvironmentEventValidationError, match="finite"):
        normalize_environment_event(
            {
                "event_type": "crosshair_position",
                "trial_id": "trial-invalid",
                "coordinate_space": "screen_pixels",
                "crosshair_position": {"x": float("nan"), "y": 10},
            }
        )
    with pytest.raises(EnvironmentEventValidationError, match="unsupported"):
        normalize_environment_event(
            {
                "event_type": "arbitrary_payload",
                "trial_id": "trial-invalid",
            }
        )


def test_loopback_udp_bridge_receives_valid_event_and_stops_cleanly():
    received = []
    got_event = threading.Event()
    bridge = EnvironmentEventBridge(
        lambda event: (received.append(event), got_event.set()),
        port=0,
    )
    ok, message = bridge.start()
    assert ok, message
    assert bridge.bound_address is not None

    sender = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        payload = {
            "schema_version": 1,
            "event_type": "target_spawn",
            "timestamp_ns": time.perf_counter_ns(),
            "trial_id": "trial-smoke",
            "target_id": "target-A",
            "target_distance_m": 1.0,
            "coordinate_space": "normalized_screen",
            "target_position": {"x": 0.5, "y": 0.5},
            "target_velocity": {"x": -0.1, "y": 0.0},
            "target_radius": 0.025,
        }
        sender.sendto(
            json.dumps(payload).encode("utf-8"),
            bridge.bound_address,
        )
        assert got_event.wait(1.0)
        deadline = time.monotonic() + 1.0
        while bridge.accepted_count < 1 and time.monotonic() < deadline:
            time.sleep(0.005)
        assert received[0]["event_type"] == "target_spawn"
        assert received[0]["target_id"] == "target-A"
        assert bridge.accepted_count == 1
    finally:
        sender.close()
        bridge.stop()

    assert not bridge.running
    assert bridge.bound_address is None


def test_recorder_queue_rejection_is_not_counted_as_accepted():
    bridge = EnvironmentEventBridge(lambda _event: False, port=0)
    ok, message = bridge.start()
    assert ok, message
    sender = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        payload = {
            "schema_version": 1,
            "event_type": "trial_start",
            "timestamp_ns": time.perf_counter_ns(),
            "trial_id": "trial-queue-full",
        }
        sender.sendto(json.dumps(payload).encode("utf-8"), bridge.bound_address)
        deadline = time.monotonic() + 1.0
        while bridge.invalid_count < 1 and time.monotonic() < deadline:
            time.sleep(0.005)
        assert bridge.accepted_count == 0
        assert bridge.invalid_count == 1
        assert "queue was full" in bridge.last_error
        assert bridge.running
    finally:
        sender.close()
        bridge.stop()


def test_rejects_oversized_datagram_without_stopping_receiver():
    bridge = EnvironmentEventBridge(lambda _event: None, port=0)
    ok, message = bridge.start()
    assert ok, message
    sender = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        sender.sendto(b" " * 9000, bridge.bound_address)
        deadline = time.monotonic() + 1.0
        while bridge.invalid_count == 0 and time.monotonic() < deadline:
            time.sleep(0.01)
        assert bridge.invalid_count == 1
        assert bridge.running
    finally:
        sender.close()
        bridge.stop()
