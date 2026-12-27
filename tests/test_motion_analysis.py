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
    assert "Multiple physical input devices" in result["data_quality"]["warning"]
