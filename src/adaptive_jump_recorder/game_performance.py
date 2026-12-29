from __future__ import annotations

import math
from typing import Any


SCHEMA_VERSION = 1
RANGES = (("short", 0.0, 2.0), ("medium", 2.0, 8.0), ("long", 8.0, float("inf")))
WINDOW_NS = 10_000_000
MIN_SAMPLES = 100
MIN_WINDOWS = 30
MIN_BINS = 6


def _pick(row: dict[str, Any], *keys: str, default: Any = None) -> Any:
    for key in keys:
        if key in row:
            return row[key]
    return default


def _num(value: Any) -> float | None:
    if isinstance(value, bool):
        return None
    try:
        result = float(value)
    except (TypeError, ValueError):
        return None
    return result if math.isfinite(result) else None


def _int(value: Any) -> int | None:
    if isinstance(value, bool):
        return None
    try:
        return int(value)
    except (TypeError, ValueError, OverflowError):
        return None


def _median(values: list[float]) -> float | None:
    if not values:
        return None
    values = sorted(values)
    i = len(values) // 2
    return values[i] if len(values) % 2 else (values[i - 1] + values[i]) / 2.0


def _pct(values: list[float], p: float) -> float | None:
    if not values:
        return None
    values = sorted(values)
    pos = (len(values) - 1) * min(1.0, max(0.0, p))
    lo, hi = int(math.floor(pos)), int(math.ceil(pos))
    return values[lo] if lo == hi else values[lo] * (hi - pos) + values[hi] * (pos - lo)


def _range(value: float) -> str:
    for name, low, high in RANGES:
        if low <= value < high:
            return name
    return "long"


def _reversals(values: list[float]) -> int:
    previous = 0
    count = 0
    for value in values:
        sign = 1 if value > 0 else -1 if value < 0 else 0
        if sign and previous and sign != previous:
            count += 1
        if sign:
            previous = sign
    return count


def _pearson(left: list[float], right: list[float]) -> float | None:
    if len(left) < 3 or len(left) != len(right):
        return None
    mean_left = sum(left) / len(left)
    mean_right = sum(right) / len(right)
    centered_left = [value - mean_left for value in left]
    centered_right = [value - mean_right for value in right]
    sum_left = sum(value * value for value in centered_left)
    sum_right = sum(value * value for value in centered_right)
    if sum_left <= 1e-12 or sum_right <= 1e-12:
        return None
    return sum(a * b for a, b in zip(centered_left, centered_right)) / math.sqrt(sum_left * sum_right)


def _slope_per_count(inputs: list[float], response: list[float]) -> float | None:
    if len(inputs) < 3 or len(inputs) != len(response):
        return None
    mean_x = sum(inputs) / len(inputs)
    mean_y = sum(response) / len(response)
    denominator = sum((value - mean_x) ** 2 for value in inputs)
    if denominator <= 1e-12:
        return None
    return sum((x - mean_x) * (y - mean_y) for x, y in zip(inputs, response)) / denominator


def _cv(values: list[float]) -> float | None:
    if len(values) < 3:
        return None
    mean = sum(values) / len(values)
    if abs(mean) <= 1e-12:
        return None
    return math.sqrt(sum((v - mean) ** 2 for v in values) / (len(values) - 1)) / abs(mean)


def _episodes(frames: list[dict[str, Any]], max_gap_s: float = 0.25) -> list[list[dict[str, Any]]]:
    ordered = sorted(
        (f for f in frames if isinstance(f, dict)),
        key=lambda f: (_int(_pick(f, "Index", "index", default=0)) or 0, _num(_pick(f, "T", "t", default=0)) or 0),
    )
    result: list[list[dict[str, Any]]] = []
    current: list[dict[str, Any]] = []
    current_id = None
    previous_t = None

    def flush() -> None:
        nonlocal current, current_id, previous_t
        if current:
            result.append(current)
        current, current_id, previous_t = [], None, None

    for frame in ordered:
        focus_id = _int(_pick(frame, "FocusId", "focus_id", default=0)) or 0
        t = _num(_pick(frame, "T", "t"))
        x = _num(_pick(frame, "FocusYaw", "focus_yaw"))
        y = _num(_pick(frame, "FocusPitch", "focus_pitch"))
        radius = _num(_pick(frame, "FocusRadiusDeg", "FocusRadius", "focus_radius_deg"))
        if focus_id <= 0 or t is None or x is None or y is None or radius is None or radius <= 0:
            flush()
            continue
        if current and (focus_id != current_id or previous_t is None or t < previous_t or t - previous_t > max_gap_s):
            flush()
        if not current:
            current_id = focus_id
        current.append(frame)
        previous_t = t
    flush()
    return result


def _episode(
    frames: list[dict[str, Any]], shots: list[dict[str, Any]], inputs: list[dict[str, Any]]
) -> dict[str, Any]:
    focus_id = _int(_pick(frames[0], "FocusId", "focus_id", default=0)) or 0
    first_t = _num(_pick(frames[0], "T", "t")) or 0.0
    xs = [_num(_pick(f, "FocusYaw", "focus_yaw")) or 0.0 for f in frames]
    ys = [_num(_pick(f, "FocusPitch", "focus_pitch")) or 0.0 for f in frames]
    radii = [_num(_pick(f, "FocusRadiusDeg", "FocusRadius", "focus_radius_deg")) or 0.0 for f in frames]
    times = [_num(_pick(f, "T", "t")) or first_t for f in frames]
    errors = [math.hypot(x, y) for x, y in zip(xs, ys)]
    norm = [err / radius if radius > 0 else 0.0 for err, radius in zip(errors, radii)]
    on = [err <= radius for err, radius in zip(errors, radii)]
    initial_error = errors[0]
    initial_length = max(initial_error, 1e-12)
    ux, uy = xs[0] / initial_length, ys[0] / initial_length
    projected = [x * ux + y * uy for x, y in zip(xs, ys)]
    acquisition_index = next((i for i, v in enumerate(on) if v), None)
    acquisition_ms = (times[acquisition_index] - first_t) * 1000.0 if acquisition_index is not None else None
    last_outside = max((i for i, v in enumerate(on) if not v), default=-1)
    settle_index = last_outside + 1
    settled = settle_index < len(on) and (times[-1] - times[settle_index]) * 1000.0 >= 50.0 and all(on[settle_index:])
    overshoot = any(p < -r for p, r in zip(projected, radii)) and any(p > r for p, r in zip(projected, radii))
    max_overshoot = max((max(0.0, -p - r) for p, r in zip(projected, radii)), default=0.0)
    undershoot = acquisition_index is None and projected[-1] > radii[-1] and not overshoot

    first_index = _int(_pick(frames[0], "Index", "index", default=0))
    last_index = _int(_pick(frames[-1], "Index", "index", default=first_index or 0))
    first_index = 0 if first_index is None else first_index
    last_index = first_index if last_index is None else last_index
    episode_inputs = []
    for event in inputs:
        if not isinstance(event, dict):
            continue
        fi = _int(_pick(event, "FrameIndex", "frame_index"))
        if fi is not None and first_index <= fi <= last_index:
            episode_inputs.append(event)
    dx = [_num(_pick(e, "Dx", "dx")) or 0.0 for e in episode_inputs]
    dy = [_num(_pick(e, "Dy", "dy")) or 0.0 for e in episode_inputs]
    approach = [x * ux - y * uy for x, y in zip(dx, dy)]

    # Frame deltas are the game-side input accumulated for each frame. Pair them
    # with the change in target-relative error over that frame interval.
    frame_dx = [_num(_pick(frame, "AppliedDx", "applied_dx")) or 0.0 for frame in frames]
    frame_dy = [_num(_pick(frame, "AppliedDy", "applied_dy")) or 0.0 for frame in frames]
    error_delta_x = [xs[index] - xs[index - 1] for index in range(1, len(frames))]
    error_delta_y = [ys[index] - ys[index - 1] for index in range(1, len(frames))]
    response_dx = [-value for value in error_delta_x]
    response_dy = error_delta_y
    interval_dx = frame_dx[1:]
    interval_dy = frame_dy[1:]
    target_motion_response = {
        "matched_frame_intervals": max(0, len(frames) - 1),
        "horizontal": {
            "input_axis": "AppliedDx",
            "toward_target_error_change": "-delta FocusYaw",
            "pearson_correlation": _pearson(interval_dx, response_dx),
            "target_motion_degrees_per_input_count": _slope_per_count(interval_dx, response_dx),
        },
        "vertical": {
            "input_axis": "AppliedDy",
            "toward_target_error_change": "delta FocusPitch",
            "pearson_correlation": _pearson(interval_dy, response_dy),
            "target_motion_degrees_per_input_count": _slope_per_count(interval_dy, response_dy),
        },
        "note": "The signs follow PlayerView.Look: positive X reduces positive target yaw error; positive Y increases positive target pitch offset. Target movement and other game camera effects can also change the error.",
    }

    episode_shots = []
    for shot in shots:
        if not isinstance(shot, dict):
            continue
        sid = _int(_pick(shot, "FocusId", "focus_id", default=0)) or 0
        st = _num(_pick(shot, "T", "t"))
        if sid == focus_id and st is not None and first_t <= st <= times[-1]:
            episode_shots.append(shot)
    hits = sum(1 for s in episode_shots if (_int(_pick(s, "Zone", "zone", default=-1)) is not None and _int(_pick(s, "Zone", "zone", default=-1)) >= 0))
    shot_count = len(episode_shots)
    final_error = errors[-1]
    return {
        "focus_id": focus_id,
        "range": _range(initial_error),
        "range_basis": "initial_target_angular_offset_degrees",
        "initial_target_error_deg": round(initial_error, 5),
        "initial_target_radius_deg": round(radii[0], 5),
        "duration_ms": round(max(0.0, (times[-1] - first_t) * 1000.0), 3),
        "frame_count": len(frames),
        "tracking": {
            "mean_error_deg": round(sum(errors) / len(errors), 5),
            "rms_error_deg": round(math.sqrt(sum(e * e for e in errors) / len(errors)), 5),
            "p95_error_deg": round(_pct(errors, 0.95) or 0.0, 5),
            "mean_normalized_error_radii": round(sum(norm) / len(norm), 5),
            "p95_normalized_error_radii": round(_pct(norm, 0.95) or 0.0, 5),
            "on_target_percent": round(100.0 * sum(on) / len(on), 3),
        },
        "acquisition": {
            "acquired": acquisition_index is not None,
            "acquisition_time_ms": round(max(0.0, acquisition_ms), 3) if acquisition_ms is not None else None,
            "settled": settled,
            "settling_time_ms": round(max(0.0, (times[settle_index] - first_t) * 1000.0), 3) if settled else None,
            "final_error_deg": round(final_error, 5),
            "final_error_radii": round(final_error / radii[-1], 5) if radii[-1] > 0 else None,
            "overshoot_observed": overshoot,
            "max_overshoot_beyond_radius_deg": round(max_overshoot, 5),
            "undershoot_observed": undershoot,
        },
        "applied_input": {
            "event_count": len(episode_inputs),
            "signed_dx": round(sum(dx), 4),
            "signed_dy": round(sum(dy), 4),
            "absolute_dx": round(sum(abs(v) for v in dx), 4),
            "absolute_dy": round(sum(abs(v) for v in dy), 4),
            "x_direction_reversals": _reversals(dx),
            "y_direction_reversals": _reversals(dy),
            "approach_direction_reversals": _reversals(approach),
            "target_relative_motion_response": target_motion_response,
        },
        "shots": {
            "count": shot_count,
            "hits": hits,
            "misses": shot_count - hits,
            "hit_rate_percent": round(100.0 * hits / shot_count, 3) if shot_count else None,
        },
    }


def _summarize(name: str, episodes: list[dict[str, Any]]) -> dict[str, Any]:
    count = len(episodes)
    if not count:
        return {"range": name, "episode_count": 0, "coverage": "missing", "tracking": None, "acquisition": None,
                "overshoot_percent": None, "undershoot_percent": None, "shots": None,
                "episode_variation": {"acquisition_time_cv": None, "final_error_cv": None}}

    def vals(*path: str) -> list[float]:
        output = []
        for ep in episodes:
            value: Any = ep
            for key in path:
                value = value.get(key) if isinstance(value, dict) else None
            number = _num(value)
            if number is not None:
                output.append(number)
        return output

    mean_error = vals("tracking", "mean_normalized_error_radii")
    p95_error = vals("tracking", "p95_normalized_error_radii")
    on_target = vals("tracking", "on_target_percent")
    acquisition = vals("acquisition", "acquisition_time_ms")
    settling = vals("acquisition", "settling_time_ms")
    final_error = vals("acquisition", "final_error_radii")
    shot_count = sum(int(e["shots"]["count"]) for e in episodes)
    hit_count = sum(int(e["shots"]["hits"]) for e in episodes)
    acquisition_cv, final_cv = _cv(acquisition), _cv(final_error)
    corr_x = [v for e in episodes if (v := _num(e["applied_input"]["target_relative_motion_response"]["horizontal"]["pearson_correlation"])) is not None]
    corr_y = [v for e in episodes if (v := _num(e["applied_input"]["target_relative_motion_response"]["vertical"]["pearson_correlation"])) is not None]
    slope_x = [v for e in episodes if (v := _num(e["applied_input"]["target_relative_motion_response"]["horizontal"]["target_motion_degrees_per_input_count"])) is not None]
    slope_y = [v for e in episodes if (v := _num(e["applied_input"]["target_relative_motion_response"]["vertical"]["target_motion_degrees_per_input_count"])) is not None]
    return {
        "range": name,
        "episode_count": count,
        "coverage": "adequate_for_initial_review" if count >= 3 else "limited",
        "tracking": {
            "mean_normalized_error_radii": round(sum(mean_error) / len(mean_error), 5) if mean_error else None,
            "mean_p95_normalized_error_radii": round(sum(p95_error) / len(p95_error), 5) if p95_error else None,
            "mean_on_target_percent": round(sum(on_target) / len(on_target), 3) if on_target else None,
        },
        "acquisition": {
            "mean_acquisition_time_ms": round(sum(acquisition) / len(acquisition), 3) if acquisition else None,
            "mean_settling_time_ms": round(sum(settling) / len(settling), 3) if settling else None,
            "mean_final_error_radii": round(sum(final_error) / len(final_error), 5) if final_error else None,
        },
        "applied_input_to_target_motion": {
            "mean_horizontal_correlation": round(sum(corr_x) / len(corr_x), 5) if corr_x else None,
            "mean_vertical_correlation": round(sum(corr_y) / len(corr_y), 5) if corr_y else None,
            "mean_horizontal_degrees_per_count": round(sum(slope_x) / len(slope_x), 7) if slope_x else None,
            "mean_vertical_degrees_per_count": round(sum(slope_y) / len(slope_y), 7) if slope_y else None,
            "episodes_with_horizontal_correlation": len(corr_x),
            "episodes_with_vertical_correlation": len(corr_y),
        },
        "overshoot_percent": round(100.0 * sum(bool(e["acquisition"]["overshoot_observed"]) for e in episodes) / count, 3),
        "undershoot_percent": round(100.0 * sum(bool(e["acquisition"]["undershoot_observed"]) for e in episodes) / count, 3),
        "shots": {"count": shot_count, "hits": hit_count, "hit_rate_percent": round(100.0 * hit_count / shot_count, 3) if shot_count else None},
        "episode_variation": {
            "acquisition_time_cv": round(acquisition_cv, 5) if acquisition_cv is not None else None,
            "final_error_cv": round(final_cv, 5) if final_cv is not None else None,
            "interpretation": "Between-episode variation proxy; target identity/geometry is not guaranteed to be identical across episodes.",
        },
    }


def analyze_target_performance(game_session: dict[str, Any]) -> dict[str, Any]:
    """Measure target-relative performance from ValTrainer frames, shots and applied-input events."""
    frames = _pick(game_session, "Frames", "frames", default=[])
    shots = _pick(game_session, "Shots", "shots", default=[])
    inputs = _pick(game_session, "AppliedInputEvents", "applied_input_events", default=[])
    frames = frames if isinstance(frames, list) else []
    shots = shots if isinstance(shots, list) else []
    inputs = inputs if isinstance(inputs, list) else []
    raw_episodes = _episodes(frames)
    episodes = [_episode(ep, shots, inputs) for ep in raw_episodes if len(ep) >= 2]
    by_range = {
        label: _summarize(label, [e for e in episodes if e["range"] == label])
        for label, _, _ in RANGES
    }
    target_frames = sum(len(ep) for ep in raw_episodes)
    analyzed_frames = sum(int(e["frame_count"]) for e in episodes)
    status = "target_context_unavailable" if not episodes else "limited_target_context" if analyzed_frames < 20 else "available"
    return {
        "schema_version": SCHEMA_VERSION,
        "status": status,
        "method": "Target-relative angular error from ValTrainer session frames; no screen pixels or game memory are inferred.",
        "range_definition": {
            "basis": "initial target angular offset from crosshair, not physical target distance",
            "short_degrees": [0.0, 2.0],
            "medium_degrees": [2.0, 8.0],
            "long_degrees": [8.0, None],
        },
        "data_quality": {
            "frame_count": len(frames),
            "target_frame_count": target_frames,
            "analyzed_episode_count": len(episodes),
            "dropped_applied_input_events": _int(_pick(game_session, "DroppedAppliedInputEvents", "dropped_applied_input_events", default=0)) or 0,
            "note": "Focus episodes split when target identity changes or focus data has a gap over 250 ms. Episodes are observational segments, not guaranteed randomized trials.",
        },
        "overall": _summarize("all", episodes) if episodes else None,
        "by_range": by_range,
        "episodes": episodes,
        "limitations": [
            "The range groups are based on initial target angular offset; they are not physical mouse travel or target world-distance bins.",
            "Overshoot and undershoot are conservative geometric proxies from the target-relative error path; moving targets can also change the projected error.",
            "Episode-to-episode variation is not a controlled repeatability statistic unless task, target geometry, and conditions are repeated consistently.",
            "A hit outcome is counted from ValTrainer shot Zone values; it is not an external Aim Lab or CS2 outcome.",
        ],
    }


def _weighted_median(values: list[tuple[float, float]]) -> float | None:
    valid = sorted((v, w) for v, w in values if math.isfinite(v) and math.isfinite(w) and w > 0)
    if not valid:
        return None
    total = sum(w for _, w in valid)
    running = 0.0
    for value, weight in valid:
        running += weight
        if running >= total / 2.0:
            return value
    return valid[-1][0]


def _response_bins(windows: list[dict[str, Any]], maximum_bins: int = 8) -> list[dict[str, Any]]:
    ordered = sorted(windows, key=lambda x: x["median_speed_counts_ms"])
    if len(ordered) < MIN_WINDOWS:
        return []
    count = min(maximum_bins, max(MIN_BINS, len(ordered) // 5))
    result = []
    for i in range(min(count, len(ordered))):
        selected = ordered[i * len(ordered) // count:(i + 1) * len(ordered) // count]
        speeds = [float(x["median_speed_counts_ms"]) for x in selected]
        gains = [float(x["path_gain"]) for x in selected]
        result.append({
            "bin": i + 1,
            "quantile_range": [round(i / count, 4), round((i + 1) / count, 4)],
            "window_count": len(selected),
            "sample_count": sum(int(x["sample_count"]) for x in selected),
            "median_speed_counts_ms": round(_median(speeds) or 0.0, 5),
            "median_output_input_path_gain": round(_median(gains) or 0.0, 5),
            "gain_iqr": [round(_pct(gains, 0.25) or 0.0, 5), round(_pct(gains, 0.75) or 0.0, 5)],
        })
    return result


def _wmean(points: list[dict[str, Any]], key: str) -> float:
    total = sum(int(p["window_count"]) for p in points)
    return sum(float(p[key]) * int(p["window_count"]) for p in points) / total if total else 0.0


def _log_fit(points: list[dict[str, Any]]) -> tuple[float, float, float] | None:
    weights = [int(p["window_count"]) for p in points]
    xs = [math.log(max(float(p["median_speed_counts_ms"]), 1e-9)) for p in points]
    ys = [float(p["median_output_input_path_gain"]) for p in points]
    total = sum(weights)
    if total <= 0:
        return None
    mx = sum(x * w for x, w in zip(xs, weights)) / total
    my = sum(y * w for y, w in zip(ys, weights)) / total
    denom = sum(w * (x - mx) ** 2 for x, w in zip(xs, weights))
    if denom <= 1e-12:
        return None
    slope = sum(w * (x - mx) * (y - my) for x, y, w in zip(xs, ys, weights)) / denom
    intercept = my - slope * mx
    sse = sum(w * (y - intercept - slope * x) ** 2 for x, y, w in zip(xs, ys, weights))
    return intercept, slope, sse


def _bic(sse: float, n: int, k: int) -> float:
    return n * math.log(max(sse / max(n, 1), 1e-12)) + k * math.log(max(n, 2))


def _fit_models(points: list[dict[str, Any]]) -> dict[str, Any]:
    n = sum(int(p["window_count"]) for p in points)
    mean = _wmean(points, "median_output_input_path_gain")
    constant_sse = sum(int(p["window_count"]) * (float(p["median_output_input_path_gain"]) - mean) ** 2 for p in points)
    fits: dict[str, dict[str, Any]] = {
        "constant": {
            "bic": _bic(constant_sse, n, 1),
            "weighted_rmse": math.sqrt(constant_sse / max(n, 1)),
            "parameters": 1,
            "description": "one fixed output/input path gain across observed speeds",
        }
    }
    best_piece = None
    for split in range(2, len(points) - 1):
        left, right = points[:split], points[split:]
        left_mean = _wmean(left, "median_output_input_path_gain")
        right_mean = _wmean(right, "median_output_input_path_gain")
        sse = sum(
            int(p["window_count"]) * (float(p["median_output_input_path_gain"]) - (left_mean if i < split else right_mean)) ** 2
            for i, p in enumerate(points)
        )
        candidate = (_bic(sse, n, 3), split, left_mean, right_mean, sse)
        if best_piece is None or candidate[0] < best_piece[0]:
            best_piece = candidate
    if best_piece is not None:
        fits["two_regime"] = {
            "bic": best_piece[0],
            "weighted_rmse": math.sqrt(best_piece[4] / max(n, 1)),
            "parameters": 3,
            "break_after_bin": best_piece[1],
            "lower_speed_gain": round(best_piece[2], 5),
            "higher_speed_gain": round(best_piece[3], 5),
            "description": "two constant response regions with one fitted breakpoint; Jump-like shape only",
        }
    log_fit = _log_fit(points)
    if log_fit is not None:
        intercept, slope, sse = log_fit
        fits["smooth_log_trend"] = {
            "bic": _bic(sse, n, 2),
            "weighted_rmse": math.sqrt(sse / max(n, 1)),
            "parameters": 2,
            "intercept": round(intercept, 6),
            "slope_per_log_speed": round(slope, 6),
            "description": "smooth trend against log observed input speed; not an exact Raw Accel Synchronous replay",
        }
    ranked = sorted(fits.items(), key=lambda item: item[1]["bic"])
    best_name, best = ranked[0]
    second = ranked[1][1]["bic"] if len(ranked) > 1 else None
    margin = second - best["bic"] if second is not None else None
    relative_rmse = best["weighted_rmse"] / max(abs(mean), 1e-9)
    gains = [float(p["median_output_input_path_gain"]) for p in points]
    dynamic = (max(gains) - min(gains)) / max(abs(_median(gains) or 0.0), 1e-9)
    if relative_rmse > 0.20:
        classification = "response_shape_inconclusive_high_variance"
    elif best_name == "constant" and (margin is None or margin < 6.0 or dynamic < 0.05):
        classification = "single_regime_sufficient"
    elif margin is None or margin < 6.0:
        classification = "ambiguous_response_shape"
    elif best_name == "two_regime":
        classification = "two_regime_response_supported"
    elif best_name == "smooth_log_trend":
        classification = "smooth_speed_dependent_response_supported"
    else:
        classification = "ambiguous_response_shape"
    return {
        "classification": classification,
        "best_fit": best_name,
        "bic_margin_over_next_model": round(margin, 4) if margin is not None else None,
        "relative_weighted_rmse": round(relative_rmse, 5),
        "observed_gain_dynamic_range_fraction": round(dynamic, 5),
        "models": fits,
        "warning": "Shape classification is observational and is not proof of the active Raw Accel profile or a causal preference for that curve family.",
    }


def _speed_coverage(windows: list[dict[str, Any]]) -> dict[str, Any]:
    speeds = [float(item["median_speed_counts_ms"]) for item in windows if float(item["median_speed_counts_ms"]) > 0]
    if not speeds:
        return {"minimum_counts_ms": None, "maximum_counts_ms": None, "range_ratio": None, "unique_speed_count": 0}
    minimum, maximum = min(speeds), max(speeds)
    return {
        "minimum_counts_ms": round(minimum, 5),
        "maximum_counts_ms": round(maximum, 5),
        "range_ratio": round(maximum / minimum, 5),
        "unique_speed_count": len({round(value, 4) for value in speeds}),
    }


def _analyze_axis_response(raw_rows: list[dict[str, Any]], axis: str) -> dict[str, Any]:
    input_key = "physical_dx" if axis == "x" else "physical_dy"
    output_key = "output_dx" if axis == "x" else "output_dy"
    windows: dict[int, dict[str, Any]] = {}
    sample_count = 0
    for row in raw_rows:
        timestamp = _int(row.get("timestamp_ns"))
        physical = _num(row.get(input_key))
        output = _num(row.get(output_key))
        dt_ms = _num(row.get("dt_ms"))
        if timestamp is None or physical is None or output is None or dt_ms is None or dt_ms <= 0:
            continue
        distance = abs(physical)
        if distance <= 0:
            continue
        bucket = timestamp // WINDOW_NS
        item = windows.setdefault(bucket, {"input_path": 0.0, "output_path": 0.0, "speed_weights": [], "sample_count": 0})
        item["input_path"] += distance
        item["output_path"] += abs(output)
        item["speed_weights"].append((distance / dt_ms, distance))
        item["sample_count"] += 1
        sample_count += 1

    response_windows = []
    for index, item in sorted(windows.items()):
        speed = _weighted_median(item["speed_weights"])
        if item["input_path"] <= 0 or item["sample_count"] <= 0 or speed is None or speed <= 0:
            continue
        response_windows.append({
            "window_index": index,
            "median_speed_counts_ms": speed,
            "path_gain": item["output_path"] / item["input_path"],
            "sample_count": item["sample_count"],
        })
    base: dict[str, Any] = {
        "axis": axis.upper(),
        "status": "unavailable",
        "sample_count": sample_count,
        "response_window_count": len(response_windows),
        "speed_unit": "absolute axis counts per millisecond using the recorded Raw Input interarrival interval",
        "gain_unit": "post-driver absolute axis path / user-confirmed original-input absolute axis path",
        "response_bins": [],
        "model_fits": None,
    }
    if sample_count < 50:
        base["reason"] = "insufficient_axis_samples"
        return base
    if len(response_windows) < 20:
        base["reason"] = "insufficient_axis_active_windows"
        return base
    speed_coverage = _speed_coverage(response_windows)
    base["speed_coverage"] = speed_coverage
    if (speed_coverage["range_ratio"] or 0.0) < 1.5 or speed_coverage["unique_speed_count"] < MIN_BINS:
        base["reason"] = "insufficient_axis_speed_diversity"
        return base
    bins = _response_bins(response_windows)
    base["response_bins"] = bins
    if len(bins) < MIN_BINS:
        base["reason"] = "insufficient_axis_speed_diversity"
        return base
    base["status"] = "available"
    base["model_fits"] = _fit_models(bins)
    return base


def analyze_empirical_response_shape(raw_rows: list[dict[str, Any]], *, physical_input_user_confirmed: bool) -> dict[str, Any]:
    """Fit constant, two-regime and smooth empirical response shapes to trusted input/output windows."""
    result: dict[str, Any] = {
        "status": "unavailable",
        "method": "Per-device 10 ms path-gain windows grouped into observed-speed quantiles; speed uses Raw Input interarrival estimates.",
        "window_ms": 10,
        "minimum_samples": MIN_SAMPLES,
        "minimum_windows": MIN_WINDOWS,
        "minimum_speed_bins": MIN_BINS,
        "physical_input_user_confirmed": bool(physical_input_user_confirmed),
        "response_bins": [],
        "model_fits": None,
    }
    if not physical_input_user_confirmed:
        result["reason"] = "original_input_channel_not_user_confirmed"
        return result
    trusted = [
        row for row in raw_rows
        if isinstance(row, dict)
        and row.get("physical_input_source") == "rawaccel_extra_info_user_confirmed"
        and row.get("physical_dx") is not None and row.get("physical_dy") is not None
        and _pick(row, "timing_valid") is True
        and (_num(_pick(row, "input_speed_counts_ms")) or 0.0) > 0
        and _pick(row, "device_path")
        and _int(_pick(row, "timestamp_ns")) is not None
    ]
    devices = sorted({str(row["device_path"]) for row in trusted})
    result["trusted_sample_count"] = len(trusted)
    result["device_count"] = len(devices)
    if not trusted:
        result["reason"] = "no_trusted_timed_physical_samples"
        return result
    if len(devices) != 1:
        result["reason"] = "multiple_mouse_devices_cannot_be_attributed_to_one_game_stream"
        result["device_paths"] = devices
        return result

    windows: dict[int, dict[str, Any]] = {}
    for row in trusted:
        bucket = int(row["timestamp_ns"]) // WINDOW_NS
        item = windows.setdefault(bucket, {"physical_path": 0.0, "output_path": 0.0, "speed_weights": [], "sample_count": 0})
        px, py = _num(row.get("physical_dx")) or 0.0, _num(row.get("physical_dy")) or 0.0
        ox, oy = _num(_pick(row, "output_dx", "dx")) or 0.0, _num(_pick(row, "output_dy", "dy")) or 0.0
        step = math.hypot(px, py)
        if step <= 0:
            continue
        item["physical_path"] += step
        item["output_path"] += math.hypot(ox, oy)
        item["speed_weights"].append((_num(row.get("input_speed_counts_ms")) or 0.0, step))
        item["sample_count"] += 1

    response_windows = []
    for index, item in sorted(windows.items()):
        speed = _weighted_median(item["speed_weights"])
        if item["physical_path"] > 0 and item["sample_count"] > 0 and speed is not None and speed > 0:
            response_windows.append({
                "window_index": index,
                "median_speed_counts_ms": speed,
                "path_gain": item["output_path"] / item["physical_path"],
                "sample_count": item["sample_count"],
            })
    result["response_window_count"] = len(response_windows)
    if len(trusted) < MIN_SAMPLES:
        result["reason"] = "insufficient_trusted_samples"
        return result
    if len(response_windows) < MIN_WINDOWS:
        result["reason"] = "insufficient_active_10ms_windows"
        return result
    speed_coverage = _speed_coverage(response_windows)
    result["speed_coverage"] = speed_coverage
    if (speed_coverage["range_ratio"] or 0.0) < 1.5 or speed_coverage["unique_speed_count"] < MIN_BINS:
        result["reason"] = "insufficient_input_speed_diversity"
        return result
    bins = _response_bins(response_windows)
    result["response_bins"] = bins
    if len(bins) < MIN_BINS:
        result["reason"] = "insufficient_input_speed_diversity"
        return result
    axis_models = {
        "x": _analyze_axis_response(trusted, "x"),
        "y": _analyze_axis_response(trusted, "y"),
    }
    result.update({
        "status": "available",
        "device_path": devices[0],
        "model_fits": _fit_models(bins),
        "axis_models": axis_models,
        "interpretation": {
            "speed_unit": "counts_per_ms_from_post-filter_Raw_Input_interarrival",
            "gain_unit": "post-driver output path counts / user-confirmed original-input path counts",
            "speed_bins": "equal-population quantiles; absolute speed limits vary with the observed recording",
            "active_driver_profile_verified": False,
            "not_a_claim": "The input channel is user-confirmed ExtraInformation, but DPI normalization and active in-memory driver profile are not independently verified.",
        },
    })
    return result


def evaluate_model_sufficiency(response_shape: dict[str, Any], performance: dict[str, Any], replay_validation: dict[str, Any] | None) -> dict[str, Any]:
    """Combine measured response shape and target outcomes into a conservative model decision."""
    ranges = performance.get("by_range") if isinstance(performance, dict) else {}
    ranges = ranges if isinstance(ranges, dict) else {}
    coverage = {label: int((ranges.get(label) or {}).get("episode_count") or 0) for label in ("short", "medium", "long")}
    adequate_coverage = all(value >= 3 for value in coverage.values())
    performance_status = str(performance.get("status") or "unavailable") if isinstance(performance, dict) else "unavailable"
    adequate = adequate_coverage and performance_status == "available"
    combined_classification = ((response_shape.get("model_fits") or {}).get("classification")
                                if isinstance(response_shape, dict) and isinstance(response_shape.get("model_fits"), dict) else None)
    axis_models = response_shape.get("axis_models") if isinstance(response_shape, dict) else {}
    axis_models = axis_models if isinstance(axis_models, dict) else {}
    axis_classifications = {
        axis: ((axis_models.get(axis) or {}).get("model_fits") or {}).get("classification")
        for axis in ("x", "y")
    }
    axes_available = all((axis_models.get(axis) or {}).get("status") == "available" for axis in ("x", "y"))
    if axes_available and axis_classifications["x"] == axis_classifications["y"]:
        classification = axis_classifications["x"]
    elif axes_available:
        classification = "axis_specific_response_shapes_differ"
    else:
        classification = combined_classification
    replay = replay_validation if isinstance(replay_validation, dict) else {}
    replay_rate = _num(replay.get("exact_pair_match_rate"))
    replay_samples = _int(replay.get("samples_compared")) or 0
    replay_status = "unavailable"
    if replay_samples >= 50 and replay_rate is not None:
        replay_status = "strong_snapshot_consistency" if replay_rate >= 0.90 else "partial_snapshot_consistency" if replay_rate >= 0.70 else "weak_snapshot_consistency"

    if response_shape.get("status") != "available":
        decision = "insufficient_physical_input_response_data"
    elif not axes_available:
        decision = "insufficient_x_y_axis_response_data"
    elif performance_status != "available":
        decision = "insufficient_target_performance_quality"
    elif not adequate_coverage:
        decision = "insufficient_short_medium_long_outcome_coverage"
    elif classification == "single_regime_sufficient":
        decision = "no_evidence_that_a_richer_acceleration_curve_is_needed"
    elif classification == "two_regime_response_supported":
        decision = "two_regime_curve_is_a_candidate_for_controlled_ab_test"
    elif classification == "smooth_speed_dependent_response_supported":
        decision = "richer_smooth_curve_is_a_candidate_for_controlled_ab_test"
    elif classification == "axis_specific_response_shapes_differ":
        decision = "x_y_response_shapes_differ_candidate_for_controlled_ab_test"
    else:
        decision = "response_shape_is_not_decisive"
    candidate = decision in {
        "two_regime_curve_is_a_candidate_for_controlled_ab_test",
        "richer_smooth_curve_is_a_candidate_for_controlled_ab_test",
        "x_y_response_shapes_differ_candidate_for_controlled_ab_test",
    }
    axis_summary = {
        axis: {
            "status": (axis_models.get(axis) or {}).get("status", "unavailable"),
            "classification": ((axis_models.get(axis) or {}).get("model_fits") or {}).get("classification"),
            "reason": (axis_models.get(axis) or {}).get("reason"),
        }
        for axis in ("x", "y")
    }
    return {
        "schema_version": SCHEMA_VERSION,
        "status": "decision_ready" if response_shape.get("status") == "available" and axes_available and adequate else "collect_more_data",
        "decision": decision,
        "response_shape_classification": classification,
        "combined_response_shape_classification": combined_classification,
        "axis_response_shape_classifications": axis_classifications,
        "axis_response_models": axis_summary,
        "outcome_coverage": {
            "episodes_by_initial_angular_range": coverage,
            "minimum_episodes_per_range": 3,
            "performance_status": performance_status,
            "adequate_for_initial_decision": adequate,
        },
        "profile_replay_consistency": {
            "status": replay_status,
            "samples_compared": replay_samples,
            "exact_pair_match_rate": replay_rate,
            "active_driver_profile_verified": False,
        },
        "recommendation": "Run a randomized, repeated candidate comparison before changing any profile." if candidate
            else "Do not change settings from this recording; collect the missing data or keep the current profile pending a controlled comparison.",
        "safety_boundary": "No settings.json is written and no driver profile is changed. The chosen family is an experiment candidate, not an automatic profile recommendation.",
        "limitations": [
            "Output/input path gain is measured from captured samples; it is not a one-to-one HID packet mapping.",
            "Speed comes from post-filter Raw Input interarrival estimates and is not calibrated to physical IPS.",
            "Replay agreement is consistency with the saved settings snapshot, not proof of active kernel-driver state.",
            "Short/medium/long groups use initial target angular offset, not physical mouse distance.",
        ],
    }
