from __future__ import annotations

import math


CM_PER_INCH = 2.54


def mouse_counts_to_cm(dx: float, dy: float, dpi: float) -> float:
    """Convert 2D Raw Input counts to physical mouse travel in centimetres."""
    dpi_value = float(dpi)
    if not math.isfinite(dpi_value) or dpi_value <= 0:
        raise ValueError("DPI must be a finite positive value.")
    return math.hypot(float(dx), float(dy)) * CM_PER_INCH / dpi_value


def rounded_physical_units(distance_cm: float) -> dict[str, float]:
    """Return centimetres and millimetres rounded to two decimal places."""
    cm = float(distance_cm)
    if not math.isfinite(cm) or cm < 0:
        raise ValueError("Distance must be a finite non-negative value.")
    return {
        "cm": round(cm, 2),
        "mm": round(cm * 10.0, 2),
    }
