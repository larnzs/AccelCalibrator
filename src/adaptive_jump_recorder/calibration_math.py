from __future__ import annotations

import math


CM_PER_INCH = 2.54
DEGREES_PER_TURN = 360.0
HAND_MOVEMENT_RANGES_CM = (
    (0.0, 1.0, "0–1 cm"),
    (1.0, 2.0, "1–2 cm"),
    (2.0, 5.0, "2–5 cm"),
    (5.0, 10.0, "5–10 cm"),
    (10.0, 20.0, "10–20 cm"),
    (20.0, 40.0, "20–40 cm"),
    (40.0, float("inf"), "40+ cm"),
)


def calculate_cm_per_360(dpi: float, sensitivity: float, yaw_degrees_per_count: float = 0.022) -> float:
    """Calculate baseline physical centimetres for a 360-degree turn.

    This is the game's linear, unaccelerated baseline. A speed-dependent
    acceleration curve changes effective turn distance during motion.
    """
    values = (float(dpi), float(sensitivity), float(yaw_degrees_per_count))
    if not all(math.isfinite(value) and value > 0 for value in values):
        raise ValueError("DPI, sensitivity, and yaw factor must be finite positive values.")
    return (DEGREES_PER_TURN * CM_PER_INCH) / (
        values[0] * values[1] * values[2]
    )


def mouse_counts_to_cm(dx: float, dy: float, dpi: float) -> float:
    """Convert a 2D raw-mouse count displacement to physical centimetres."""
    dpi_value = float(dpi)
    if not math.isfinite(dpi_value) or dpi_value <= 0:
        raise ValueError("DPI must be a finite positive value.")
    return math.hypot(float(dx), float(dy)) * CM_PER_INCH / dpi_value


def meters_to_centimeters(distance_m: float) -> float:
    value = float(distance_m)
    if not math.isfinite(value) or value < 0:
        raise ValueError("Distance must be a finite non-negative value.")
    return value * 100.0


def meters_to_millimeters(distance_m: float) -> float:
    value = float(distance_m)
    if not math.isfinite(value) or value < 0:
        raise ValueError("Distance must be a finite non-negative value.")
    return value * 1000.0


def distance_bin_1m(distance_m: float) -> int:
    """Map a manually recorded 1.00–100.00 m trial into a 1 m bin."""
    value = float(distance_m)
    if not math.isfinite(value) or not 1.0 <= value <= 100.0:
        raise ValueError("Target distance must be between 1.00 and 100.00 metres.")
    return min(100, max(1, int(math.floor(value))))


def hand_movement_range(distance_cm: float) -> str:
    """Return a descriptive bin for the physical path length of one movement burst."""
    value = max(0.0, float(distance_cm))
    for lower, upper, label in HAND_MOVEMENT_RANGES_CM:
        if lower <= value < upper:
            return label
    return HAND_MOVEMENT_RANGES_CM[-1][2]


def rounded_physical_units(distance_cm: float) -> dict[str, float]:
    """Return centimetres and millimetres rounded for display/export."""
    cm = float(distance_cm)
    return {
        "cm": round(cm, 2),
        "mm": round(cm * 10.0, 2),
    }
