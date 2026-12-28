import pytest

from adaptive_jump_recorder.rawaccel_calculator import (
    calculate_axis_comparison,
    calculate_xy_response,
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


def _profile(base_dpi=750.0):
    return {
        "profile_name": "screenshot-example",
        "horizontal": _jump_axis(jump_output=2.0),
        "vertical": _jump_axis(jump_output=4.0),
        "output_dpi": base_dpi,
        "yx_output_dpi_ratio": 1.0,
        "lr_output_dpi_ratio": 1.0,
        "ud_output_dpi_ratio": 1.0,
        "domain_xy": {"x": 1.0, "y": 1.0},
        "range_xy": {"x": 1.0, "y": 1.0},
        "input_speed": {"combined": False, "lp_norm": 2.0},
    }


def test_jump_gain_curve_approaches_jump_output_at_high_speed():
    result = jump_acceleration_multiplier(
        60.0, jump_input=5.0, jump_output=2.0, smooth=1.0, gain_enabled=True
    )
    assert result == pytest.approx(1.916, abs=0.01)
    assert jump_acceleration_multiplier(
        100000.0, 5.0, 2.0, 1.0, True
    ) == pytest.approx(2.0, abs=0.001)


def test_by_component_uses_independent_x_and_y_jump_profiles():
    profile = _profile()
    result = calculate_axis_comparison(
        profile,
        60.0,
        application_mode="by_component",
    )

    x = result["horizontal"]["x"]
    y = result["vertical"]["y"]

    assert x["plateau_sensitivity"] == pytest.approx(1.5)
    assert y["plateau_sensitivity"] == pytest.approx(3.0)
    assert y["final_sensitivity"] > x["final_sensitivity"]
    assert y["final_sensitivity"] / x["final_sensitivity"] == pytest.approx(1.9565, abs=0.002)


def test_yx_ratio_multiplies_the_complete_y_output_including_baseline():
    profile = _profile()
    profile["yx_output_dpi_ratio"] = 2.0

    result = calculate_xy_response(
        profile, 0.0, 0.0, application_mode="by_component"
    )

    assert result["x"]["final_sensitivity"] == pytest.approx(0.75)
    assert result["y"]["final_sensitivity"] == pytest.approx(1.5)
    assert result["y"]["plateau_sensitivity"] == pytest.approx(6.0)


def test_range_scales_only_acceleration_delta_while_yx_ratio_scales_everything():
    profile = _profile()
    result = calculate_xy_response(
        profile,
        0.0,
        100000.0,
        application_mode="by_component",
        range_y=2.0,
        yx_ratio=1.0,
    )
    # Base 0.75 * [1 + (JumpOutput 4 - 1) * Range 2] = 5.25
    assert result["y"]["plateau_sensitivity"] == pytest.approx(5.25)


def test_whole_ignores_the_independent_vertical_curve():
    profile = _profile()
    result = calculate_xy_response(
        profile, 0.0, 60.0, application_mode="whole"
    )
    expected_shared = jump_acceleration_multiplier(60.0, 5.0, 2.0, 1.0, True)

    assert result["y"]["curve_multiplier"] == pytest.approx(expected_shared)
    assert result["y"]["plateau_sensitivity"] == pytest.approx(1.5)


def test_whole_uses_directional_range_and_domain_weighted_lp_speed():
    profile = _profile()
    result = calculate_xy_response(
        profile,
        10.0,
        10.0,
        application_mode="whole",
        domain_x=2.0,
        domain_y=1.0,
        range_x=1.0,
        range_y=2.0,
        lp_norm=2.0,
    )
    assert result["whole_shared_curve"]["curve_input_speed"] == pytest.approx(
        (20.0**2 + 10.0**2) ** 0.5
    )
    assert result["whole_shared_curve"]["effective_range_weight"] == pytest.approx(1.5)


def test_domain_y_stretches_the_vertical_curve_input_speed():
    profile = _profile()
    result = calculate_xy_response(
        profile,
        0.0,
        10.0,
        application_mode="by_component",
        domain_y=2.0,
    )
    assert result["y"]["curve_input_speed"] == pytest.approx(20.0)


def test_negative_direction_output_ratios_are_applied_after_acceleration():
    profile = _profile()
    profile["ud_output_dpi_ratio"] = 1.5
    profile["lr_output_dpi_ratio"] = 0.5
    result = calculate_xy_response(
        profile, -10.0, -10.0, application_mode="by_component"
    )
    assert result["x"]["directional_output_ratio"] == pytest.approx(0.5)
    assert result["y"]["directional_output_ratio"] == pytest.approx(1.5)


def test_profile_mode_follows_whole_or_by_component_flag():
    profile = _profile()
    profile["input_speed"]["combined"] = True
    whole = calculate_xy_response(profile, 0.0, 60.0, application_mode=None)
    assert whole["application_mode"] == "whole"

    profile["input_speed"]["combined"] = False
    component = calculate_xy_response(profile, 0.0, 60.0, application_mode=None)
    assert component["application_mode"] == "by_component"


def test_jump_sensitivity_mode_and_unsmoothed_jump():
    assert jump_acceleration_multiplier(2.0, 5.0, 2.0, 0.0, False) == 1.0
    assert jump_acceleration_multiplier(8.0, 5.0, 4.0, 0.0, False) == 4.0


def test_non_jump_modes_are_explicitly_rejected():
    profile = _profile()
    profile["vertical"]["mode"] = "classic"
    with pytest.raises(ValueError, match="calculator currently models the Jump curve"):
        calculate_xy_response(profile, 0.0, 60.0, application_mode="by_component")



def test_synchronous_limits_use_reciprocal_motivity_and_base_multiplier():
    from adaptive_jump_recorder.rawaccel_calculator import calculate_synchronous_limits

    result = calculate_synchronous_limits(
        base_sensitivity=0.75,
        motivity=1.5,
    )

    assert result["curve_minimum_multiplier"] == pytest.approx(1 / 1.5)
    assert result["curve_maximum_multiplier"] == pytest.approx(1.5)
    assert result["minimum_sensitivity"] == pytest.approx(0.5)
    assert result["maximum_sensitivity"] == pytest.approx(1.125)


def test_synchronous_solver_finds_motivity_for_target_minimum():
    from adaptive_jump_recorder.rawaccel_calculator import (
        solve_synchronous_motivity_for_minimum,
    )

    required = solve_synchronous_motivity_for_minimum(
        base_sensitivity=0.75,
        target_minimum_sensitivity=0.5,
    )
    assert required == pytest.approx(1.5)


def test_synchronous_solver_accounts_for_range_and_post_multiplier():
    from adaptive_jump_recorder.rawaccel_calculator import (
        calculate_synchronous_limits,
        solve_synchronous_motivity_for_minimum,
    )

    limits = calculate_synchronous_limits(
        base_sensitivity=0.75,
        motivity=2.0,
        range_weight=0.5,
        post_multiplier=2.0,
    )
    assert limits["minimum_sensitivity"] == pytest.approx(1.125)
    required = solve_synchronous_motivity_for_minimum(
        base_sensitivity=0.75,
        target_minimum_sensitivity=1.125,
        range_weight=0.5,
        post_multiplier=2.0,
    )
    assert required == pytest.approx(2.0)


def test_synchronous_curve_is_one_at_sync_speed_and_reciprocal_at_limits():
    from adaptive_jump_recorder.rawaccel_calculator import synchronous_curve_multiplier

    assert synchronous_curve_multiplier(
        5.0, sync_speed=5.0, motivity=2.0, gamma=1.0, smooth=0.5
    ) == pytest.approx(1.0)
    assert synchronous_curve_multiplier(
        0.0, sync_speed=5.0, motivity=2.0, gamma=1.0, smooth=0.5
    ) == pytest.approx(0.5)
    assert synchronous_curve_multiplier(
        1e12, sync_speed=5.0, motivity=2.0, gamma=1.0, smooth=0.5
    ) == pytest.approx(2.0)


def test_synchronous_unsmoothed_curve_uses_log_space_clamp():
    from adaptive_jump_recorder.rawaccel_calculator import synchronous_curve_multiplier

    low = synchronous_curve_multiplier(
        1.0, sync_speed=4.0, motivity=2.0, gamma=1.0, smooth=0.0
    )
    midpoint = synchronous_curve_multiplier(
        4.0, sync_speed=4.0, motivity=2.0, gamma=1.0, smooth=0.0
    )
    high = synchronous_curve_multiplier(
        16.0, sync_speed=4.0, motivity=2.0, gamma=1.0, smooth=0.0
    )
    assert low == pytest.approx(0.5)
    assert midpoint == pytest.approx(1.0)
    assert high == pytest.approx(2.0)


def test_synchronous_gain_mode_integrates_gain_curve_into_sensitivity():
    from adaptive_jump_recorder.rawaccel_calculator import (
        synchronous_effective_multiplier,
        synchronous_curve_multiplier,
    )

    args = (5.0, 2.0, 1.0, 0.5)
    direct = synchronous_curve_multiplier(5.0, *args)
    gain_integrated = synchronous_effective_multiplier(
        5.0, 5.0, 2.0, 1.0, 0.5, gain_enabled=True
    )
    assert direct == pytest.approx(1.0)
    assert 0.5 < gain_integrated < 1.0


def test_synchronous_invalid_parameters_are_rejected():
    from adaptive_jump_recorder.rawaccel_calculator import (
        calculate_synchronous_limits,
        synchronous_curve_multiplier,
    )

    with pytest.raises(ValueError, match="Motivity"):
        calculate_synchronous_limits(0.75, 0.5)
    with pytest.raises(ValueError, match="Sync speed"):
        synchronous_curve_multiplier(1.0, 0.0, 2.0, 1.0, 0.5)



def test_synchronous_pair_solver_fits_point_75_to_1_point_5():
    from adaptive_jump_recorder.rawaccel_calculator import (
        calculate_synchronous_limits,
        solve_synchronous_parameters_for_limits,
    )

    result = solve_synchronous_parameters_for_limits(
        target_minimum_sensitivity=0.75,
        target_maximum_sensitivity=1.5,
        range_weight=1.0,
        post_multiplier=1.0,
    )

    assert result["motivity"] == pytest.approx(2.0**0.5)
    assert result["base_sensitivity"] == pytest.approx((0.75 * 1.5) ** 0.5)
    assert result["output_dpi"] == pytest.approx((0.75 * 1.5) ** 0.5 * 1000.0)
    assert result["nearest_integer_output_dpi"] == 1061.0
    assert result["nearest_integer_minimum_sensitivity"] == pytest.approx(0.75024, abs=0.0001)
    assert result["nearest_integer_maximum_sensitivity"] == pytest.approx(1.50048, abs=0.0001)
    assert result["calculated_minimum_sensitivity"] == pytest.approx(0.75)
    assert result["calculated_maximum_sensitivity"] == pytest.approx(1.5)

    verify = calculate_synchronous_limits(
        result["base_sensitivity"],
        result["motivity"],
        result["range_weight"],
        result["post_multiplier"],
    )
    assert verify["minimum_sensitivity"] == pytest.approx(0.75)
    assert verify["maximum_sensitivity"] == pytest.approx(1.5)


def test_synchronous_pair_solver_accounts_for_range_and_yx_post_multiplier():
    from adaptive_jump_recorder.rawaccel_calculator import (
        solve_synchronous_parameters_for_limits,
    )

    result = solve_synchronous_parameters_for_limits(
        target_minimum_sensitivity=0.75,
        target_maximum_sensitivity=1.5,
        range_weight=0.75,
        post_multiplier=2.0,
    )

    assert result["motivity"] > 1.0
    assert result["base_sensitivity"] > 0.0
    assert result["calculated_minimum_sensitivity"] == pytest.approx(0.75)
    assert result["calculated_maximum_sensitivity"] == pytest.approx(1.5)
    assert result["output_dpi"] == pytest.approx(result["base_sensitivity"] * 1000.0)


def test_synchronous_pair_solver_rejects_different_limits_when_range_is_zero():
    from adaptive_jump_recorder.rawaccel_calculator import (
        solve_synchronous_parameters_for_limits,
    )

    with pytest.raises(ValueError, match="Range is 0"):
        solve_synchronous_parameters_for_limits(
            target_minimum_sensitivity=0.75,
            target_maximum_sensitivity=1.5,
            range_weight=0.0,
        )
