from __future__ import annotations

import math
from typing import Any


def _number(value: Any, name: str, default: float | None = None) -> float:
    if value is None:
        if default is None:
            raise ValueError(f"{name} is missing from the Raw Accel profile.")
        value = default
    try:
        result = float(value)
    except (TypeError, ValueError) as exc:
        raise ValueError(f"{name} must be a number.") from exc
    if not math.isfinite(result):
        raise ValueError(f"{name} must be finite.")
    return result


def _softplus(value: float) -> float:
    # Stable equivalent of log(1 + exp(value)).
    if value > 40.0:
        return value
    if value < -40.0:
        return math.exp(value)
    return math.log1p(math.exp(value))


def jump_acceleration_multiplier(
    input_speed: float,
    jump_input: float,
    jump_output: float,
    smooth: float,
    gain_enabled: bool = True,
) -> float:
    """Evaluate Raw Accel's Jump curve using the upstream C++ implementation.

    The UI's Jump Output is the final sensitivity at the top of the jump.
    Raw Accel stores its delta from 1 internally, hence step_y = output - 1.
    """
    speed = _number(input_speed, "Input speed")
    threshold = _number(jump_input, "Jump Input")
    output = _number(jump_output, "Jump Output")
    smoothing = _number(smooth, "Smooth")

    if speed < 0:
        raise ValueError("Input speed cannot be negative.")
    if threshold <= 0:
        raise ValueError("Jump Input must be greater than zero.")
    if output < 0:
        raise ValueError("Jump Output cannot be negative.")
    if not 0.0 <= smoothing <= 1.0:
        raise ValueError("Smooth must be between 0 and 1.")

    step_y = output - 1.0
    rate_inverse = smoothing * threshold
    smooth_rate = 0.0 if rate_inverse < 1.0 else (2.0 * math.pi) / rate_inverse

    if gain_enabled:
        if speed <= 0.0:
            return 1.0

        if smooth_rate != 0.0:
            def smooth_antiderivative(x: float) -> float:
                z = smooth_rate * (threshold - x)
                return step_y * (x + _softplus(z) / smooth_rate)

            constant = -smooth_antiderivative(0.0)
            return 1.0 + (smooth_antiderivative(speed) + constant) / speed

        if speed < threshold:
            return 1.0
        return 1.0 + step_y * (speed - threshold) / speed

    if smooth_rate != 0.0:
        z = smooth_rate * (threshold - speed)
        if z >= 40.0:
            smooth_value = 0.0
        elif z <= -40.0:
            smooth_value = step_y
        else:
            smooth_value = step_y / (1.0 + math.exp(z))
        return 1.0 + smooth_value

    if speed < threshold:
        return 1.0
    return 1.0 + step_y


def _axis_curve(
    axis: dict[str, Any],
    speed: float,
    domain: float,
    range_weight: float,
    label: str,
) -> dict[str, float]:
    mode = str(axis.get("mode") or "").lower()
    if mode != "jump":
        raise ValueError(
            f"{label} uses '{mode or 'unknown'}' acceleration. "
            "The calculator currently implements the Jump curve shown in your Raw Accel screenshots."
        )

    domain_value = _number(domain, f"{label} Domain")
    range_value = _number(range_weight, f"{label} Range")
    if domain_value <= 0:
        raise ValueError(f"{label} Domain must be greater than zero.")
    if range_value < 0:
        raise ValueError(f"{label} Range cannot be negative.")

    curve_input_speed = speed * domain_value
    curve_multiplier = jump_acceleration_multiplier(
        curve_input_speed,
        _number(axis.get("jump_input"), f"{label} Jump Input"),
        _number(axis.get("jump_output"), f"{label} Jump Output"),
        _number(axis.get("smooth"), f"{label} Smooth", 0.0),
        bool(axis.get("gain_enabled", True)),
    )
    # Raw Accel's callback_template: 1 + (accel_fn(x) - 1) * range_weight.
    ranged_multiplier = 1.0 + (curve_multiplier - 1.0) * range_value
    return {
        "curve_input_speed": curve_input_speed,
        "curve_multiplier": curve_multiplier,
        "range_adjusted_multiplier": ranged_multiplier,
    }


def _scenario(
    axis: dict[str, Any],
    input_speed: float,
    domain: float,
    range_weight: float,
    base_sensitivity: float,
    yx_ratio: float,
    label: str,
) -> dict[str, float]:
    ratio = _number(yx_ratio, f"{label} Y/X Ratio")
    if ratio <= 0:
        raise ValueError(f"{label} Y/X Ratio must be greater than zero.")
    evaluated = _axis_curve(axis, input_speed, domain, range_weight, label)
    final_sensitivity = (
        base_sensitivity * evaluated["range_adjusted_multiplier"] * ratio
    )
    plateau_curve = _number(axis.get("jump_output"), f"{label} Jump Output")
    plateau_after_range = 1.0 + (plateau_curve - 1.0) * _number(
        range_weight, f"{label} Range"
    )
    plateau_sensitivity = base_sensitivity * plateau_after_range * ratio
    return {
        **evaluated,
        "base_sensitivity": base_sensitivity,
        "yx_ratio": ratio,
        "final_sensitivity": final_sensitivity,
        "output_velocity": input_speed * final_sensitivity,
        "plateau_curve_multiplier": plateau_curve,
        "plateau_range_adjusted_multiplier": plateau_after_range,
        "plateau_sensitivity": plateau_sensitivity,
    }


def calculate_y_axis_comparison(
    profile: dict[str, Any],
    input_speed: float,
    *,
    domain_y: float | None = None,
    range_y: float | None = None,
    yx_ratio: float | None = None,
    vertical_curve_override: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Compare Raw Accel's Whole/Range, Whole/Y-X Ratio and By Component paths.

    The input is a pure vertical movement, so Whole mode's directional weight
    resolves to Range Y and its domain-weighted Lp speed resolves to |Y|*DomainY.
    The calculator uses profile Output DPI / 1000 as the sensitivity multiplier.
    """
    speed = _number(input_speed, "Input speed")
    if speed < 0:
        raise ValueError("Input speed cannot be negative.")

    horizontal = profile.get("horizontal") or {}
    vertical = profile.get("vertical") or {}
    if vertical_curve_override:
        vertical = {**vertical, **vertical_curve_override}

    domain_xy = profile.get("domain_xy") or {}
    range_xy = profile.get("range_xy") or {}
    input_speed_settings = profile.get("input_speed") or {}
    domain_x_default = _number(domain_xy.get("x"), "Domain X", 1.0)
    domain_y_default = _number(domain_xy.get("y"), "Domain Y", 1.0)
    range_x_default = _number(range_xy.get("x"), "Range X", 1.0)
    range_y_default = _number(range_xy.get("y"), "Range Y", 1.0)
    ratio_default = _number(profile.get("yx_output_dpi_ratio"), "Y/X Ratio", 1.0)
    output_dpi = _number(profile.get("output_dpi"), "Output DPI")
    base_sensitivity = output_dpi / 1000.0
    if base_sensitivity <= 0:
        raise ValueError("Output DPI must be greater than zero.")

    actual_domain_y = domain_y_default if domain_y is None else _number(domain_y, "Domain Y")
    actual_range_y = range_y_default if range_y is None else _number(range_y, "Range Y")
    actual_ratio = ratio_default if yx_ratio is None else _number(yx_ratio, "Y/X Ratio")
    if actual_domain_y <= 0 or actual_range_y < 0 or actual_ratio <= 0:
        raise ValueError("Domain Y and Y/X Ratio must be positive; Range Y cannot be negative.")

    whole_range = _scenario(
        horizontal, speed, actual_domain_y, actual_range_y,
        base_sensitivity, 1.0, "Whole / Range Y"
    )
    whole_ratio = _scenario(
        horizontal, speed, actual_domain_y, 1.0,
        base_sensitivity, actual_ratio, "Whole / Y-X Ratio"
    )
    by_component = _scenario(
        vertical, speed, actual_domain_y, actual_range_y,
        base_sensitivity, 1.0, "By Component / Y"
    )

    combined = bool(input_speed_settings.get("combined", True))
    current_axis = horizontal if combined else vertical
    current_mode = "Whole" if combined else "By Component"
    current = _scenario(
        current_axis, speed, actual_domain_y, actual_range_y,
        base_sensitivity, actual_ratio, f"Current profile ({current_mode})"
    )
    x_reference = _scenario(
        horizontal, speed, domain_x_default, range_x_default,
        base_sensitivity, 1.0, "X reference"
    )

    return {
        "profile_name": str(profile.get("profile_name") or "(unnamed profile)"),
        "input_speed": speed,
        "output_dpi": output_dpi,
        "base_sensitivity": base_sensitivity,
        "domain_y": actual_domain_y,
        "range_y": actual_range_y,
        "yx_ratio": actual_ratio,
        "current_mode": current_mode,
        "x_reference": x_reference,
        "current": current,
        "whole_range_y": whole_range,
        "whole_yx_ratio": whole_ratio,
        "by_component_y": by_component,
        "limitations": [
            "The calculation is for pure vertical movement; diagonal movement uses a direction-dependent Whole-mode calculation or separate X/Y component curves.",
            "It models the Jump curve exactly, but does not model EMA smoothing over time, output smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization.",
            "Output velocity is expressed in the same counts/ms scale as the input chart, assuming the profile's default device DPI normalization is zero and U/D output ratio is 1.",
            "The profile is read from settings.json; this does not verify that the selected profile is assigned to the physical mouse.",
        ],
    }
