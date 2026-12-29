from __future__ import annotations

import gzip
import json

import pytest

from adaptive_jump_recorder.rawaccel_replay import (
    _Curve,
    _DeviceReplayState,
    _apply_profile,
    _profile_curve_pair,
    _profile_for_device,
    analyze_rawaccel_replay_file,
)


def _axis(mode="noaccel", **overrides):
    result = {
        "mode": mode,
        "gain_enabled": False,
        "input_offset": 0.0,
        "output_offset": 0.0,
        "jump_input": 5.0,
        "jump_output": 2.0,
        "cap_mode": "output",
        "smooth": 0.0,
        "acceleration": 0.005,
        "decay_rate": 0.1,
        "gamma": 1.0,
        "motivity": 1.5,
        "exponent_classic": 2.0,
        "scale": 1.0,
        "exponent_power": 0.05,
        "limit": 1.5,
        "sync_speed": 5.0,
        "lut_data": [],
    }
    result.update(overrides)
    return result


def _profile(x_axis=None, y_axis=None, **overrides):
    result = {
        "profile_name": "default",
        "horizontal": x_axis or _axis(),
        "vertical": y_axis or _axis(),
        "domain_xy": {"x": 1.0, "y": 1.0},
        "range_xy": {"x": 1.0, "y": 1.0},
        "input_speed": {
            "combined": True,
            "lp_norm": 2.0,
            "input_half_life_ms": 0.0,
            "scale_half_life_ms": 0.0,
            "output_half_life_ms": 0.0,
        },
        "output_dpi": 1000.0,
        "yx_output_dpi_ratio": 1.0,
        "lr_output_dpi_ratio": 1.0,
        "ud_output_dpi_ratio": 1.0,
        "rotation_degrees": 0.0,
        "angle_snapping_degrees": 0.0,
        "input_speed_cap": 0.0,
    }
    result.update(overrides)
    return result


def _config(**overrides):
    result = {
        "resolved": True,
        "source": "per_device",
        "profile": None,
        "dpi": 0,
        "disable": False,
        "set_extra_info": True,
        "poll_time_lock": True,
        "polling_rate_hz": 1000,
        "minimum_time_ms": 0.0625,
        "maximum_time_ms": 100.0,
    }
    result.update(overrides)
    return result


def test_replays_noaccel_as_passthrough():
    profile = _profile()
    state = _DeviceReplayState(profile, _config())
    expected = _apply_profile(profile, state, _config(), 123, -41, 1.0, _profile_curve_pair(profile))
    assert expected[2:] == (123, -41)


def test_replays_jump_legacy_output_exactly_at_and_above_threshold():
    profile = _profile(x_axis=_axis("jump", gain_enabled=False, jump_input=5.0, jump_output=2.0))
    state = _DeviceReplayState(profile, _config())
    result = _apply_profile(profile, state, _config(), 10, 0, 1.0, _profile_curve_pair(profile))
    assert result[2:] == (20, 0)


def test_replays_jump_gain_plateau_in_velocity_mode():
    profile = _profile(x_axis=_axis("jump", gain_enabled=True, jump_input=5.0, jump_output=2.0))
    state = _DeviceReplayState(profile, _config())
    result = _apply_profile(profile, state, _config(), 10, 0, 1.0, _profile_curve_pair(profile))
    assert result[2:] == (15, 0)


def test_by_component_uses_independent_y_curve_and_post_curve_yx_ratio():
    profile = _profile(
        x_axis=_axis("jump", gain_enabled=False, jump_input=5.0, jump_output=2.0),
        y_axis=_axis("noaccel"),
        input_speed={"combined": False, "lp_norm": 2.0},
        yx_output_dpi_ratio=2.0,
    )
    state = _DeviceReplayState(profile, _config())
    result = _apply_profile(profile, state, _config(), 10, 10, 1.0, _profile_curve_pair(profile))
    assert result[2:] == (20, 20)


def test_fractional_output_carry_matches_driver_truncation_sequence():
    profile = _profile(output_dpi=1500.0)
    state = _DeviceReplayState(profile, _config())
    curves = _profile_curve_pair(profile)
    first = _apply_profile(profile, state, _config(), 1, 0, 1.0, curves)
    second = _apply_profile(profile, state, _config(), 1, 0, 1.0, curves)
    third = _apply_profile(profile, state, _config(), 1, 0, 1.0, curves)
    assert [first[2], second[2], third[2]] == [1, 2, 1]


def test_rotation_is_applied_before_acceleration():
    profile = _profile(rotation_degrees=90.0)
    state = _DeviceReplayState(profile, _config())
    result = _apply_profile(profile, state, _config(), 1, 0, 1.0, _profile_curve_pair(profile))
    assert result[2:] == (0, 1)


def test_directional_output_ratios_only_affect_left_and_up():
    profile = _profile(lr_output_dpi_ratio=2.0, ud_output_dpi_ratio=3.0)
    state = _DeviceReplayState(profile, _config())
    result = _apply_profile(profile, state, _config(), -2, -3, 1.0, _profile_curve_pair(profile))
    assert result[2:] == (-4, -9)


def test_lut_velocity_curve_interpolates_and_divides_by_speed():
    curve = _Curve(
        _axis("lut", gain_enabled=True, lut_data=[1.0, 1.0, 10.0, 30.0]),
        "test",
    )
    assert curve(5.5) == pytest.approx(15.5 / 5.5)


@pytest.mark.parametrize(
    ("mode", "gain", "options"),
    [
        ("classic", False, {}),
        ("classic", True, {}),
        ("natural", False, {}),
        ("natural", True, {}),
        ("power", False, {}),
        ("power", True, {}),
        ("synchronous", False, {}),
        ("synchronous", True, {}),
        ("lut", False, {"lut_data": [0.1, 1.0, 10.0, 15.0]}),
        ("lut", True, {"lut_data": [0.1, 0.1, 10.0, 15.0]}),
    ],
)
def test_supported_curve_modes_produce_finite_multiplier(mode, gain, options):
    curve = _Curve(_axis(mode, gain_enabled=gain, **options), mode)
    result = curve(5.0)
    assert result > 0.0
    assert result < float("inf")


def test_device_assignment_uses_device_profile_not_selected_ui_profile():
    first = _profile()
    first["profile_name"] = "default"
    second = _profile()
    second["profile_name"] = "mouse profile"
    snapshot = {"profile_catalog": [first, second]}
    selected, source = _profile_for_device(snapshot, {"profile": "mouse profile"})
    assert selected["profile_name"] == "mouse profile"
    assert source == "per_device_profile_from_settings_snapshot"


def test_auto_time_skips_first_sample_and_then_uses_interarrival_clamped_to_driver_limits():
    profile = _profile()
    state = _DeviceReplayState(profile, _config(poll_time_lock=False, polling_rate_hz=0))
    first = state.time_for_sample(1_000_000_000, _config(poll_time_lock=False, polling_rate_hz=0))
    second = state.time_for_sample(2_000_000_000, _config(poll_time_lock=False, polling_rate_hz=0))
    assert first == (None, "first_sample_interval_unavailable")
    assert second == (1.0, "raw_input_interarrival_estimate")


def test_replay_analyzer_reports_exact_match_for_confirmed_noaccel_device(tmp_path):
    telemetry = tmp_path / "telemetry.jsonl.gz"
    row = {
        "timestamp_ns": 10_000_000,
        "device_path": "HID#VID_1234&PID_5678#device",
        "physical_dx": 8,
        "physical_dy": -3,
        "physical_input_source": "rawaccel_extra_info_user_confirmed",
        "output_dx": 8,
        "output_dy": -3,
    }
    with gzip.open(telemetry, "wt", encoding="utf-8") as stream:
        stream.write(json.dumps(row) + "\n")

    profile = _profile()
    snapshot = {
        "parse_status": "valid",
        "file_version": "1.7.0",
        "profile_catalog": [profile],
    }
    result = analyze_rawaccel_replay_file(
        telemetry,
        snapshot,
        {row["device_path"]: _config()},
        physical_input_user_confirmed=True,
    )
    assert result["status"] == "comparison_complete"
    assert result["samples_compared"] == 1
    assert result["exact_pair_match_rate"] == 1.0
    assert result["devices"][0]["device_profile"] == "default"


def test_replay_is_disabled_without_explicit_original_input_confirmation(tmp_path):
    telemetry = tmp_path / "telemetry.jsonl.gz"
    with gzip.open(telemetry, "wt", encoding="utf-8") as stream:
        stream.write("{}\n")
    result = analyze_rawaccel_replay_file(
        telemetry,
        {"parse_status": "valid", "file_version": "1.7.0"},
        {},
        physical_input_user_confirmed=False,
    )
    assert result["status"] == "original_input_not_confirmed"
    assert result["active_driver_profile_verified"] is False
