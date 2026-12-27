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


def calculate_base_cm360(
    hardware_dpi: float,
    game_sensitivity: float,
    game_yaw_deg_per_count: float,
    *,
    rawaccel_output_dpi: float = 1000.0,
    rawaccel_device_dpi: float = 0.0,
) -> dict[str, float]:
    """Calculate unaccelerated cm/360 from DPI, game sensitivity and Raw Accel scaling.

    Raw Accel Output DPI is a multiplier relative to 1000. A non-zero device
    DPI setting normalizes the packet scale by 1000 / configured_device_dpi.
    A zero device DPI leaves counts unnormalized. Acceleration is deliberately
    excluded: its effect is speed-dependent and must be measured per speed band.
    """
    values = {
        "hardware_dpi": float(hardware_dpi),
        "game_sensitivity": float(game_sensitivity),
        "game_yaw_deg_per_count": float(game_yaw_deg_per_count),
        "rawaccel_output_dpi": float(rawaccel_output_dpi),
        "rawaccel_device_dpi": float(rawaccel_device_dpi),
    }
    if any(not math.isfinite(value) for value in values.values()):
        raise ValueError("cm/360 inputs must be finite numbers.")
    if values["hardware_dpi"] <= 0:
        raise ValueError("Hardware DPI must be positive.")
    if values["game_sensitivity"] <= 0:
        raise ValueError("Game sensitivity must be positive.")
    if values["game_yaw_deg_per_count"] <= 0:
        raise ValueError("Game yaw must be positive.")
    if values["rawaccel_output_dpi"] <= 0:
        raise ValueError("Raw Accel Output DPI must be positive.")
    if values["rawaccel_device_dpi"] < 0:
        raise ValueError("Raw Accel device DPI cannot be negative.")

    device_normalization = (
        1000.0 / values["rawaccel_device_dpi"]
        if values["rawaccel_device_dpi"] > 0
        else 1.0
    )
    rawaccel_output_multiplier = values["rawaccel_output_dpi"] / 1000.0
    effective_output_dpi = (
        values["hardware_dpi"]
        * rawaccel_output_multiplier
        * device_normalization
    )
    cm_per_360 = (
        360.0 * CM_PER_INCH
        / (
            effective_output_dpi
            * values["game_sensitivity"]
            * values["game_yaw_deg_per_count"]
        )
    )
    return {
        "cm_per_360": round(cm_per_360, 2),
        "mm_per_360": round(cm_per_360 * 10.0, 2),
        "effective_output_dpi": round(effective_output_dpi, 4),
        "rawaccel_output_multiplier": round(rawaccel_output_multiplier, 6),
        "rawaccel_device_normalization_factor": round(device_normalization, 6),
    }
