import pytest

from adaptive_jump_recorder.rawaccel_calculator import (
    calculate_y_axis_comparison,
    jump_acceleration_multiplier,
)


def _jump_axis(jump_input=5.0, jump_output=2.0, smooth=1.0, gain=True):
    return {
        "mode": "jump",
        "gain_enabled": gain,
        "jump_input": jump_input,
        "jump_output": jump_output,
        "smooth": smooth,
    }


def _profile():
    return {
        "profile_name": "screenshot-example",
        "horizontal": _jump_axis(),
        "vertical": _jump_axis(),
        "output_dpi": 750.0,
        "yx_output_dpi_ratio": 1.0,
        "domain_xy": {"x": 1.0, "y": 1.0},
        "range_xy": {"x": 1.0, "y": 2.0},
        "input_speed": {"combined": True, "lp_norm": 2.0},
    }


def test_jump_gain_curve_matches_upstream_smooth_integral():
    result = jump_acceleration_multiplier(
        60.0, jump_input=5.0, jump_output=2.0, smooth=1.0, gain_enabled=True
    )
    assert result == pytest.approx(1.916, abs=0.01)


def test_yx_ratio_multiplies_the_entire_post_acceleration_output():
    profile = _profile()
    result = calculate_y_axis_comparison(
        profile,
        60.0,
        domain_y=1.0,
        range_y=1.0,
        yx_ratio=2.0,
    )
    raw_curve = result["whole_yx_ratio"]["curve_multiplier"]
    expected = 0.75 * raw_curve * 2.0

    assert result["whole_yx_ratio"]["final_sensitivity"] == pytest.approx(expected)
    assert result["whole_yx_ratio"]["final_sensitivity"] == pytest.approx(2.874, abs=0.02)
    assert result["x_reference"]["plateau_sensitivity"] == pytest.approx(1.5)
    assert result["whole_yx_ratio"]["plateau_sensitivity"] == pytest.approx(3.0)


def test_range_y_scales_only_the_acceleration_delta_around_one():
    profile = _profile()
    result = calculate_y_axis_comparison(
        profile,
        60.0,
        domain_y=1.0,
        range_y=2.0,
        yx_ratio=1.0,
    )
    raw_curve = result["whole_range_y"]["curve_multiplier"]
    expected_curve = 1.0 + (raw_curve - 1.0) * 2.0
    expected_sensitivity = 0.75 * expected_curve

    assert result["whole_range_y"]["range_adjusted_multiplier"] == pytest.approx(expected_curve)
    assert result["whole_range_y"]["final_sensitivity"] == pytest.approx(expected_sensitivity)
    assert result["whole_range_y"]["final_sensitivity"] == pytest.approx(2.124, abs=0.02)
    assert result["whole_range_y"]["plateau_sensitivity"] == pytest.approx(2.25)


def test_by_component_uses_the_independent_vertical_jump_curve():
    profile = _profile()
    result = calculate_y_axis_comparison(
        profile,
        20.0,
        domain_y=1.0,
        range_y=1.0,
        yx_ratio=1.0,
        vertical_curve_override=_jump_axis(jump_input=10.0, jump_output=2.5),
    )
    assert result["by_component_y"]["curve_multiplier"] == pytest.approx(
        jump_acceleration_multiplier(20.0, 10.0, 2.5, 1.0, True)
    )
    assert result["by_component_y"]["curve_multiplier"] != pytest.approx(
        result["whole_range_y"]["curve_multiplier"]
    )


def test_current_profile_switches_between_whole_and_by_component():
    profile = _profile()
    whole = calculate_y_axis_comparison(profile, 60.0)
    assert whole["current_mode"] == "Whole"
    assert whole["current"]["curve_multiplier"] == pytest.approx(
        whole["whole_range_y"]["curve_multiplier"]
    )

    profile["input_speed"]["combined"] = False
    component = calculate_y_axis_comparison(profile, 60.0)
    assert component["current_mode"] == "By Component"
    assert component["current"]["curve_multiplier"] == pytest.approx(
        component["by_component_y"]["curve_multiplier"]
    )


def test_jump_sensitivity_mode_and_unsmoothed_jump():
    assert jump_acceleration_multiplier(2.0, 5.0, 2.0, 0.0, False) == 1.0
    assert jump_acceleration_multiplier(8.0, 5.0, 2.0, 0.0, False) == 2.0


def test_non_jump_modes_are_explicitly_rejected():
    profile = _profile()
    profile["horizontal"]["mode"] = "classic"
    with pytest.raises(ValueError, match="currently implements the Jump curve"):
        calculate_y_axis_comparison(profile, 60.0)
