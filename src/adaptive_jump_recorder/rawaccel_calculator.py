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
    """Stable equivalent of log(1 + exp(value))."""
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
    """Evaluate the Raw Accel Jump curve from common/accel-jump.hpp.

    In Gain mode, Jump Output is the high-speed gain plateau. The sensitivity
    shown by Raw Accel is the integrated gain curve, so it starts at 1 and
    approaches Jump Output as speed increases.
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
    input_speed: float,
    domain: float,
    range_weight: float,
    base_sensitivity: float,
    output_ratio: float,
    label: str,
) -> dict[str, float]:
    mode = str(axis.get("mode") or "").lower()
    if mode != "jump":
        raise ValueError(
            f"{label} uses '{mode or 'unknown'}' acceleration. "
            "The calculator currently models the Jump curve exactly; "
            "other Raw Accel curve styles are not approximated."
        )

    domain_value = _number(domain, f"{label} Domain")
    range_value = _number(range_weight, f"{label} Range")
    ratio_value = _number(output_ratio, f"{label} output ratio")
    if domain_value <= 0:
        raise ValueError(f"{label} Domain must be greater than zero.")
    if range_value < 0:
        raise ValueError(f"{label} Range cannot be negative.")
    if ratio_value <= 0:
        raise ValueError(f"{label} output ratio must be greater than zero.")

    curve_speed = abs(input_speed) * domain_value
    curve_multiplier = jump_acceleration_multiplier(
        curve_speed,
        _number(axis.get("jump_input"), f"{label} Jump Input"),
        _number(axis.get("jump_output"), f"{label} Jump Output"),
        _number(axis.get("smooth"), f"{label} Smooth", 0.0),
        bool(axis.get("gain_enabled", True)),
    )
    ranged_multiplier = 1.0 + (curve_multiplier - 1.0) * range_value
    plateau_curve = _number(axis.get("jump_output"), f"{label} Jump Output")
    plateau_after_range = 1.0 + (plateau_curve - 1.0) * range_value

    final_sensitivity = base_sensitivity * ranged_multiplier * ratio_value
    plateau_sensitivity = base_sensitivity * plateau_after_range * ratio_value
    return {
        "input_speed": float(input_speed),
        "curve_input_speed": curve_speed,
        "domain": domain_value,
        "range_weight": range_value,
        "curve_multiplier": curve_multiplier,
        "range_adjusted_multiplier": ranged_multiplier,
        "base_sensitivity": base_sensitivity,
        "output_ratio": ratio_value,
        "final_sensitivity": final_sensitivity,
        "output_velocity": float(input_speed) * final_sensitivity,
        "plateau_curve_multiplier": plateau_curve,
        "plateau_range_adjusted_multiplier": plateau_after_range,
        "plateau_sensitivity": plateau_sensitivity,
    }


def _lp_speed(x: float, y: float, domain_x: float, domain_y: float, p: float) -> float:
    weighted_x = abs(x) * domain_x
    weighted_y = abs(y) * domain_y
    if p > 64.0:
        return max(weighted_x, weighted_y)
    return (weighted_x**p + weighted_y**p) ** (1.0 / p)


def _whole_range_weight(x: float, y: float, range_x: float, range_y: float) -> float:
    """Interpolate Range X to Range Y by input-vector direction."""
    if abs(x) <= 1e-12 and abs(y) <= 1e-12:
        angle = 0.0
    else:
        angle = math.atan2(abs(y), abs(x))
    return range_x + (2.0 / math.pi) * angle * (range_y - range_x)


def _axis_output(
    axis: dict[str, Any],
    component: float,
    domain: float,
    range_weight: float,
    base_sensitivity: float,
    output_ratio: float,
    label: str,
    directional_ratio: float = 1.0,
) -> dict[str, float]:
    result = _axis_curve(
        axis, component, domain, range_weight, base_sensitivity,
        output_ratio, label
    )
    result["directional_output_ratio"] = directional_ratio
    result["final_sensitivity"] *= directional_ratio
    result["output_velocity"] = component * result["final_sensitivity"]
    result["plateau_sensitivity"] *= directional_ratio
    return result


def calculate_xy_response(
    profile: dict[str, Any],
    input_x: float,
    input_y: float,
    *,
    application_mode: str | None = None,
    x_curve_override: dict[str, Any] | None = None,
    y_curve_override: dict[str, Any] | None = None,
    domain_x: float | None = None,
    domain_y: float | None = None,
    range_x: float | None = None,
    range_y: float | None = None,
    yx_ratio: float | None = None,
    lp_norm: float | None = None,
) -> dict[str, Any]:
    """Calculate horizontal/vertical output using Raw Accel's processing order.

    Whole:
      - one shared X acceleration curve evaluates domain-weighted Lp vector speed;
      - Range X/Y is interpolated by the input-vector angle;
      - the shared scalar is applied to both components.

    By Component:
      - X and Y speeds are evaluated independently with their own curves;
      - Domain/Range X/Y scale each component's speed and acceleration delta.

    Output DPI / 1000 is the global sensitivity multiplier. Y/X Ratio is applied
    after acceleration to the complete Y output. Left/right and up/down ratios
    apply only to negative X/Y output components, matching the driver.
    """
    x = _number(input_x, "Input X")
    y = _number(input_y, "Input Y")
    horizontal = dict(profile.get("horizontal") or {})
    vertical = dict(profile.get("vertical") or {})
    if x_curve_override:
        horizontal.update(x_curve_override)
    if y_curve_override:
        vertical.update(y_curve_override)
    if not vertical.get("mode"):
        vertical = dict(horizontal)

    domain_xy = profile.get("domain_xy") or {}
    range_xy = profile.get("range_xy") or {}
    input_settings = profile.get("input_speed") or {}

    dx = _number(domain_xy.get("x"), "Domain X", 1.0) if domain_x is None else _number(domain_x, "Domain X")
    dy = _number(domain_xy.get("y"), "Domain Y", 1.0) if domain_y is None else _number(domain_y, "Domain Y")
    rx = _number(range_xy.get("x"), "Range X", 1.0) if range_x is None else _number(range_x, "Range X")
    ry = _number(range_xy.get("y"), "Range Y", 1.0) if range_y is None else _number(range_y, "Range Y")
    ratio = _number(profile.get("yx_output_dpi_ratio"), "Y/X Ratio", 1.0) if yx_ratio is None else _number(yx_ratio, "Y/X Ratio")
    p = _number(input_settings.get("lp_norm"), "Lp norm", 2.0) if lp_norm is None else _number(lp_norm, "Lp norm")
    base_sensitivity = _number(profile.get("output_dpi"), "Output DPI") / 1000.0
    lr_ratio = _number(profile.get("lr_output_dpi_ratio"), "L/R output ratio", 1.0)
    ud_ratio = _number(profile.get("ud_output_dpi_ratio"), "U/D output ratio", 1.0)

    if dx <= 0 or dy <= 0 or p <= 0:
        raise ValueError("Domain X/Y and Lp norm must be greater than zero.")
    if rx < 0 or ry < 0:
        raise ValueError("Range X/Y cannot be negative.")
    if ratio <= 0 or lr_ratio <= 0 or ud_ratio <= 0 or base_sensitivity <= 0:
        raise ValueError("Output DPI and output ratios must be greater than zero.")

    if application_mode is None or application_mode == "profile":
        whole = bool(input_settings.get("combined", True))
        mode = "whole" if whole else "by_component"
    else:
        mode = str(application_mode).lower().replace(" ", "_")
    if mode not in {"whole", "by_component"}:
        raise ValueError("Application mode must be 'whole' or 'by_component'.")

    x_direction_ratio = lr_ratio if x < 0 else 1.0
    y_direction_ratio = ud_ratio if y < 0 else 1.0

    if mode == "whole":
        shared_speed = _lp_speed(x, y, dx, dy, p)
        effective_range = _whole_range_weight(x, y, rx, ry)
        shared = _axis_curve(
            horizontal, shared_speed, 1.0, effective_range,
            base_sensitivity, 1.0, "Whole-mode shared X curve"
        )
        common_scale = shared["range_adjusted_multiplier"]
        common_plateau = shared["plateau_range_adjusted_multiplier"]
        curve_x = _axis_curve(
            horizontal, abs(x), dx, rx, base_sensitivity, 1.0, "Whole X reference"
        )
        curve_y = _axis_curve(
            horizontal, abs(y), dy, ry, base_sensitivity, 1.0, "Whole Y reference"
        )
        x_sensitivity = base_sensitivity * common_scale * x_direction_ratio
        y_sensitivity = base_sensitivity * common_scale * ratio * y_direction_ratio
        x_plateau = base_sensitivity * common_plateau * x_direction_ratio
        y_plateau = base_sensitivity * common_plateau * ratio * y_direction_ratio
        x_result = {
            **curve_x,
            "shared_curve_input_speed": shared_speed,
            "shared_curve_multiplier": shared["curve_multiplier"],
            "effective_range_weight": effective_range,
            "range_adjusted_multiplier": common_scale,
            "final_sensitivity": x_sensitivity,
            "output_velocity": x * x_sensitivity,
            "plateau_sensitivity": x_plateau,
        }
        y_result = {
            **curve_y,
            "shared_curve_input_speed": shared_speed,
            "shared_curve_multiplier": shared["curve_multiplier"],
            "effective_range_weight": effective_range,
            "range_adjusted_multiplier": common_scale,
            "final_sensitivity": y_sensitivity,
            "output_velocity": y * y_sensitivity,
            "plateau_sensitivity": y_plateau,
        }
        shared_result = {
            "curve_input_speed": shared_speed,
            "curve_multiplier": shared["curve_multiplier"],
            "effective_range_weight": effective_range,
            "range_adjusted_multiplier": common_scale,
            "plateau_sensitivity_x": x_plateau,
            "plateau_sensitivity_y": y_plateau,
        }
    else:
        x_result = _axis_output(
            horizontal, x, dx, rx, base_sensitivity, 1.0,
            "By Component X", x_direction_ratio
        )
        y_result = _axis_output(
            vertical, y, dy, ry, base_sensitivity, ratio,
            "By Component Y", y_direction_ratio
        )
        shared_result = None

    vector_output_x = x_result["output_velocity"]
    vector_output_y = y_result["output_velocity"]
    return {
        "application_mode": mode,
        "input_x": x,
        "input_y": y,
        "input_speed_l2": math.hypot(x, y),
        "output_x": vector_output_x,
        "output_y": vector_output_y,
        "output_speed_l2": math.hypot(vector_output_x, vector_output_y),
        "base_sensitivity": base_sensitivity,
        "yx_ratio": ratio,
        "domain_x": dx,
        "domain_y": dy,
        "range_x": rx,
        "range_y": ry,
        "lp_norm": p,
        "x": x_result,
        "y": y_result,
        "whole_shared_curve": shared_result,
        "notes": [
            "The X and Y input components are signed counts/ms; curve speeds use their absolute values.",
            "Whole mode uses the horizontal/X acceleration curve for the shared domain-weighted Lp speed and interpolates Range X to Range Y by direction.",
            "By Component mode evaluates the horizontal and vertical acceleration curves independently.",
            "Domain changes the speed fed into the acceleration curve; Range scales only the acceleration delta around 1.",
            "Output DPI / 1000 is applied as the global sensitivity multiplier; Y/X Ratio is then applied to the complete Y output.",
            "L/R and U/D output ratios are applied only to negative X/Y components.",
            "The calculation models the Jump curve. It does not simulate time-based EMA smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization.",
            "The settings.json profile is a file snapshot; it does not verify which profile is currently assigned to the physical mouse.",
        ],
    }


def calculate_axis_comparison(
    profile: dict[str, Any],
    input_speed: float,
    *,
    application_mode: str | None = None,
    x_curve_override: dict[str, Any] | None = None,
    y_curve_override: dict[str, Any] | None = None,
    domain_x: float | None = None,
    domain_y: float | None = None,
    range_x: float | None = None,
    range_y: float | None = None,
    yx_ratio: float | None = None,
) -> dict[str, Any]:
    """Return pure-horizontal and pure-vertical results at the same hand speed."""
    speed = abs(_number(input_speed, "Axis test speed"))
    horizontal = calculate_xy_response(
        profile, speed, 0.0, application_mode=application_mode,
        x_curve_override=x_curve_override, y_curve_override=y_curve_override,
        domain_x=domain_x, domain_y=domain_y, range_x=range_x, range_y=range_y,
        yx_ratio=yx_ratio,
    )
    vertical = calculate_xy_response(
        profile, 0.0, speed, application_mode=application_mode,
        x_curve_override=x_curve_override, y_curve_override=y_curve_override,
        domain_x=domain_x, domain_y=domain_y, range_x=range_x, range_y=range_y,
        yx_ratio=yx_ratio,
    )
    return {"horizontal": horizontal, "vertical": vertical}


def synchronous_curve_multiplier(
    input_speed: float,
    sync_speed: float,
    motivity: float,
    gamma: float,
    smooth: float,
) -> float:
    """Evaluate Raw Accel's Synchronous sensitivity curve.

    This follows common/accel-synchronous.hpp's LEGACY activation framework.
    The returned value is the curve multiplier before Output DPI, Range and
    axis output ratios are applied.
    """
    speed = _number(input_speed, "Input speed")
    midpoint = _number(sync_speed, "Sync speed")
    power = _number(motivity, "Motivity")
    growth = _number(gamma, "Gamma")
    smoothing = _number(smooth, "Smooth")

    if speed < 0:
        raise ValueError("Input speed cannot be negative.")
    if midpoint <= 0:
        raise ValueError("Sync speed must be greater than zero.")
    if power < 1:
        raise ValueError("Motivity must be at least 1.")
    if growth < 0:
        raise ValueError("Gamma cannot be negative.")
    if not 0.0 <= smoothing <= 1.0:
        raise ValueError("Smooth must be between 0 and 1.")
    if power == 1 or growth == 0:
        return 1.0

    log_motivity = math.log(power)
    minimum = 1.0 / power
    maximum = power
    if speed == 0.0:
        return minimum

    gamma_const = growth / log_motivity
    log_diff = math.log(speed) - math.log(midpoint)
    sharpness = 16.0 if smoothing == 0.0 else 0.5 / smoothing

    # Raw Accel switches to a linear clamp when sharpness >= 16.
    if sharpness >= 16.0:
        log_space = gamma_const * log_diff
        if log_space <= -1.0:
            return minimum
        if log_space >= 1.0:
            return maximum
        return math.exp(log_space * log_motivity)

    if log_diff == 0.0:
        return 1.0

    log_space = gamma_const * abs(log_diff)
    if log_space >= 20.0:
        shaped = 1.0
    else:
        powered = log_space ** sharpness
        shaped = math.tanh(powered) ** (1.0 / sharpness)

    exponent = shaped if log_diff > 0 else -shaped
    return math.exp(exponent * log_motivity)


def _adaptive_simpson(
    function,
    start: float,
    end: float,
    tolerance: float,
    max_depth: int = 18,
) -> float:
    """Numerically integrate a smooth scalar curve over a finite interval."""
    if end <= start:
        return 0.0

    middle = (start + end) / 2.0
    f_start = function(start)
    f_middle = function(middle)
    f_end = function(end)
    whole = (end - start) * (f_start + 4.0 * f_middle + f_end) / 6.0

    def refine(a, b, fa, fm, fb, estimate, epsilon, depth):
        midpoint = (a + b) / 2.0
        left_midpoint = (a + midpoint) / 2.0
        right_midpoint = (midpoint + b) / 2.0
        f_left = function(left_midpoint)
        f_right = function(right_midpoint)

        left = (midpoint - a) * (fa + 4.0 * f_left + fm) / 6.0
        right = (b - midpoint) * (fm + 4.0 * f_right + fb) / 6.0
        delta = left + right - estimate
        if depth <= 0 or abs(delta) <= 15.0 * epsilon:
            return left + right + delta / 15.0
        return (
            refine(a, midpoint, fa, f_left, fm, left, epsilon / 2.0, depth - 1)
            + refine(midpoint, b, fm, f_right, fb, right, epsilon / 2.0, depth - 1)
        )

    return refine(
        start, end, f_start, f_middle, f_end, whole,
        tolerance, max_depth
    )


def synchronous_effective_multiplier(
    input_speed: float,
    sync_speed: float,
    motivity: float,
    gamma: float,
    smooth: float,
    gain_enabled: bool = False,
) -> float:
    """Return Raw Accel's sensitivity multiplier at an input speed.

    Sensitivity mode uses the Synchronous curve directly. In Gain mode the
    gain curve is integrated to output velocity and divided by input speed,
    matching the mathematical definition used by Raw Accel's gain LUT.
    """
    speed = _number(input_speed, "Input speed")
    if speed < 0:
        raise ValueError("Input speed cannot be negative.")

    curve = lambda value: synchronous_curve_multiplier(
        value, sync_speed, motivity, gamma, smooth
    )
    if not gain_enabled or speed == 0.0:
        return curve(speed)

    area = _adaptive_simpson(
        curve, 0.0, speed, tolerance=max(1e-10, speed * 1e-9)
    )
    return area / speed


def calculate_synchronous_limits(
    base_sensitivity: float,
    motivity: float,
    range_weight: float = 1.0,
    post_multiplier: float = 1.0,
) -> dict[str, float]:
    """Calculate Synchronous low/high limits after Raw Accel scaling.

    Base sensitivity is Output DPI / 1000. Range scales the curve delta
    around 1, and post_multiplier represents a later axis multiplier such
    as Y/X Ratio.
    """
    base = _number(base_sensitivity, "Base sensitivity")
    power = _number(motivity, "Motivity")
    range_value = _number(range_weight, "Range")
    post = _number(post_multiplier, "Post multiplier")

    if base <= 0:
        raise ValueError("Base sensitivity must be greater than zero.")
    if power < 1:
        raise ValueError("Motivity must be at least 1.")
    if range_value < 0:
        raise ValueError("Range cannot be negative.")
    if post <= 0:
        raise ValueError("Post multiplier must be greater than zero.")

    curve_min = 1.0 / power
    curve_max = power
    ranged_min = 1.0 + (curve_min - 1.0) * range_value
    ranged_max = 1.0 + (curve_max - 1.0) * range_value
    effective_base = base * post
    return {
        "base_sensitivity": base,
        "post_multiplier": post,
        "effective_base_sensitivity": effective_base,
        "motivity": power,
        "range_weight": range_value,
        "curve_minimum_multiplier": curve_min,
        "curve_maximum_multiplier": curve_max,
        "range_adjusted_minimum_multiplier": ranged_min,
        "range_adjusted_maximum_multiplier": ranged_max,
        "minimum_sensitivity": effective_base * ranged_min,
        "maximum_sensitivity": effective_base * ranged_max,
    }


def solve_synchronous_motivity_for_minimum(
    base_sensitivity: float,
    target_minimum_sensitivity: float,
    range_weight: float = 1.0,
    post_multiplier: float = 1.0,
) -> float:
    """Solve Motivity required to reach a requested final minimum sensitivity."""
    base = _number(base_sensitivity, "Base sensitivity")
    target = _number(target_minimum_sensitivity, "Target minimum sensitivity")
    range_value = _number(range_weight, "Range")
    post = _number(post_multiplier, "Post multiplier")

    if base <= 0:
        raise ValueError("Base sensitivity must be greater than zero.")
    if target <= 0:
        raise ValueError("Target minimum sensitivity must be greater than zero.")
    if range_value < 0:
        raise ValueError("Range cannot be negative.")
    if post <= 0:
        raise ValueError("Post multiplier must be greater than zero.")

    effective_base = base * post
    if range_value == 0.0:
        if math.isclose(target, effective_base, rel_tol=1e-9, abs_tol=1e-12):
            return 1.0
        raise ValueError(
            "Range is 0, so acceleration cannot change the base sensitivity."
        )

    normalized_target = target / effective_base
    denominator = normalized_target - 1.0 + range_value
    if denominator <= 0.0:
        raise ValueError(
            "The requested minimum is below the lowest value this Range can produce."
        )

    required = range_value / denominator
    if required < 1.0 - 1e-9:
        raise ValueError(
            "The requested minimum is at or above the base sensitivity; "
            "Synchronous Motivity >= 1 cannot produce that target."
        )
    return max(1.0, required)



def solve_synchronous_parameters_for_limits(
    target_minimum_sensitivity: float,
    target_maximum_sensitivity: float,
    range_weight: float = 1.0,
    post_multiplier: float = 1.0,
) -> dict[str, float]:
    """Solve Motivity and Base/Output-DPI for a requested final sensitivity band.

    Raw Accel's Synchronous curve has reciprocal limits 1/M and M.
    Range scales the curve delta around 1, while a post multiplier (such as
    Y/X Ratio) is applied after the base sensitivity. Both requested endpoints
    are matched simultaneously; Sync Speed, Gamma and Smooth do not change
    these theoretical limits.
    """
    target_min = _number(
        target_minimum_sensitivity, "Target minimum sensitivity"
    )
    target_max = _number(
        target_maximum_sensitivity, "Target maximum sensitivity"
    )
    range_value = _number(range_weight, "Range")
    post = _number(post_multiplier, "Post multiplier")

    if target_min <= 0 or target_max <= 0:
        raise ValueError("Target minimum and maximum must be greater than zero.")
    if target_max < target_min:
        raise ValueError("Target maximum must be greater than or equal to minimum.")
    if range_value < 0:
        raise ValueError("Range cannot be negative.")
    if post <= 0:
        raise ValueError("Post multiplier must be greater than zero.")

    if math.isclose(target_min, target_max, rel_tol=1e-10, abs_tol=1e-12):
        motivity = 1.0
        effective_base = target_min
        minimum_factor = maximum_factor = 1.0
    elif range_value == 0.0:
        raise ValueError(
            "Range is 0, so acceleration cannot create two different sensitivity limits."
        )
    else:
        ratio = target_min / target_max
        # Solve ratio = (1 - R + R/M) / (1 - R + R*M)
        # => ratio*R*M^2 + (ratio - 1)*(1 - R)*M - R = 0.
        quadratic_a = ratio * range_value
        quadratic_b = (ratio - 1.0) * (1.0 - range_value)
        discriminant = (
            quadratic_b * quadratic_b
            + 4.0 * quadratic_a * range_value
        )
        motivity = (
            -quadratic_b + math.sqrt(discriminant)
        ) / (2.0 * quadratic_a)

        if not math.isfinite(motivity) or motivity < 1.0:
            raise ValueError("The requested sensitivity band has no valid Motivity solution.")

        minimum_factor = 1.0 - range_value + range_value / motivity
        maximum_factor = 1.0 - range_value + range_value * motivity
        if minimum_factor <= 0.0 or maximum_factor <= 0.0:
            raise ValueError(
                "The requested sensitivity band would require a non-positive sensitivity factor."
            )
        effective_base = target_min / minimum_factor

    base_sensitivity = effective_base / post
    output_dpi = base_sensitivity * 1000.0
    nearest_integer_output_dpi = int(round(output_dpi))
    integer_base_sensitivity = nearest_integer_output_dpi / 1000.0
    calculated_minimum = effective_base * minimum_factor
    calculated_maximum = effective_base * maximum_factor
    integer_dpi_minimum = integer_base_sensitivity * post * minimum_factor
    integer_dpi_maximum = integer_base_sensitivity * post * maximum_factor

    if not (
        math.isclose(calculated_minimum, target_min, rel_tol=1e-8, abs_tol=1e-10)
        and math.isclose(calculated_maximum, target_max, rel_tol=1e-8, abs_tol=1e-10)
    ):
        raise ValueError("Could not numerically verify the requested sensitivity band.")

    return {
        "target_minimum_sensitivity": target_min,
        "target_maximum_sensitivity": target_max,
        "motivity": motivity,
        "range_weight": range_value,
        "post_multiplier": post,
        "base_sensitivity": base_sensitivity,
        "effective_base_sensitivity": effective_base,
        "output_dpi": output_dpi,
        "nearest_integer_output_dpi": float(nearest_integer_output_dpi),
        "nearest_integer_minimum_sensitivity": integer_dpi_minimum,
        "nearest_integer_maximum_sensitivity": integer_dpi_maximum,
        "curve_minimum_multiplier": 1.0 / motivity,
        "curve_maximum_multiplier": motivity,
        "range_adjusted_minimum_multiplier": minimum_factor,
        "range_adjusted_maximum_multiplier": maximum_factor,
        "calculated_minimum_sensitivity": calculated_minimum,
        "calculated_maximum_sensitivity": calculated_maximum,
    }
