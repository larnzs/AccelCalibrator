import pytest

from adaptive_jump_recorder.motion_analysis import analyze_telemetry_rows


def _row(timestamp, input_dx, input_dy, output_dx, output_dy):
    return {
        "timestamp_ns": timestamp,
        "dt_ms": 1.0,
        "physical_dx": input_dx,
        "physical_dy": input_dy,
        "output_dx": output_dx,
        "output_dy": output_dy,
        "dx": output_dx,
        "dy": output_dy,
    }


def test_analyzer_separates_hand_input_from_post_accel_output():
    rows = [
        _row(1_000_000, 10, 0, 20, 0),
        _row(2_000_000, 10, 0, 20, 0),
        _row(3_000_000, 0, 10, 0, 30),
    ]

    result = analyze_telemetry_rows(
        rows,
        dpi=400,
        expected_sample_count=3,
        physical_input_user_confirmed=True,
    )

    assert result["data_quality"]["status"] == "verified_dual_channel"
    assert result["data_quality"]["physical_input_coverage_fraction"] == 1.0
    assert result["physical_hand_input"]["path_distance_counts"] == pytest.approx(30.0)
    assert result["physical_hand_input"]["path_distance_cm"] == pytest.approx(0.1905)
    assert result["post_accel_output"]["path_distance_counts"] == pytest.approx(70.0)
    assert result["observed_acceleration_response"]["overall_output_to_input_path_ratio"] == pytest.approx(70 / 30, abs=1e-5)
    assert result["observed_acceleration_response"]["x_absolute_counts_ratio"] == pytest.approx(2.0)
    assert result["observed_acceleration_response"]["y_absolute_counts_ratio"] == pytest.approx(3.0)


def test_output_only_legacy_rows_are_never_mislabeled_as_physical_hand_input():
    rows = [
        {"timestamp_ns": 1_000_000, "dt_ms": 1.0, "dx": 20, "dy": 0},
        {"timestamp_ns": 2_000_000, "dt_ms": 1.0, "dx": 20, "dy": 0},
    ]

    result = analyze_telemetry_rows(
        rows,
        dpi=400,
        expected_sample_count=2,
        physical_input_user_confirmed=True,
    )

    assert result["data_quality"]["status"] == "output_only"
    assert result["physical_hand_input"] is None
    assert result["post_accel_output"]["path_distance_counts"] == pytest.approx(40.0)
    assert result["aim_performance"]["available"] is False
    assert result["optimization"]["status"] == "awaiting_task_performance_data"


def test_partial_physical_input_coverage_is_reported():
    rows = [
        _row(1_000_000, 5, 0, 10, 0),
        {"timestamp_ns": 2_000_000, "dt_ms": 1.0, "dx": 10, "dy": 0},
    ]

    result = analyze_telemetry_rows(
        rows,
        dpi=800,
        expected_sample_count=2,
        physical_input_user_confirmed=True,
    )

    assert result["data_quality"]["status"] == "partial_dual_channel"
    assert result["data_quality"]["physical_input_coverage_fraction"] == 0.5
    assert result["physical_hand_input"]["sample_count"] == 1
    assert result["observed_acceleration_response"]["paired_sample_count"] == 1
    assert result["observed_acceleration_response"]["overall_output_to_input_path_ratio"] == pytest.approx(2.0)


def test_direction_reversal_and_variation_proxies_are_available():
    rows = [
        _row(1_000_000, 10, 0, 14, 0),
        _row(2_000_000, -10, 0, -14, 0),
        _row(3_000_000, 10, 0, 14, 0),
        _row(4_000_000, -10, 0, -14, 0),
    ]
    result = analyze_telemetry_rows(
        rows, dpi=400, physical_input_user_confirmed=True
    )

    assert result["physical_hand_input"]["direction_reversal_count"] >= 2
    assert result["physical_hand_input"]["high_frequency_velocity_residual_percent"] is not None
    assert result["post_accel_output"]["high_frequency_velocity_residual_percent"] is not None



def test_axis_metrics_keep_horizontal_and_vertical_motion_separate():
    rows = [
        _row(1_000_000, 10, 0, 12, 0),
        _row(2_000_000, -10, 5, -12, 6),
        _row(3_000_000, 10, -5, 12, -6),
        _row(4_000_000, -10, 5, -12, 6),
    ]
    result = analyze_telemetry_rows(
        rows,
        dpi=400,
        expected_sample_count=4,
        physical_input_user_confirmed=True,
    )

    hand_axes = result["physical_hand_input"]["axis_metrics"]
    output_axes = result["post_accel_output"]["axis_metrics"]
    assert hand_axes["x"]["absolute_delta_counts"] == 40
    assert hand_axes["y"]["absolute_delta_counts"] == 15
    assert hand_axes["x"]["direction_reversal_count"] == 3
    assert hand_axes["y"]["direction_reversal_count"] == 2
    assert hand_axes["x"]["p95_abs_speed_counts_ms"] == pytest.approx(10.25)
    assert hand_axes["y"]["p95_abs_speed_counts_ms"] == pytest.approx(5.25)
    assert output_axes["x"]["absolute_delta_counts"] == 48
    assert output_axes["y"]["absolute_delta_counts"] == 18
    assert output_axes["x"]["direction_reversal_count"] == 3
    assert output_axes["y"]["direction_reversal_count"] == 2


def test_axis_reversals_do_not_bridge_invalid_timing_gaps():
    rows = [
        {**_row(1_000_000, 10, 0, 10, 0), "timing_valid": True},
        {**_row(2_000_000, -10, 0, -10, 0), "timing_valid": False},
        {**_row(3_000_000, -10, 0, -10, 0), "timing_valid": True},
    ]
    result = analyze_telemetry_rows(
        rows,
        dpi=400,
        physical_input_user_confirmed=True,
    )
    axes = result["physical_hand_input"]["axis_metrics"]
    assert axes["x"]["absolute_delta_counts"] == 30
    assert axes["x"]["direction_reversal_count"] == 0
    assert axes["x"]["timed_sample_count"] == 2


def test_recording_integrity_mismatch_downgrades_dual_channel_status():
    rows = [
        _row(1_000_000, 10, 0, 20, 0),
        _row(2_000_000, 10, 0, 20, 0),
    ]
    result = analyze_telemetry_rows(
        rows,
        dpi=400,
        expected_sample_count=3,
        physical_input_user_confirmed=True,
    )

    assert result["data_quality"]["physical_input_coverage_fraction"] == 1.0
    assert result["data_quality"]["sample_count_matches_expected"] is False
    assert result["data_quality"]["status"] == "incomplete_dual_channel"
    assert "may be incomplete" in result["data_quality"]["warning"]



def test_multiple_physical_devices_are_reported_as_mixed_input():
    rows = [
        {**_row(1_000_000, 10, 0, 20, 0), "device_path": "mouse-A"},
        {**_row(2_000_000, 10, 0, 20, 0), "device_path": "mouse-B"},
    ]
    result = analyze_telemetry_rows(
        rows, dpi=400, physical_input_user_confirmed=True
    )

    assert result["data_quality"]["physical_input_device_count"] == 2
    assert result["data_quality"]["multiple_physical_input_devices"] is True
    assert result["data_quality"]["status"] == "mixed_device_input"
    assert "Multiple physical input devices" in result["data_quality"]["warning"]



def test_foreground_process_changes_are_preserved_for_game_session_filtering():
    rows = [
        {**_row(1_000_000, 10, 0, 20, 0), "foreground_process_id": 100},
        {**_row(2_000_000, 10, 0, 20, 0), "foreground_process_id": 100},
        {**_row(3_000_000, 10, 0, 20, 0), "foreground_process_id": 200},
    ]
    result = analyze_telemetry_rows(
        rows, dpi=400, physical_input_user_confirmed=True
    )

    assert result["foreground_context"]["process_sample_counts"] == {"100": 2, "200": 1}
    assert result["foreground_context"]["unique_process_count"] == 2
    assert result["foreground_context"]["observed_focus_switch_count"] == 1



def test_invalid_timing_keeps_path_distance_but_excludes_velocity_statistics():
    rows = [
        {**_row(1_000_000, 1000, 0, 2000, 0), "timing_valid": False},
        {**_row(2_000_000, 10, 0, 20, 0), "timing_valid": True},
        {**_row(3_000_000, 10, 0, 20, 0), "timing_valid": True},
    ]
    result = analyze_telemetry_rows(
        rows, dpi=400, physical_input_user_confirmed=True
    )

    hand = result["physical_hand_input"]
    output = result["post_accel_output"]
    assert hand["sample_count"] == 3
    assert hand["timed_sample_count"] == 2
    assert hand["path_distance_counts"] == pytest.approx(1020.0)
    assert hand["p95_speed_counts_ms"] == pytest.approx(10.25)
    assert output["timed_sample_count"] == 2
    assert output["path_distance_counts"] == pytest.approx(2040.0)


def test_speed_histogram_does_not_saturate_at_200_counts_per_ms():
    rows = [
        _row(1_000_000 + index * 1_000_000, 300, 0, 300, 0)
        for index in range(20)
    ]
    result = analyze_telemetry_rows(
        rows, dpi=8000, physical_input_user_confirmed=True
    )

    hand = result["physical_hand_input"]
    assert hand["p95_speed_counts_ms"] == pytest.approx(300.25)
    assert hand["p95_speed_histogram_saturated"] is False
    assert hand["speed_histogram_overflow_samples"] == 0
