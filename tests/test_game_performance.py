from __future__ import annotations

import math

from adaptive_jump_recorder.game_performance import (
    analyze_empirical_response_shape,
    analyze_target_performance,
    evaluate_model_sufficiency,
)


def _frame(index, focus_id, t, x, radius=0.5, y=0.0, dx=0.0, dy=0.0):
    return {"Index": index, "FocusId": focus_id, "T": t, "FocusYaw": x, "FocusPitch": y, "FocusRadiusDeg": radius, "AppliedDx": dx, "AppliedDy": dy}


def _performance_fixture():
    frames = []
    frame_index = 0
    paths = [
        (1, [1.0, 0.8, 0.4, 0.2, 0.1]),
        (2, [4.0, 3.0, 2.0, 1.0, 0.2]),
        (3, [12.0, 8.0, 4.0, 0.4, -1.0, -0.8]),
        (4, [12.0, 10.0, 9.0, 8.0, 7.0]),
    ]
    for focus_id, errors in paths:
        for i, error in enumerate(errors):
            frames.append(_frame(frame_index, focus_id, i * 0.02 + focus_id, error))
            frame_index += 1
        frames.append(_frame(frame_index, 0, focus_id + 0.2, 0.0))
        frame_index += 1
    return {
        "Frames": frames,
        "Shots": [
            {"FocusId": 1, "T": 1.08, "Zone": 0},
            {"FocusId": 2, "T": 2.08, "Zone": -1},
            {"FocusId": 3, "T": 3.10, "Zone": 1},
        ],
        "AppliedInputEvents": [
            {"FrameIndex": i, "Dx": (-1.0 if i % 2 else 1.0), "Dy": 1.0}
            for i in range(frame_index)
        ],
    }


def _response_rows(shape: str, sample_count: int = 160):
    rows = []
    for index in range(sample_count):
        speed = 0.2 + (index / max(1, sample_count - 1)) * 9.0
        gain = 1.5 if shape == "constant" else (1.0 if speed < 4.8 else 2.2) if shape == "two_regime" else 1.0 + 0.35 * math.log(speed)
        rows.append({
            "timestamp_ns": 1_000_000_000 + index * 10_000_000,
            "device_path": "one_mouse",
            "timing_valid": True,
            "physical_input_source": "rawaccel_extra_info_user_confirmed",
            "dt_ms": 10.0,
            "physical_dx": round(speed * 100.0),
            "physical_dy": round(speed * 50.0),
            "output_dx": round(round(speed * 100.0) * gain),
            "output_dy": round(round(speed * 50.0) * gain),
            "input_speed_counts_ms": math.hypot(round(speed * 100.0), round(speed * 50.0)) / 10.0,
        })
    return rows


def test_target_performance_reports_angular_ranges_overshoot_undershoot_and_hits():
    result = analyze_target_performance(_performance_fixture())
    assert result["status"] == "available"
    assert result["by_range"]["short"]["episode_count"] == 1
    assert result["by_range"]["medium"]["episode_count"] == 1
    assert result["by_range"]["long"]["episode_count"] == 2
    long_episodes = [item for item in result["episodes"] if item["range"] == "long"]
    assert long_episodes[0]["acquisition"]["overshoot_observed"] is True
    assert long_episodes[1]["acquisition"]["undershoot_observed"] is True
    assert result["by_range"]["short"]["shots"]["hit_rate_percent"] == 100.0
    assert result["by_range"]["medium"]["shots"]["hit_rate_percent"] == 0.0


def test_target_performance_needs_target_context():
    result = analyze_target_performance({"Frames": [], "Shots": []})
    assert result["status"] == "target_context_unavailable"
    assert result["overall"] is None


def test_model_requires_user_confirmed_original_input():
    result = analyze_empirical_response_shape(_response_rows("constant"), physical_input_user_confirmed=False)
    assert result["status"] == "unavailable"
    assert result["reason"] == "original_input_channel_not_user_confirmed"


def test_empirical_model_identifies_constant_response():
    result = analyze_empirical_response_shape(_response_rows("constant"), physical_input_user_confirmed=True)
    assert result["status"] == "available"
    assert result["model_fits"]["classification"] == "single_regime_sufficient"


def test_empirical_model_identifies_two_regime_response():
    result = analyze_empirical_response_shape(_response_rows("two_regime"), physical_input_user_confirmed=True)
    assert result["status"] == "available"
    assert result["model_fits"]["classification"] == "two_regime_response_supported"


def test_empirical_model_identifies_smooth_speed_response():
    result = analyze_empirical_response_shape(_response_rows("smooth"), physical_input_user_confirmed=True)
    assert result["status"] == "available"
    assert result["model_fits"]["classification"] == "smooth_speed_dependent_response_supported"


def test_model_shape_refuses_multiple_devices():
    rows = _response_rows("constant")
    rows[-1]["device_path"] = "second_mouse"
    result = analyze_empirical_response_shape(rows, physical_input_user_confirmed=True)
    assert result["status"] == "unavailable"
    assert result["reason"] == "multiple_mouse_devices_cannot_be_attributed_to_one_game_stream"


def test_model_sufficiency_waits_for_short_medium_long_outcomes():
    response = analyze_empirical_response_shape(_response_rows("two_regime"), physical_input_user_confirmed=True)
    performance = analyze_target_performance(_performance_fixture())
    result = evaluate_model_sufficiency(response, performance, {"status": "comparison_complete", "samples_compared": 100, "exact_pair_match_rate": 0.95})
    assert result["status"] == "collect_more_data"
    assert result["decision"] == "insufficient_short_medium_long_outcome_coverage"
    assert result["profile_replay_consistency"]["status"] == "strong_snapshot_consistency"


def test_model_sufficiency_recommends_candidate_ab_test_only_with_coverage():
    response = analyze_empirical_response_shape(_response_rows("smooth"), physical_input_user_confirmed=True)
    ranges = {label: {"episode_count": 3} for label in ("short", "medium", "long")}
    result = evaluate_model_sufficiency(response, {"status": "available", "by_range": ranges}, {"status": "comparison_complete", "samples_compared": 120, "exact_pair_match_rate": 0.94})
    assert result["status"] == "decision_ready"
    assert result["decision"] == "richer_smooth_curve_is_a_candidate_for_controlled_ab_test"
    assert "randomized" in result["recommendation"]


def test_phase5_correlates_per_axis_input_with_target_relative_motion():
    frames = [
        _frame(0, 9, 1.00, 4.0, y=2.0, dx=0.0, dy=0.0),
        _frame(1, 9, 1.02, 3.8, y=2.1, dx=2.0, dy=1.0),
        _frame(2, 9, 1.04, 3.4, y=2.3, dx=4.0, dy=2.0),
        _frame(3, 9, 1.06, 3.2, y=2.4, dx=2.0, dy=1.0),
    ]
    result = analyze_target_performance({"Frames": frames})
    response = result["episodes"][0]["applied_input"]["target_relative_motion_response"]
    assert response["horizontal"]["pearson_correlation"] > 0.9999
    assert response["vertical"]["pearson_correlation"] > 0.9999
    assert response["horizontal"]["target_motion_degrees_per_input_count"] > 0
    assert response["vertical"]["target_motion_degrees_per_input_count"] > 0


def test_phase6_reports_independent_x_and_y_response_models():
    result = analyze_empirical_response_shape(_response_rows("smooth"), physical_input_user_confirmed=True)
    assert result["axis_models"]["x"]["status"] == "available"
    assert result["axis_models"]["y"]["status"] == "available"
    assert result["axis_models"]["x"]["model_fits"]["classification"] == "smooth_speed_dependent_response_supported"
    assert result["axis_models"]["y"]["model_fits"]["classification"] == "smooth_speed_dependent_response_supported"


def test_model_sufficiency_requires_both_axis_models():
    rows = _response_rows("smooth")
    for row in rows:
        row["physical_dy"] = 0
        row["output_dy"] = 0
    response = analyze_empirical_response_shape(rows, physical_input_user_confirmed=True)
    ranges = {label: {"episode_count": 3} for label in ("short", "medium", "long")}
    result = evaluate_model_sufficiency(response, {"by_range": ranges}, {"status": "comparison_complete"})
    assert result["status"] == "collect_more_data"
    assert result["decision"] == "insufficient_x_y_axis_response_data"
    assert result["axis_response_models"]["x"]["status"] == "available"
    assert result["axis_response_models"]["y"]["status"] == "unavailable"


def test_model_sufficiency_identifies_different_x_and_y_shapes():
    rows = _response_rows("smooth")
    for row in rows:
        row["output_dy"] = round(row["physical_dy"] * 1.5)
    response = analyze_empirical_response_shape(rows, physical_input_user_confirmed=True)
    ranges = {label: {"episode_count": 3} for label in ("short", "medium", "long")}
    result = evaluate_model_sufficiency(response, {"status": "available", "by_range": ranges}, {"status": "comparison_complete"})
    assert result["status"] == "decision_ready"
    assert result["axis_response_shape_classifications"]["x"] == "smooth_speed_dependent_response_supported"
    assert result["axis_response_shape_classifications"]["y"] == "single_regime_sufficient"
    assert result["decision"] == "x_y_response_shapes_differ_candidate_for_controlled_ab_test"


def test_model_sufficiency_requires_available_target_performance_report():
    response = analyze_empirical_response_shape(_response_rows("smooth"), physical_input_user_confirmed=True)
    ranges = {label: {"episode_count": 3} for label in ("short", "medium", "long")}
    result = evaluate_model_sufficiency(response, {"status": "limited_target_context", "by_range": ranges}, {"status": "comparison_complete"})
    assert result["status"] == "collect_more_data"
    assert result["decision"] == "insufficient_target_performance_quality"
    assert result["outcome_coverage"]["performance_status"] == "limited_target_context"


def test_model_sufficiency_refuses_a_narrow_observed_speed_range():
    rows = _response_rows("constant")
    for row in rows:
        row["input_speed_counts_ms"] = 3.0
    result = analyze_empirical_response_shape(rows, physical_input_user_confirmed=True)
    assert result["status"] == "unavailable"
    assert result["reason"] == "insufficient_input_speed_diversity"
    assert result["speed_coverage"]["range_ratio"] == 1.0
