import math

import pytest

from adaptive_jump_recorder.mousepad_analysis import (
    accumulate_segment,
    create_heatmap_grid,
    summarize_mousepad_usage,
)


def test_heatmap_accumulates_physical_path_distance_by_cell():
    grid = create_heatmap_grid(20.0, 10.0)

    mapped = accumulate_segment(
        grid,
        2.0,
        5.0,
        12.0,
        5.0,
        20.0,
        10.0,
        10.0,
    )

    assert mapped == pytest.approx(10.0)
    assert sum(sum(row) for row in grid) == pytest.approx(10.0)
    assert sum(sum(1 for value in row if value > 0) for row in grid) > 1


def test_heatmap_clips_path_to_mousepad_edges():
    grid = create_heatmap_grid(20.0, 10.0)

    mapped = accumulate_segment(
        grid,
        -5.0,
        5.0,
        5.0,
        5.0,
        20.0,
        10.0,
        10.0,
    )

    assert mapped == pytest.approx(5.0)
    assert sum(sum(row) for row in grid) == pytest.approx(5.0)


def test_usage_ranges_and_dense_area_report_motion_coverage():
    grid = create_heatmap_grid(30.0, 20.0)
    accumulate_segment(grid, 4.0, 8.0, 14.0, 8.0, 30.0, 20.0, 10.0)
    accumulate_segment(grid, 14.0, 8.0, 14.0, 16.0, 30.0, 20.0, 8.0)

    result = summarize_mousepad_usage(
        grid,
        width_cm=30.0,
        height_cm=20.0,
        start_x_cm=4.0,
        start_y_cm=8.0,
        mapped_path_distance_cm=18.0,
        off_pad_path_distance_cm=0.0,
    )

    assert result["most_frequent_x_range_cm"]["path_fraction"] >= 0.80
    assert result["most_frequent_y_range_cm"]["path_fraction"] >= 0.80
    assert result["most_frequent_area_cm2"] > 0
    assert result["most_frequent_area_path_fraction"] >= 0.80
    assert result["heatmap"]["total_path_distance_cm"] == pytest.approx(18.0)
    assert len(result["heatmap"]["grid_path_distance_cm"]) == len(grid)
    assert len(result["heatmap"]["grid_path_distance_cm"][0]) == len(grid[0])


def test_invalid_mousepad_dimensions_are_rejected():
    with pytest.raises(ValueError):
        create_heatmap_grid(float("nan"), 40.0)



@pytest.mark.parametrize(
    ("start_y", "end_y", "expected_inside_distance"),
    [(-5.0, 5.0, 5.0), (5.0, 15.0, 5.0)],
)
def test_heatmap_clips_both_top_and_bottom_pad_edges(
    start_y, end_y, expected_inside_distance
):
    grid = create_heatmap_grid(20.0, 10.0)
    mapped = accumulate_segment(
        grid,
        10.0,
        start_y,
        10.0,
        end_y,
        20.0,
        10.0,
        abs(end_y - start_y),
    )

    assert mapped == pytest.approx(expected_inside_distance)
    assert sum(sum(row) for row in grid) == pytest.approx(expected_inside_distance)
