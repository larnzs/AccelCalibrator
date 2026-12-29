from __future__ import annotations

import math
from typing import Any


MIN_GRID_CELLS = 24
MAX_GRID_CELLS = 160
DEFAULT_RANGE_COVERAGE = 0.80


def create_heatmap_grid(width_cm: float, height_cm: float) -> list[list[float]]:
    """Create a roughly 1 cm/cell heatmap, with bounded memory use."""
    width = float(width_cm)
    height = float(height_cm)
    if not math.isfinite(width) or not math.isfinite(height) or width <= 0 or height <= 0:
        raise ValueError("Mousepad dimensions must be finite positive values.")
    columns = max(MIN_GRID_CELLS, min(MAX_GRID_CELLS, int(math.ceil(width))))
    rows = max(MIN_GRID_CELLS, min(MAX_GRID_CELLS, int(math.ceil(height))))
    return [[0.0 for _ in range(columns)] for _ in range(rows)]


def _clip_segment(
    x0: float, y0: float, x1: float, y1: float, width: float, height: float
) -> tuple[float, float, float, float] | None:
    """Clip a segment to the physical mousepad rectangle (Liang-Barsky)."""
    dx = x1 - x0
    dy = y1 - y0
    p_values = (-dx, dx, -dy, dy)
    q_values = (x0, width - x0, y0, height - y0)
    lower, upper = 0.0, 1.0

    for p_value, q_value in zip(p_values, q_values):
        if abs(p_value) < 1e-12:
            if q_value < 0:
                return None
            continue
        ratio = q_value / p_value
        if p_value < 0:
            if ratio > upper:
                return None
            lower = max(lower, ratio)
        else:
            if ratio < lower:
                return None
            upper = min(upper, ratio)

    if upper < lower:
        return None
    return (
        x0 + lower * dx,
        y0 + lower * dy,
        x0 + upper * dx,
        y0 + upper * dy,
    )


def accumulate_segment(
    grid: list[list[float]],
    x0_cm: float,
    y0_cm: float,
    x1_cm: float,
    y1_cm: float,
    width_cm: float,
    height_cm: float,
    path_distance_cm: float,
) -> float:
    """Distribute the in-bounds portion of a movement segment across heatmap cells.

    Cell weights are centimetres of physical path travelled, not packet counts or
    dwell time. The returned value is the amount of path mapped inside the pad.
    """
    if not grid or not grid[0]:
        return 0.0
    distance = max(0.0, float(path_distance_cm))
    if distance <= 0:
        return 0.0

    width = float(width_cm)
    height = float(height_cm)
    full_dx = float(x1_cm) - float(x0_cm)
    full_dy = float(y1_cm) - float(y0_cm)
    full_length = math.hypot(full_dx, full_dy)
    if full_length <= 1e-12:
        return 0.0

    clipped = _clip_segment(
        float(x0_cm), float(y0_cm), float(x1_cm), float(y1_cm), width, height
    )
    if clipped is None:
        return 0.0

    cx0, cy0, cx1, cy1 = clipped
    clip_length = math.hypot(cx1 - cx0, cy1 - cy0)
    mapped_distance = distance * min(1.0, clip_length / full_length)
    if mapped_distance <= 0:
        return 0.0

    rows = len(grid)
    columns = len(grid[0])
    cell_width = width / columns
    cell_height = height / rows
    clipped_dx = cx1 - cx0
    clipped_dy = cy1 - cy0
    steps = max(
        1,
        min(
            512,
            int(math.ceil(max(abs(clipped_dx) / cell_width, abs(clipped_dy) / cell_height) * 2)),
        ),
    )
    weight_per_step = mapped_distance / steps

    for step in range(1, steps + 1):
        fraction = step / steps
        x = cx0 + clipped_dx * fraction
        y = cy0 + clipped_dy * fraction
        column = min(columns - 1, max(0, int(x / cell_width)))
        row = min(rows - 1, max(0, int(y / cell_height)))
        grid[row][column] += weight_per_step

    return mapped_distance


def _shortest_interval(
    weights: list[float], size_cm: float, coverage: float
) -> dict[str, float] | None:
    """Return the shortest contiguous axis range containing the requested path mass."""
    total = sum(weights)
    if total <= 0:
        return None

    target = total * coverage
    bin_width = size_cm / len(weights)
    left = 0
    window_weight = 0.0
    best: tuple[int, int, float] | None = None

    for right, value in enumerate(weights):
        window_weight += value
        while left <= right and window_weight - weights[left] >= target:
            window_weight -= weights[left]
            left += 1
        if window_weight >= target:
            candidate_width = right - left + 1
            if best is None or candidate_width < best[1] - best[0]:
                best = (left, right + 1, window_weight)

    if best is None:
        return None
    start, end, covered_weight = best
    start_cm = start * bin_width
    end_cm = min(size_cm, end * bin_width)
    return {
        "min_cm": round(start_cm, 2),
        "max_cm": round(end_cm, 2),
        "range_cm": round(end_cm - start_cm, 2),
        "path_fraction": round(covered_weight / total, 4),
    }


def summarize_mousepad_usage(
    grid: list[list[float]],
    width_cm: float,
    height_cm: float,
    start_x_cm: float,
    start_y_cm: float,
    mapped_path_distance_cm: float,
    off_pad_path_distance_cm: float,
    coverage: float = DEFAULT_RANGE_COVERAGE,
) -> dict[str, Any]:
    """Summarize active X/Y ranges and the highest-density path region."""
    if not grid or not grid[0]:
        raise ValueError("Heatmap grid cannot be empty.")
    if not 0 < coverage <= 1:
        raise ValueError("Coverage must be greater than 0 and at most 1.")

    rows = len(grid)
    columns = len(grid[0])
    cell_width = float(width_cm) / columns
    cell_height = float(height_cm) / rows
    x_weights = [sum(grid[row][column] for row in range(rows)) for column in range(columns)]
    y_weights = [sum(row) for row in grid]
    total_weight = sum(x_weights)

    x_range = _shortest_interval(x_weights, float(width_cm), coverage)
    y_range = _shortest_interval(y_weights, float(height_cm), coverage)

    positive_cells = [
        (float(grid[row][column]), row, column)
        for row in range(rows)
        for column in range(columns)
        if grid[row][column] > 0
    ]
    positive_cells.sort(key=lambda item: item[0], reverse=True)

    selected_cells = 0
    selected_weight = 0.0
    min_column = columns
    max_column = -1
    min_row = rows
    max_row = -1
    target_weight = total_weight * coverage
    for value, row, column in positive_cells:
        selected_cells += 1
        selected_weight += value
        min_column = min(min_column, column)
        max_column = max(max_column, column)
        min_row = min(min_row, row)
        max_row = max(max_row, row)
        if selected_weight >= target_weight:
            break

    if selected_cells:
        area_cm2 = selected_cells * cell_width * cell_height
        area_bounds = {
            "x_min_cm": round(min_column * cell_width, 2),
            "x_max_cm": round(min(float(width_cm), (max_column + 1) * cell_width), 2),
            "y_min_cm": round(min_row * cell_height, 2),
            "y_max_cm": round(min(float(height_cm), (max_row + 1) * cell_height), 2),
        }
        area_fraction = selected_weight / total_weight if total_weight else 0.0
    else:
        area_cm2 = 0.0
        area_bounds = None
        area_fraction = 0.0

    max_cell_distance = max((value for row in grid for value in row), default=0.0)
    return {
        "enabled": True,
        "pad_width_cm": round(float(width_cm), 2),
        "pad_height_cm": round(float(height_cm), 2),
        "start_position_cm": {
            "x_from_left": round(float(start_x_cm), 2),
            "y_from_top": round(float(start_y_cm), 2),
        },
        "range_coverage_fraction": coverage,
        "most_frequent_x_range_cm": x_range,
        "most_frequent_y_range_cm": y_range,
        "most_frequent_area_cm2": round(area_cm2, 2),
        "most_frequent_area_bounds_cm": area_bounds,
        "most_frequent_area_path_fraction": round(area_fraction, 4),
        "mapped_path_distance_cm": round(float(mapped_path_distance_cm), 2),
        "off_pad_path_distance_cm": round(float(off_pad_path_distance_cm), 2),
        "heatmap": {
            "columns": columns,
            "rows": rows,
            "cell_width_cm": round(cell_width, 4),
            "cell_height_cm": round(cell_height, 4),
            "total_path_distance_cm": round(total_weight, 2),
            "max_cell_path_distance_cm": round(max_cell_distance, 3),
            "grid_path_distance_cm": [
                [round(float(value), 3) for value in row] for row in grid
            ],
        },
        "notes": [
            "The path is reconstructed by integrating Raw Accel's original pre-acceleration X/Y deltas decoded from ExtraInformation, anchored to the user-selected start position.",
            "Heatmap intensity is physical path distance travelled through each cell; it is not stationary dwell time.",
            "Only movement inside the configured mousepad rectangle is included in the heatmap.",
            "Physical deltas are sourced from Raw Accel setExtraInfo, not post-driver X/Y output; they describe hand movement and are not a measurement of on-screen pointer travel.",
            "The X and Y ranges are the shortest independent axis intervals containing the configured share of mapped path distance.",
            "The dense area is the sum of the highest-density cells needed to contain the configured share of mapped path distance; it may consist of separate patches.",
        ],
    }
