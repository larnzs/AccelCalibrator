from __future__ import annotations

import ctypes
import gzip
import json
import math
from collections import defaultdict
from pathlib import Path
from typing import Any, Callable

from .rawaccel_calculator import jump_acceleration_multiplier, synchronous_curve_multiplier


DEFAULT_TIME_MIN_MS = 0.0625
DEFAULT_TIME_MAX_MS = 100.0
NORMALIZED_DPI = 1000.0
MAX_NORM = 16.0
_SYNC_RANGE_START = -3
_SYNC_RANGE_STOP = 9
_SYNC_RANGE_POINTS_PER_OCTAVE = 8


class ReplayError(ValueError):
    """The supplied Raw Accel 1.7.0 profile cannot be replayed safely."""


def _number(value: Any, name: str, default: float | None = None) -> float:
    if value is None:
        if default is None:
            raise ReplayError(f"{name} is missing from the profile.")
        value = default
    try:
        result = float(value)
    except (TypeError, ValueError) as exc:
        raise ReplayError(f"{name} must be numeric.") from exc
    if not math.isfinite(result):
        raise ReplayError(f"{name} must be finite.")
    return result


def _pow(base: float, exponent: float, name: str) -> float:
    try:
        value = math.pow(base, exponent)
    except (ValueError, OverflowError, ZeroDivisionError) as exc:
        raise ReplayError(f"{name} is outside the supported numeric range.") from exc
    if not math.isfinite(value):
        raise ReplayError(f"{name} produced a non-finite value.")
    return value


def _exp(value: float) -> float:
    # Preserve the practical finite range while avoiding a replay crash on a corrupt profile.
    return math.exp(min(700.0, max(-745.0, value)))


def _lerp_clamped(a: float, b: float, t: float) -> float:
    value = a + t * (b - a)
    if (t > 1.0) == (a < b):
        return max(value, b)
    return min(value, b)


def _cap_mode(axis: dict[str, Any]) -> str:
    value = str(axis.get("cap_mode") or "output").strip().casefold().replace("-", "_")
    if value in {"in_out", "io", "input_output"}:
        return "io"
    if value in {"input", "in"}:
        return "input"
    if value in {"output", "out"}:
        return "output"
    raise ReplayError(f"Unknown cap mode: {value!r}.")


def _cap(axis: dict[str, Any]) -> tuple[float, float]:
    return (
        _number(axis.get("jump_input"), "Cap / Jump X", 15.0),
        _number(axis.get("jump_output"), "Cap / Jump Y", 1.5),
    )


def _lut_points(axis: dict[str, Any]) -> list[tuple[float, float]]:
    raw = axis.get("lut_data")
    if raw is None:
        raw = axis.get("data")
    if not isinstance(raw, list):
        raise ReplayError("Lookup mode has no saved data points.")
    raw = list(raw)
    while len(raw) >= 2 and raw[-2] == 0 and raw[-1] == 0:
        raw = raw[:-2]

    points: list[tuple[float, float]] = []
    if raw and isinstance(raw[0], dict):
        for entry in raw:
            if not isinstance(entry, dict):
                raise ReplayError("Lookup points must all be objects.")
            points.append((_number(entry.get("x"), "Lookup X"), _number(entry.get("y"), "Lookup Y")))
    elif raw and isinstance(raw[0], (list, tuple)):
        for entry in raw:
            if len(entry) < 2:
                raise ReplayError("Lookup point must contain X and Y.")
            points.append((_number(entry[0], "Lookup X"), _number(entry[1], "Lookup Y")))
    else:
        if len(raw) % 2:
            raise ReplayError("Lookup data must contain X/Y pairs.")
        for index in range(0, len(raw), 2):
            points.append((_number(raw[index], "Lookup X"), _number(raw[index + 1], "Lookup Y")))

    if len(points) < 2:
        raise ReplayError("Lookup mode requires at least two points.")
    if any(b[0] <= a[0] for a, b in zip(points, points[1:])):
        raise ReplayError("Lookup X coordinates must be strictly increasing.")
    return points


def _sync_gain_table(axis: dict[str, Any]) -> tuple[list[float], list[float]]:
    sync_speed = _number(axis.get("sync_speed"), "Synchronous speed", 5.0)
    motivity = _number(axis.get("motivity"), "Motivity", 1.5)
    gamma = _number(axis.get("gamma"), "Gamma", 1.0)
    smooth = _number(axis.get("smooth"), "Smooth", 0.5)
    if motivity <= 1.0 or gamma <= 0.0 or sync_speed <= 0.0:
        raise ReplayError("Synchronous requires Motivity > 1, Gamma > 0 and Sync Speed > 0.")

    xs: list[float] = []
    for exponent in range(_SYNC_RANGE_START, _SYNC_RANGE_STOP):
        scale = math.ldexp(1.0, exponent) / _SYNC_RANGE_POINTS_PER_OCTAVE
        for index in range(_SYNC_RANGE_POINTS_PER_OCTAVE):
            xs.append((index + _SYNC_RANGE_POINTS_PER_OCTAVE) * scale)
    xs.append(math.ldexp(1.0, _SYNC_RANGE_STOP))

    cumulative = 0.0
    previous_x = 0.0
    values: list[float] = []
    for x in xs:
        interval = (x - previous_x) / 2.0
        # The driver builds its gain lookup with a two-partition right Riemann sum.
        cumulative += synchronous_curve_multiplier(
            previous_x + interval, sync_speed, motivity, gamma, smooth
        ) * interval
        cumulative += synchronous_curve_multiplier(
            previous_x + 2.0 * interval, sync_speed, motivity, gamma, smooth
        ) * interval
        previous_x = x
        values.append(ctypes.c_float(cumulative).value)
    return xs, values


class _Curve:
    def __init__(self, axis: dict[str, Any], label: str) -> None:
        self.axis = axis
        self.label = label
        self.mode = str(axis.get("mode") or "noaccel").strip().casefold()
        if self.mode == "lookup":
            self.mode = "lut"
        self.gain = bool(axis.get("gain_enabled", True))
        self._lut = _lut_points(axis) if self.mode == "lut" else None
        self._sync_table = _sync_gain_table(axis) if self.mode == "synchronous" and self.gain else None

    def __call__(self, speed: float) -> float:
        x = max(0.0, float(speed))
        axis = self.axis
        mode = self.mode
        if mode == "noaccel":
            return 1.0
        if mode == "jump":
            return jump_acceleration_multiplier(
                x,
                _number(axis.get("jump_input"), f"{self.label} Jump Input", 15.0),
                _number(axis.get("jump_output"), f"{self.label} Jump Output", 1.5),
                _number(axis.get("smooth"), f"{self.label} Smooth", 0.5),
                self.gain,
            )
        if mode == "synchronous":
            sync_speed = _number(axis.get("sync_speed"), f"{self.label} Sync Speed", 5.0)
            motivity = _number(axis.get("motivity"), f"{self.label} Motivity", 1.5)
            gamma = _number(axis.get("gamma"), f"{self.label} Gamma", 1.0)
            smooth = _number(axis.get("smooth"), f"{self.label} Smooth", 0.5)
            if not self.gain:
                return synchronous_curve_multiplier(x, sync_speed, motivity, gamma, smooth)
            return self._sync_gain_value(x)
        if mode == "classic":
            return self._classic(x)
        if mode == "natural":
            return self._natural(x)
        if mode == "power":
            return self._power(x)
        if mode == "lut":
            return self._lookup(x)
        raise ReplayError(f"{self.label} uses unsupported Raw Accel mode {mode!r}.")

    def _classic(self, x: float) -> float:
        axis = self.axis
        cap_x, cap_y = _cap(axis)
        cap_mode = _cap_mode(axis)
        offset = _number(axis.get("input_offset"), f"{self.label} input offset", 0.0)
        power = _number(axis.get("exponent_classic"), f"{self.label} classic exponent", 2.0)
        acceleration = _number(axis.get("acceleration"), f"{self.label} acceleration", 0.005)
        if power <= 1.0 or acceleration <= 0.0:
            raise ReplayError(f"{self.label} Classic needs exponent > 1 and acceleration > 0.")

        def base_fn(value: float, accel_raised: float) -> float:
            return accel_raised * _pow(value - offset, power, f"{self.label} Classic curve") / value

        sign = 1.0
        if not self.gain:
            cap = math.inf
            if cap_mode == "io":
                cap = cap_y - 1.0
                if cap < 0:
                    cap = -cap
                    sign = -sign
                accel = math.pow(
                    cap_x * cap * _pow(cap_x - offset, -power, f"{self.label} Classic cap"),
                    1.0 / (power - 1.0),
                )
                accel_raised = _pow(accel, power - 1.0, f"{self.label} Classic acceleration")
            else:
                accel_raised = _pow(acceleration, power - 1.0, f"{self.label} Classic acceleration")
                if cap_mode == "input":
                    if cap_x > 0.0:
                        cap = base_fn(cap_x, accel_raised)
                elif cap_y > 0.0:
                    cap = cap_y - 1.0
                    if cap < 0.0:
                        cap = -cap
                        sign = -sign
            if x <= offset:
                return 1.0
            return sign * min(base_fn(x, accel_raised), cap) + 1.0

        cap_limit_x = math.inf
        cap_limit_y = math.inf
        constant = 0.0
        if cap_mode == "io":
            cap_limit_x = cap_x
            cap_limit_y = cap_y - 1.0
            if cap_limit_y < 0.0:
                cap_limit_y = -cap_limit_y
                sign = -sign
            accel = -_pow(cap_limit_y / power, 1.0 / (power - 1.0), f"{self.label} Classic gain cap") / (offset - cap_limit_x)
            accel_raised = _pow(accel, power - 1.0, f"{self.label} Classic acceleration")
            constant = (base_fn(cap_limit_x, accel_raised) - cap_limit_y) * cap_limit_x
        elif cap_mode == "input":
            accel_raised = _pow(acceleration, power - 1.0, f"{self.label} Classic acceleration")
            if cap_x > 0.0:
                cap_limit_x = cap_x
                cap_limit_y = power * _pow(acceleration * (cap_limit_x - offset), power - 1.0, f"{self.label} Classic gain")
                constant = (base_fn(cap_limit_x, accel_raised) - cap_limit_y) * cap_limit_x
        else:
            accel_raised = _pow(acceleration, power - 1.0, f"{self.label} Classic acceleration")
            if cap_y > 0.0:
                cap_limit_y = cap_y - 1.0
                if cap_limit_y == 0.0:
                    cap_limit_x = 0.0
                else:
                    if cap_limit_y < 0.0:
                        cap_limit_y = -cap_limit_y
                        sign = -sign
                    cap_limit_x = (
                        acceleration * offset
                        + _pow(cap_limit_y / power, 1.0 / (power - 1.0), f"{self.label} Classic inverse")
                    ) / acceleration
                    constant = (base_fn(cap_limit_x, accel_raised) - cap_limit_y) * cap_limit_x
        if x <= offset:
            return 1.0
        output = base_fn(x, accel_raised) if x < cap_limit_x else constant / x + cap_limit_y
        return sign * output + 1.0

    def _natural(self, x: float) -> float:
        axis = self.axis
        offset = _number(axis.get("input_offset"), f"{self.label} input offset", 0.0)
        limit = _number(axis.get("limit"), f"{self.label} limit", 1.5) - 1.0
        decay_rate = _number(axis.get("decay_rate"), f"{self.label} decay rate", 0.1)
        if decay_rate <= 0.0:
            raise ReplayError(f"{self.label} Natural decay rate must be positive.")
        if abs(limit) < 1e-12:
            return 1.0
        accel = decay_rate / abs(limit)
        if x <= offset:
            return 1.0
        offset_x = offset - x
        decay = _exp(accel * offset_x)
        if self.gain:
            constant = -limit / accel
            output = limit * (decay / accel - offset_x) + constant
            return output / x + 1.0
        return limit * (1.0 - (offset - decay * offset_x) / x) + 1.0

    def _power(self, x: float) -> float:
        axis = self.axis
        cap_x, cap_y = _cap(axis)
        cap_mode = _cap_mode(axis)
        exponent = _number(axis.get("exponent_power"), f"{self.label} Power exponent", 0.05)
        if exponent <= 0.0:
            raise ReplayError(f"{self.label} Power exponent must be positive.")
        output_offset = _number(axis.get("output_offset"), f"{self.label} output offset", 0.0)
        if cap_mode != "io":
            scale = _number(axis.get("scale"), f"{self.label} scale", 1.0)
            constant = 0.0
            offset_x = _pow(output_offset / (exponent + 1.0), 1.0 / exponent, f"{self.label} Power offset") / scale
            offset_y = output_offset
            constant = offset_x * offset_y * exponent / (exponent + 1.0)
        elif self.gain:
            if cap_x <= 0.0:
                raise ReplayError(f"{self.label} Power I/O cap input must be positive.")
            scale = _pow(cap_y / (exponent + 1.0), 1.0 / exponent, f"{self.label} Power scale") / cap_x
            offset_x = _pow(output_offset / (exponent + 1.0), 1.0 / exponent, f"{self.label} Power offset") / scale
            offset_y = output_offset
            constant = offset_x * offset_y * exponent / (exponent + 1.0)
        else:
            # Raw Accel's legacy I/O-cap path intentionally ignores Output Offset.
            offset_x = 0.0
            offset_y = 0.0
            constant = 0.0
            scale = _pow(cap_y - constant / cap_x, 1.0 / exponent, f"{self.label} Power scale") / cap_x

        def base_fn(value: float) -> float:
            if value <= offset_x:
                return offset_y
            return _pow(scale * value, exponent, f"{self.label} Power curve") + constant / value

        if not self.gain:
            if cap_mode == "io":
                cap = cap_y
            elif cap_mode == "input":
                cap = base_fn(cap_x) if cap_x > 0.0 else math.inf
            else:
                cap = cap_y if cap_y > 0.0 else math.inf
            return min(base_fn(x), cap)

        cap_limit_x = math.inf
        cap_limit_y = math.inf
        constant_b = 0.0
        if cap_mode == "io":
            cap_limit_x, cap_limit_y = cap_x, cap_y
        elif cap_mode == "input":
            if cap_x > 0.0:
                if cap_x <= offset_x:
                    cap_limit_x, cap_limit_y, constant_b = 0.0, offset_y, 0.0
                    if x < cap_limit_x:
                        return base_fn(x)
                    return cap_limit_y + (constant_b / x if x > 0.0 else 0.0)
                cap_limit_x = cap_x
                cap_limit_y = (exponent + 1.0) * _pow(cap_limit_x * scale, exponent, f"{self.label} Power gain cap")
        elif cap_y > 0.0:
            cap_limit_x = _pow(cap_y / (exponent + 1.0), 1.0 / exponent, f"{self.label} Power inverse") / scale
            cap_limit_y = cap_y
        constant_b = (base_fn(cap_limit_x) - cap_limit_y) * cap_limit_x
        if x < cap_limit_x:
            return base_fn(x)
        return cap_limit_y + constant_b / x if x > 0.0 else cap_limit_y

    def _lookup(self, x: float) -> float:
        assert self._lut is not None
        points = self._lut
        if x <= 0.0:
            return 0.0
        lo = 0
        hi = len(points) - 2
        while lo <= hi:
            mid = (lo + hi) // 2
            point_x, point_y = points[mid]
            if x < point_x:
                hi = mid - 1
            elif x > point_x:
                lo = mid + 1
            else:
                value = point_y / x if self.gain else point_y
                return value
        if lo > 0:
            a = points[lo - 1]
            b = points[lo]
            t = (x - a[0]) / (b[0] - a[0])
            value = _lerp_clamped(a[1], b[1], t)
            return value / x if self.gain else value
        value = points[0][1]
        return value / points[0][0] if self.gain else value

    def _sync_gain_value(self, x: float) -> float:
        assert self._sync_table is not None
        xs, values = self._sync_table
        x_start = xs[0]
        if x <= 0.0:
            return 0.0
        exponent = math.frexp(x)[1] - 1
        e = min(exponent, _SYNC_RANGE_STOP - 1)
        if e >= _SYNC_RANGE_START:
            index_log = e - _SYNC_RANGE_START
            fraction_linear = math.ldexp(x, -e) - 1.0
            index_f = _SYNC_RANGE_POINTS_PER_OCTAVE * (index_log + fraction_linear)
            index = min(int(index_f), len(values) - 2)
            result = _lerp_clamped(values[index], values[index + 1], index_f - index)
            return result / x
        return values[0] / x_start


class _LinearEma:
    def __init__(self, half_life_ms: float, trend_half_life_ms: float) -> None:
        self.window_total = 0.0
        self.cutoff_total = 0.0
        self.window_trend = 0.0
        self.cutoff_trend = 0.0
        self.window_coefficient = 0.5 ** (1.0 / half_life_ms) if half_life_ms > 0 else 0.0
        self.window_trend_coefficient = 0.5 ** (1.0 / trend_half_life_ms) if trend_half_life_ms > 0 else 0.0
        self.cutoff_coefficient = 1.0 - math.sqrt(max(0.0, 1.0 - self.window_coefficient))
        self.cutoff_trend_coefficient = 1.0 - math.sqrt(max(0.0, 1.0 - self.window_trend_coefficient))

    def smooth(self, value: float, dt_ms: float) -> float:
        dt = max(1e-9, dt_ms)
        aw = 1.0 - self.window_coefficient ** dt
        ac = 1.0 - self.cutoff_coefficient ** dt
        atw = 1.0 - self.window_trend_coefficient ** dt
        atc = 1.0 - self.cutoff_trend_coefficient ** dt
        old_window = self.window_total
        old_cutoff = self.cutoff_total
        self.window_trend *= 0.75
        self.cutoff_trend *= 0.75
        self.window_total += self.window_trend * dt
        self.cutoff_total += self.cutoff_trend * dt
        self.window_total += aw * (value - self.window_total)
        self.cutoff_total += ac * (value - self.cutoff_total)
        self.window_total = max(self.window_total, 0.0)
        self.cutoff_total = max(self.cutoff_total, 0.0)
        new_window_trend = (self.window_total - old_window) / dt
        new_cutoff_trend = (self.cutoff_total - old_cutoff) / dt
        self.window_trend += atw * (new_window_trend - self.window_trend)
        self.cutoff_trend += atc * (new_cutoff_trend - self.cutoff_trend)
        return min(self.window_total, self.cutoff_total)


class _SimpleEma:
    def __init__(self, half_life_ms: float) -> None:
        self.window_total = 0.0
        self.cutoff_total = 0.0
        self.window_coefficient = 0.5 ** (1.0 / half_life_ms) if half_life_ms > 0 else 0.0
        self.cutoff_coefficient = 1.0 - math.sqrt(max(0.0, 1.0 - self.window_coefficient))

    def smooth(self, value: float, dt_ms: float) -> float:
        dt = max(1e-9, dt_ms)
        aw = 1.0 - self.window_coefficient ** dt
        ac = 1.0 - self.cutoff_coefficient ** dt
        self.window_total += aw * (value - self.window_total)
        self.cutoff_total += ac * (value - self.cutoff_total)
        return min(self.window_total, self.cutoff_total)


class _DeviceReplayState:
    def __init__(self, profile: dict[str, Any], config: dict[str, Any]) -> None:
        speed = profile.get("input_speed") or {}
        input_hl = _number(speed.get("input_half_life_ms"), "Input speed half-life", 0.0)
        scale_hl = _number(speed.get("scale_half_life_ms"), "Scale half-life", 0.0)
        output_hl = _number(speed.get("output_half_life_ms"), "Output speed half-life", 0.0)
        self.input_x = _LinearEma(input_hl, 1.25) if input_hl > 0 else None
        self.input_y = _LinearEma(input_hl, 1.25) if input_hl > 0 else None
        self.scale_x = _SimpleEma(scale_hl) if scale_hl > 0 else None
        self.scale_y = _SimpleEma(scale_hl) if scale_hl > 0 else None
        self.output_x = _LinearEma(output_hl, 0.7) if output_hl > 0 else None
        self.output_y = _LinearEma(output_hl, 0.7) if output_hl > 0 else None
        self.carry_x = 0.0
        self.carry_y = 0.0
        self.previous_timestamp_ns: int | None = None
        self.fixed_time_ms = self._fixed_time(config)

    @staticmethod
    def _fixed_time(config: dict[str, Any]) -> float | None:
        rate = _number(config.get("polling_rate_hz"), "Device polling rate", 0.0)
        poll_lock = bool(config.get("poll_time_lock", False))
        if poll_lock and rate > 0.0:
            return 1000.0 / rate
        return None

    def time_for_sample(self, timestamp_ns: int, config: dict[str, Any]) -> tuple[float | None, str]:
        rate = _number(config.get("polling_rate_hz"), "Device polling rate", 0.0)
        minimum = _number(config.get("minimum_time_ms"), "Minimum device time", DEFAULT_TIME_MIN_MS)
        maximum = _number(config.get("maximum_time_ms"), "Maximum device time", DEFAULT_TIME_MAX_MS)
        if rate > 0.0 and self.fixed_time_ms is None:
            minimum = 1000.0 / rate
        if self.fixed_time_ms is not None:
            dt = self.fixed_time_ms
            source = "poll_time_lock_fixed_interval"
        elif self.previous_timestamp_ns is None:
            self.previous_timestamp_ns = timestamp_ns
            return None, "first_sample_interval_unavailable"
        else:
            dt = (timestamp_ns - self.previous_timestamp_ns) / 1_000_000.0
            source = "raw_input_interarrival_estimate"
        self.previous_timestamp_ns = timestamp_ns
        if not math.isfinite(dt) or dt <= 0.0:
            return None, "invalid_sample_interval"
        # The kernel uses clampsd(value, minimum, maximum), whose ordering is
        # min(max(value, minimum), maximum). Keep that exact behavior even for
        # a malformed interval where minimum exceeds maximum.
        return min(max(dt, minimum), maximum), source


def _profile_catalog(snapshot: dict[str, Any]) -> list[dict[str, Any]]:
    catalog = snapshot.get("profile_catalog")
    if isinstance(catalog, list) and catalog:
        return [p for p in catalog if isinstance(p, dict)]
    if isinstance(snapshot.get("horizontal"), dict):
        return [snapshot]
    return []


def _profile_for_device(snapshot: dict[str, Any], device_config: dict[str, Any]) -> tuple[dict[str, Any], str]:
    catalog = _profile_catalog(snapshot)
    if not catalog:
        raise ReplayError("No normalized Raw Accel profiles are available.")
    configured_name = str(device_config.get("profile") or "").strip()
    if configured_name:
        for profile in catalog:
            if str(profile.get("profile_name") or "").casefold() == configured_name.casefold():
                return profile, "per_device_profile_from_settings_snapshot"
        raise ReplayError(f"Device-assigned profile {configured_name!r} is not in the settings snapshot.")
    # Raw Accel starts with the first saved profile unless a device override selects another.
    return catalog[0], "default_first_profile_from_settings_snapshot"


def _profile_curve_pair(profile: dict[str, Any]) -> tuple[_Curve, _Curve]:
    horizontal = profile.get("horizontal") or {}
    vertical = profile.get("vertical") or horizontal
    if not isinstance(horizontal, dict) or not isinstance(vertical, dict):
        raise ReplayError("Raw Accel X/Y curve configuration is invalid.")
    return _Curve(horizontal, "X"), _Curve(vertical, "Y")


def _apply_profile(
    profile: dict[str, Any],
    state: _DeviceReplayState,
    config: dict[str, Any],
    dx: int,
    dy: int,
    dt_ms: float,
    curves: tuple[_Curve, _Curve],
) -> tuple[float, float, int, int]:
    if dx == 0 and dy == 0:
        return 0.0, 0.0, 0, 0

    x = float(dx)
    y = float(dy)
    rotation = _number(profile.get("rotation_degrees"), "Degrees of rotation", 0.0)
    if rotation != 0.0:
        radians = math.radians(rotation)
        cosine, sine = math.cos(radians), math.sin(radians)
        x, y = x * cosine - y * sine, x * sine + y * cosine

    snap_degrees = _number(profile.get("angle_snapping_degrees"), "Degrees of angle snapping", 0.0)
    reference_angle = 0.0
    if snap_degrees != 0.0 and y != 0.0:
        if x == 0.0:
            reference_angle = math.pi / 2.0
        else:
            reference_angle = math.atan(abs(y / x))
        snap = math.radians(snap_degrees)
        if reference_angle > math.pi / 2.0 - snap:
            reference_angle = math.pi / 2.0
            magnitude = math.hypot(x, y)
            x, y = 0.0, math.copysign(magnitude, y)
        elif reference_angle < snap:
            reference_angle = 0.0
            magnitude = math.hypot(x, y)
            x, y = math.copysign(magnitude, x), 0.0
    else:
        if y != 0.0:
            reference_angle = math.pi / 2.0 if x == 0.0 else math.atan(abs(y / x))

    device_dpi = _number(config.get("dpi"), "Device DPI", 0.0)
    dpi_factor = NORMALIZED_DPI / device_dpi if device_dpi > 0.0 else 1.0
    ips_factor = dpi_factor / dt_ms

    speed_min = 0.0  # Raw Accel 1.7 serializes minimumSpeed as JsonIgnore; the driver default is zero.
    speed_max = _number(profile.get("input_speed_cap"), "Input Speed Cap", 0.0)
    if speed_max > 0.0 and speed_min <= speed_max:
        speed = math.hypot(x, y) * ips_factor
        if speed > 0.0:
            ratio = min(max(speed, speed_min), speed_max) / speed
            x *= ratio
            y *= ratio

    domain = profile.get("domain_xy") or {}
    ranges = profile.get("range_xy") or {}
    domain_x = _number(domain.get("x"), "Domain X", 1.0)
    domain_y = _number(domain.get("y"), "Domain Y", 1.0)
    range_x = _number(ranges.get("x"), "Range X", 1.0)
    range_y = _number(ranges.get("y"), "Range Y", 1.0)
    if domain_x <= 0.0 or domain_y <= 0.0 or range_x < 0.0 or range_y < 0.0:
        raise ReplayError("Domain must be positive and Range cannot be negative.")

    weighted_x = abs(x * ips_factor * domain_x)
    weighted_y = abs(y * ips_factor * domain_y)
    speed_settings = profile.get("input_speed") or {}
    whole = bool(speed_settings.get("combined", True))
    lp_norm = _number(speed_settings.get("lp_norm"), "Lp norm", 2.0)
    if lp_norm <= 0.0:
        raise ReplayError("Lp norm must be positive.")

    x_curve, y_curve = curves
    if whole:
        if lp_norm >= MAX_NORM:
            input_speed = max(weighted_x, weighted_y)
        elif lp_norm == 2.0:
            input_speed = math.hypot(weighted_x, weighted_y)
        else:
            input_speed = _pow(
                _pow(weighted_x, lp_norm, "Whole Lp X") + _pow(weighted_y, lp_norm, "Whole Lp Y"),
                1.0 / lp_norm,
                "Whole Lp speed",
            )
        if state.input_x is not None:
            input_speed = state.input_x.smooth(input_speed, dt_ms)
        weight = range_x + (2.0 / math.pi) * reference_angle * (range_y - range_x)
        scale = 1.0 + (x_curve(input_speed) - 1.0) * weight
        if state.scale_x is not None:
            scale = state.scale_x.smooth(scale, dt_ms)
        x *= scale
        y *= scale
        if state.output_x is not None:
            magnitude = math.hypot(x, y)
            if magnitude > 0.0:
                smoothed = state.output_x.smooth(magnitude, dt_ms)
                x *= smoothed / magnitude
                y *= smoothed / magnitude
    else:
        speed_x = weighted_x
        speed_y = weighted_y
        if state.input_x is not None:
            speed_x = state.input_x.smooth(speed_x, dt_ms)
            speed_y = state.input_y.smooth(speed_y, dt_ms)
        scale_x = 1.0 + (x_curve(speed_x) - 1.0) * range_x
        scale_y = 1.0 + (y_curve(speed_y) - 1.0) * range_y
        if state.scale_x is not None:
            scale_x = state.scale_x.smooth(scale_x, dt_ms)
            scale_y = state.scale_y.smooth(scale_y, dt_ms)
        x *= scale_x
        y *= scale_y
        if state.output_x is not None:
            x = math.copysign(state.output_x.smooth(abs(x), dt_ms), x)
            y = math.copysign(state.output_y.smooth(abs(y), dt_ms), y)

    output_dpi = _number(profile.get("output_dpi"), "Output DPI", NORMALIZED_DPI)
    yx_ratio = _number(profile.get("yx_output_dpi_ratio"), "Y/X output ratio", 1.0)
    lr_ratio = _number(profile.get("lr_output_dpi_ratio"), "L/R output ratio", 1.0)
    ud_ratio = _number(profile.get("ud_output_dpi_ratio"), "U/D output ratio", 1.0)
    if output_dpi <= 0.0 or yx_ratio <= 0.0 or lr_ratio <= 0.0 or ud_ratio <= 0.0:
        raise ReplayError("Output DPI and directional ratios must be positive.")
    adjustment = output_dpi / NORMALIZED_DPI * dpi_factor
    x *= adjustment
    y *= adjustment * yx_ratio
    if x < 0.0:
        x *= lr_ratio
    if y < 0.0:
        y *= ud_ratio

    carried_x = x + state.carry_x
    carried_y = y + state.carry_y
    out_x = math.trunc(carried_x)
    out_y = math.trunc(carried_y)
    carry_x = carried_x - out_x
    carry_y = carried_y - out_y
    if abs(carry_x) < 1.0 and abs(carry_y) < 1.0:
        state.carry_x = carry_x
        state.carry_y = carry_y
    else:
        # The kernel driver leaves LastX/LastY untouched if a non-finite carry is produced.
        raise ReplayError("Output carry exceeded the driver's valid fractional range.")
    return x, y, out_x, out_y


def _empty_result(status: str, message: str) -> dict[str, Any]:
    return {
        "schema_version": 1,
        "status": status,
        "message": message,
        "source_channel": "Raw Accel setExtraInfo original counts (user-confirmed)",
        "observed_channel": "Windows Raw Input post-driver deltas",
        "active_driver_profile_verified": False,
        "timing_model": "not_available",
        "samples_compared": 0,
        "samples_skipped": 0,
        "exact_pair_match_rate": None,
        "mean_absolute_error_counts": None,
        "rmse_counts": None,
        "max_absolute_error_counts": None,
        "devices": [],
        "limitations": [
            "The settings.json file is a configuration snapshot, not proof of the profile currently loaded by the kernel driver.",
            "Raw Input timestamps are captured after the filter stack; auto-time replay estimates the driver's per-callback interval from inter-arrival time and cannot recover callback packet batching.",
            "A close model/output match is consistency evidence, not proof that the selected profile was active on the physical mouse.",
        ],
    }


def analyze_rawaccel_replay_file(
    telemetry_path: str | Path,
    rawaccel_snapshot: dict[str, Any] | None,
    device_configs_by_path: dict[str, dict[str, Any]] | None,
    *,
    physical_input_user_confirmed: bool,
    max_samples: int = 1_000_000,
) -> dict[str, Any]:
    """Compare Raw Accel 1.7.0's predicted post-driver output with captured Raw Input output.

    Only rows containing the separately verified setExtraInfo original X/Y pair are replayed.
    The model follows the official driver pipeline, but automatic callback time remains an
    estimate because WM_INPUT does not expose the kernel callback's packet batch boundaries.
    """
    if not physical_input_user_confirmed:
        return _empty_result(
            "original_input_not_confirmed",
            "The per-recording Original Input confirmation was not enabled; replay is intentionally unavailable.",
        )
    if not isinstance(rawaccel_snapshot, dict) or rawaccel_snapshot.get("parse_status") not in {"valid", "valid_json_no_profiles"}:
        return _empty_result("settings_snapshot_unavailable", "A valid Raw Accel settings.json snapshot is unavailable.")
    version = str(rawaccel_snapshot.get("file_version") or "")
    if version != "1.7.0":
        return _empty_result("unsupported_settings_version", f"Exact replay is currently pinned to Raw Accel 1.7.0; snapshot version is {version or 'unknown'}.")
    if not Path(telemetry_path).is_file():
        return _empty_result("telemetry_missing", "The lossless mouse telemetry file is missing.")

    device_configs = device_configs_by_path or {}
    device_states: dict[str, _DeviceReplayState] = {}
    device_profiles: dict[str, dict[str, Any]] = {}
    device_curves: dict[str, tuple[_Curve, _Curve]] = {}
    device_profile_sources: dict[str, str] = {}
    accumulators: dict[str, dict[str, Any]] = {}
    skipped_reasons: dict[str, int] = defaultdict(int)
    total_processed = 0
    total_skipped = 0
    total_abs_error = 0.0
    total_sq_error = 0.0
    total_axis_values = 0
    total_exact_pairs = 0
    max_error = 0.0
    timing_sources: dict[str, int] = defaultdict(int)
    replay_limit_reached = False

    try:
        with gzip.open(telemetry_path, "rt", encoding="utf-8") as stream:
            for line in stream:
                if not line.strip():
                    continue
                try:
                    sample = json.loads(line)
                except json.JSONDecodeError:
                    total_skipped += 1
                    skipped_reasons["malformed_telemetry_row"] += 1
                    continue
                if not isinstance(sample, dict):
                    total_skipped += 1
                    skipped_reasons["invalid_telemetry_row"] += 1
                    continue
                physical_x = sample.get("physical_dx")
                physical_y = sample.get("physical_dy")
                if physical_x is None or physical_y is None:
                    continue
                if sample.get("physical_input_source") != "rawaccel_extra_info_user_confirmed":
                    total_skipped += 1
                    skipped_reasons["original_input_channel_not_trusted"] += 1
                    continue
                device_path = sample.get("device_path")
                if not device_path or str(device_path) not in device_configs:
                    total_skipped += 1
                    skipped_reasons["device_configuration_unresolved"] += 1
                    continue
                device_key = str(device_path)
                config = device_configs[device_key]
                if not config.get("resolved", False):
                    total_skipped += 1
                    skipped_reasons["device_configuration_unresolved"] += 1
                    continue
                if not config.get("set_extra_info", False):
                    total_skipped += 1
                    skipped_reasons["set_extra_info_disabled_in_snapshot"] += 1
                    continue
                if config.get("disable", False):
                    total_skipped += 1
                    skipped_reasons["device_disabled_in_snapshot"] += 1
                    continue

                if device_key not in device_states:
                    try:
                        profile, profile_source = _profile_for_device(rawaccel_snapshot, config)
                        device_profiles[device_key] = profile
                        device_profile_sources[device_key] = profile_source
                        device_curves[device_key] = _profile_curve_pair(profile)
                        device_states[device_key] = _DeviceReplayState(profile, config)
                        accumulators[device_key] = {
                            "device_name": config.get("device_name"),
                            "device_profile": profile.get("profile_name"),
                            "profile_source": profile_source,
                            "profile_selection_verified": False,
                            "samples_compared": 0,
                            "samples_skipped": 0,
                            "exact_pair_matches": 0,
                            "exact_x_matches": 0,
                            "exact_y_matches": 0,
                            "sum_abs_error": 0.0,
                            "sum_sq_error": 0.0,
                            "axis_values": 0,
                            "max_abs_error": 0.0,
                            "timing_sources": defaultdict(int),
                        }
                    except ReplayError as exc:
                        total_skipped += 1
                        skipped_reasons["profile_not_replayable"] += 1
                        continue

                timestamp_ns = sample.get("timestamp_ns")
                if not isinstance(timestamp_ns, int):
                    total_skipped += 1
                    skipped_reasons["timestamp_missing"] += 1
                    continue
                state = device_states[device_key]
                try:
                    dt_ms, timing_source = state.time_for_sample(timestamp_ns, config)
                except ReplayError:
                    total_skipped += 1
                    skipped_reasons["invalid_device_time_configuration"] += 1
                    continue
                if dt_ms is None:
                    total_skipped += 1
                    skipped_reasons[timing_source] += 1
                    continue
                timing_sources[timing_source] += 1
                accumulators[device_key]["timing_sources"][timing_source] += 1

                try:
                    _, _, predicted_x, predicted_y = _apply_profile(
                        device_profiles[device_key],
                        state,
                        config,
                        int(physical_x),
                        int(physical_y),
                        dt_ms,
                        device_curves[device_key],
                    )
                except (ReplayError, ArithmeticError, OverflowError, ValueError) as exc:
                    total_skipped += 1
                    skipped_reasons["model_evaluation_error"] += 1
                    accumulators[device_key]["last_model_error"] = str(exc)
                    continue

                observed_x = int(sample.get("output_dx", sample.get("dx", 0)))
                observed_y = int(sample.get("output_dy", sample.get("dy", 0)))
                error_x = float(predicted_x - observed_x)
                error_y = float(predicted_y - observed_y)
                absolute_errors = (abs(error_x), abs(error_y))
                pair_error = max(absolute_errors)
                exact_x = predicted_x == observed_x
                exact_y = predicted_y == observed_y
                exact_pair = exact_x and exact_y

                bucket = accumulators[device_key]
                bucket["samples_compared"] += 1
                bucket["exact_pair_matches"] += int(exact_pair)
                bucket["exact_x_matches"] += int(exact_x)
                bucket["exact_y_matches"] += int(exact_y)
                bucket["sum_abs_error"] += sum(absolute_errors)
                bucket["sum_sq_error"] += error_x * error_x + error_y * error_y
                bucket["axis_values"] += 2
                bucket["max_abs_error"] = max(bucket["max_abs_error"], pair_error)

                total_processed += 1
                total_exact_pairs += int(exact_pair)
                total_abs_error += sum(absolute_errors)
                total_sq_error += error_x * error_x + error_y * error_y
                total_axis_values += 2
                max_error = max(max_error, pair_error)
                if total_processed >= max_samples:
                    replay_limit_reached = True
                    break
    except (OSError, EOFError) as exc:
        return _empty_result("telemetry_read_error", f"Could not read the telemetry stream: {exc}")

    device_results: list[dict[str, Any]] = []
    for device_key, bucket in accumulators.items():
        count = int(bucket["samples_compared"])
        axes = int(bucket["axis_values"])
        device_results.append({
            "device_name": bucket["device_name"],
            "device_path": device_key,
            "device_profile": bucket["device_profile"],
            "profile_source": bucket["profile_source"],
            "profile_selection_verified": False,
            "samples_compared": count,
            "exact_pair_match_rate": bucket["exact_pair_matches"] / count if count else None,
            "exact_x_match_rate": bucket["exact_x_matches"] / count if count else None,
            "exact_y_match_rate": bucket["exact_y_matches"] / count if count else None,
            "mean_absolute_error_counts": bucket["sum_abs_error"] / axes if axes else None,
            "rmse_counts": math.sqrt(bucket["sum_sq_error"] / axes) if axes else None,
            "max_absolute_error_counts": bucket["max_abs_error"] if count else None,
            "timing_sources": dict(bucket["timing_sources"]),
            "last_model_error": bucket.get("last_model_error"),
        })

    if total_processed == 0:
        result = _empty_result(
            "no_comparable_original_samples",
            "No samples had a trusted Original Input pair, a matched device configuration and a replayable profile/time model.",
        )
        result["samples_skipped"] = total_skipped
        result["skipped_reasons"] = dict(skipped_reasons)
        return result

    result = {
        "schema_version": 1,
        "status": "comparison_complete",
        "message": "Predicted Raw Accel post-driver counts were compared with the recorded Windows Raw Input counts.",
        "source_channel": "Raw Accel setExtraInfo original counts (user-confirmed)",
        "observed_channel": "Windows Raw Input post-driver deltas",
        "algorithm": "Raw Accel 1.7.0 driver pipeline; offline deterministic replay",
        "active_driver_profile_verified": False,
        "profile_assignment_source": "settings.json device-to-profile mapping and default-first-profile rule",
        "timing_model": (
            "mixed_fixed_poll_interval_and_raw_input_interarrival_estimates"
            if len(timing_sources) > 1 else next(iter(timing_sources), "not_available")
        ),
        "timing_sources": dict(timing_sources),
        "samples_compared": total_processed,
        "samples_skipped": total_skipped,
        "exact_pair_matches": total_exact_pairs,
        "exact_pair_match_rate": total_exact_pairs / total_processed,
        "mean_absolute_error_counts": total_abs_error / total_axis_values if total_axis_values else None,
        "rmse_counts": math.sqrt(total_sq_error / total_axis_values) if total_axis_values else None,
        "max_absolute_error_counts": max_error,
        "replay_limit_reached": replay_limit_reached,
        "skipped_reasons": dict(skipped_reasons),
        "devices": device_results,
        "limitations": [
            "The settings.json file is a configuration snapshot, not proof of the profile currently loaded by the kernel driver.",
            "Raw Input timestamps are captured after the filter stack; auto-time replay estimates the driver's per-callback interval from inter-arrival time and cannot recover callback packet batching.",
            "WM_INPUT rows may not map one-to-one to the kernel driver's callback packet batches.",
            "A close model/output match is consistency evidence, not proof that the selected profile was active on the physical mouse.",
            "USBPcap/HID report capture remains outside this phase; this report compares the user-confirmed Raw Accel ExtraInformation original channel with post-driver Raw Input.",
        ],
    }
    return result
