from __future__ import annotations

import math


CM_PER_INCH = 2.54
HAND_MOVEMENT_RANGES_CM = (
    (0.0, 1.0, "0–1 cm"),
    (1.0, 2.0, "1–2 cm"),
    (2.0, 5.0, "2–5 cm"),
    (5.0, 10.0, "5–10 cm"),
    (10.0, 20.0, "10–20 cm"),
    (20.0, 40.0, "20–40 cm"),
    (40.0, float("inf"), "40+ cm"),
)


def mouse_counts_to_cm(dx: float, dy: float, dpi: float) -> float:
    """Convert 2D Raw Input counts to physical mouse travel in centimetres."""
    dpi_value = float(dpi)
    if not math.isfinite(dpi_value) or dpi_value <= 0:
        raise ValueError("DPI must be a finite positive value.")
    return math.hypot(float(dx), float(dy)) * CM_PER_INCH / dpi_value


def hand_movement_range(distance_cm: float) -> str:
    """Classify one continuous mouse-movement burst by its physical path length."""
    value = max(0.0, float(distance_cm))
    for lower, upper, label in HAND_MOVEMENT_RANGES_CM:
        if lower <= value < upper:
            return label
    return HAND_MOVEMENT_RANGES_CM[-1][2]


def rounded_physical_units(distance_cm: float) -> dict[str, float]:
    """Return centimetres and millimetres rounded to two decimal places."""
    cm = float(distance_cm)
    if not math.isfinite(cm) or cm < 0:
        raise ValueError("Distance must be a finite non-negative value.")
    return {
        "cm": round(cm, 2),
        "mm": round(cm * 10.0, 2),
    }
