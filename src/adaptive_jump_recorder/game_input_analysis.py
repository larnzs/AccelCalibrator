from __future__ import annotations

import gzip
import json
import math
import os
from collections import defaultdict
from pathlib import Path
from typing import Any, Iterable

from .game_performance import (
    analyze_empirical_response_shape,
    analyze_target_performance,
    evaluate_model_sufficiency,
)


SCHEMA_VERSION = 1
DEFAULT_BIN_MS = 10
DEFAULT_MAX_LAG_MS = 50
CAMERA_DEG_PER_COUNT = 0.07


def resolve_valtrainer_data_roots(environ: dict[str, str] | None = None) -> list[Path]:
    """Resolve the same per-user locations used by ValTrainer's Paths class."""
    env = os.environ if environ is None else environ
    candidates: list[Path] = []
    explicit = env.get("VALTRAINER_DATA_DIR")
    if explicit:
        candidates.append(Path(explicit).expanduser())
    roaming = env.get("APPDATA")
    local = env.get("LOCALAPPDATA")
    if roaming:
        candidates.extend((
            Path(roaming) / "ValTrainer",
            Path(roaming) / "Godot" / "app_userdata" / "ValTrainer",
        ))
    if local:
        candidates.extend((
            Path(local) / "ValTrainer",
            Path(local) / "Godot" / "app_userdata" / "ValTrainer",
        ))
    home = Path.home()
    candidates.extend((
        home / "AppData" / "Roaming" / "ValTrainer",
        home / "AppData" / "Local" / "ValTrainer",
        home / "AppData" / "Roaming" / "Godot" / "app_userdata" / "ValTrainer",
    ))
    result: list[Path] = []
    seen: set[str] = set()
    for path in candidates:
        try:
            key = str(path.resolve()).casefold()
        except OSError:
            key = str(path).casefold()
        if key not in seen:
            seen.add(key)
            result.append(path)
    return result


def _get(item: dict[str, Any], *names: str, default: Any = None) -> Any:
    for name in names:
        if name in item:
            return item[name]
    return default


def _finite(value: Any) -> float | None:
    try:
        result = float(value)
    except (TypeError, ValueError):
        return None
    return result if math.isfinite(result) else None


def _safe_mode(value: str) -> str:
    return "".join(char if char.isalnum() or char in "-_" else "-" for char in value)


def _mode_folders(mode_key: str, session_kind: str) -> tuple[str, ...]:
    if mode_key == "rawaccel_sensfinder":
        return ("rawaccel/telemetry",)
    if mode_key == "sensfinder":
        return ("telemetry/sensfinder",)
    if session_kind == "practice":
        return ("telemetry/practice",)
    return ("telemetry/drills", "telemetry/practice")


def _find_session_file(
    roots: Iterable[str | Path],
    mode_key: str,
    session_kind: str,
    game_session_id: str,
) -> Path | None:
    prefix = game_session_id[:8]
    pattern = f"*_{_safe_mode(mode_key)}_{prefix}.json.gz"
    for root in roots:
        for folder in _mode_folders(mode_key, session_kind):
            directory = Path(root) / folder
            try:
                matches = sorted(directory.glob(pattern), key=lambda path: path.stat().st_mtime, reverse=True)
            except OSError:
                continue
            for candidate in matches:
                try:
                    with gzip.open(candidate, "rt", encoding="utf-8") as stream:
                        payload = json.load(stream)
                    actual_id = _get(payload, "SessionId", "session_id")
                    if actual_id == game_session_id:
                        return candidate
                except (OSError, EOFError, json.JSONDecodeError, TypeError):
                    continue
    return None


def _load_gzip_json(path: Path) -> dict[str, Any]:
    with gzip.open(path, "rt", encoding="utf-8") as stream:
        value = json.load(stream)
    if not isinstance(value, dict):
        raise ValueError("ValTrainer telemetry root must be a JSON object.")
    return value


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


def _bucket_vectors(
    records: Iterable[dict[str, Any]],
    timestamp_names: tuple[str, ...],
    x_names: tuple[str, ...],
    y_names: tuple[str, ...],
    *,
    bin_ns: int,
    start_ns: int | None,
    end_ns: int | None,
) -> tuple[dict[int, list[float]], int, int]:
    buckets: dict[int, list[float]] = defaultdict(lambda: [0.0, 0.0])
    count = 0
    outside = 0
    for row in records:
        timestamp = _get(row, *timestamp_names)
        x = _finite(_get(row, *x_names))
        y = _finite(_get(row, *y_names))
        if not isinstance(timestamp, int) or x is None or y is None:
            continue
        if start_ns is not None and timestamp < start_ns:
            outside += 1
            continue
        if end_ns is not None and timestamp > end_ns:
            outside += 1
            continue
        bucket = timestamp // bin_ns
        buckets[bucket][0] += x
        buckets[bucket][1] += y
        count += 1
    return dict(buckets), count, outside


def _compare_buckets(
    source: dict[int, list[float]],
    target: dict[int, list[float]],
    *,
    bin_ms: int,
    max_lag_ms: int,
) -> dict[str, Any]:
    if not source or not target:
        return {
            "available": False,
            "reason": "one_or_both_streams_have_no_samples_in_the_linked_game_window",
            "best_lag_ms": None,
            "correlation": {"x": None, "y": None, "combined": None},
            "active_bin_jaccard": None,
            "active_pair_bins": 0,
        }
    max_lag_bins = max(0, int(max_lag_ms // bin_ms))
    candidates: list[tuple[float, int, float | None, float | None, float | None, float | None, int]] = []
    for lag in range(-max_lag_bins, max_lag_bins + 1):
        keys = set(source)
        keys.update(index - lag for index in target)
        x_source: list[float] = []
        x_target: list[float] = []
        y_source: list[float] = []
        y_target: list[float] = []
        for index in sorted(keys):
            a = source.get(index, (0.0, 0.0))
            b = target.get(index + lag, (0.0, 0.0))
            if abs(a[0]) + abs(a[1]) + abs(b[0]) + abs(b[1]) <= 0.0:
                continue
            x_source.append(a[0])
            x_target.append(b[0])
            y_source.append(a[1])
            y_target.append(b[1])
        corr_x = _pearson(x_source, x_target)
        corr_y = _pearson(y_source, y_target)
        combined = _pearson(x_source + y_source, x_target + y_target)
        active_source = {index for index, value in source.items() if abs(value[0]) + abs(value[1]) > 0}
        active_target_shifted = {
            index - lag for index, value in target.items() if abs(value[0]) + abs(value[1]) > 0
        }
        union = active_source | active_target_shifted
        jaccard = len(active_source & active_target_shifted) / len(union) if union else None
        score = combined if combined is not None else -2.0
        candidates.append((score, lag, corr_x, corr_y, combined, jaccard, len(x_source)))
    best = max(candidates, key=lambda value: value[0])
    return {
        "available": best[4] is not None,
        "bin_ms": bin_ms,
        "search_range_ms": [-max_lag_bins * bin_ms, max_lag_bins * bin_ms],
        "best_lag_ms": best[1] * bin_ms if best[4] is not None else None,
        "lag_sign_convention": "positive means the target/game stream is later than the source stream",
        "correlation": {
            "x": round(best[2], 5) if best[2] is not None else None,
            "y": round(best[3], 5) if best[3] is not None else None,
            "combined": round(best[4], 5) if best[4] is not None else None,
        },
        "active_bin_jaccard": round(best[5], 5) if best[5] is not None else None,
        "active_pair_bins": best[6],
        "method": "Pearson correlation over non-empty 10 ms QPC-aligned vector bins; diagnostic lag search only",
    }


def _sum_vectors(records: Iterable[dict[str, Any]], x_names: tuple[str, ...], y_names: tuple[str, ...]) -> dict[str, Any]:
    rows = list(records)
    sum_x = sum_y = path = 0.0
    for row in rows:
        x = _finite(_get(row, *x_names))
        y = _finite(_get(row, *y_names))
        if x is None or y is None:
            continue
        sum_x += x
        sum_y += y
        path += math.hypot(x, y)
    return {
        "sample_count": len(rows),
        "net_dx": round(sum_x, 4),
        "net_dy": round(sum_y, 4),
        "path_counts": round(path, 4),
        "sum_abs_dx": round(sum(abs(_finite(_get(row, *x_names)) or 0.0) for row in rows), 4),
        "sum_abs_dy": round(sum(abs(_finite(_get(row, *y_names)) or 0.0) for row in rows), 4),
    }


def _wrap_degrees(value: float) -> float:
    while value > 180.0:
        value -= 360.0
    while value < -180.0:
        value += 360.0
    return value


def _camera_transform(events: list[dict[str, Any]]) -> dict[str, Any]:
    compared = 0
    missing = 0
    yaw_errors: list[float] = []
    pitch_errors: list[float] = []
    view_yaw_deltas: list[float] = []
    view_pitch_deltas: list[float] = []
    clamp_count = 0
    for event in events:
        dx = _finite(_get(event, "Dx", "dx"))
        dy = _finite(_get(event, "Dy", "dy"))
        sensitivity = _finite(_get(event, "CurrentSensitivity", "current_sensitivity"))
        zoom_multiplier = _finite(_get(event, "ZoomSensitivityMultiplier", "zoom_sensitivity_multiplier"))
        zoom = _finite(_get(event, "ViewZoom", "view_zoom"))
        before_yaw = _finite(_get(event, "BaseYawBefore", "base_yaw_before"))
        before_pitch = _finite(_get(event, "BasePitchBefore", "base_pitch_before"))
        after_yaw = _finite(_get(event, "BaseYawAfter", "base_yaw_after"))
        after_pitch = _finite(_get(event, "BasePitchAfter", "base_pitch_after"))
        view_yaw_before = _finite(_get(event, "ViewYawBefore", "view_yaw_before"))
        view_pitch_before = _finite(_get(event, "ViewPitchBefore", "view_pitch_before"))
        view_yaw_after = _finite(_get(event, "ViewYaw", "view_yaw"))
        view_pitch_after = _finite(_get(event, "ViewPitch", "view_pitch"))
        if None in (
            dx, dy, sensitivity, zoom_multiplier, zoom, before_yaw, before_pitch,
            after_yaw, after_pitch, view_yaw_before, view_pitch_before,
            view_yaw_after, view_pitch_after,
        ):
            missing += 1
            continue
        scale = CAMERA_DEG_PER_COUNT * sensitivity
        if zoom > 1.0:
            scale *= zoom_multiplier / zoom
        expected_yaw = _wrap_degrees(before_yaw + dx * scale)
        raw_expected_pitch = before_pitch - dy * scale
        expected_pitch = min(89.0, max(-89.0, raw_expected_pitch))
        if abs(raw_expected_pitch) >= 89.0:
            clamp_count += 1
        yaw_errors.append(_wrap_degrees(after_yaw - expected_yaw))
        pitch_errors.append(after_pitch - expected_pitch)
        view_yaw_deltas.append(_wrap_degrees(view_yaw_after - view_yaw_before))
        view_pitch_deltas.append(view_pitch_after - view_pitch_before)
        compared += 1

    def metrics(values: list[float]) -> dict[str, Any]:
        if not values:
            return {"mae_deg": None, "rmse_deg": None, "max_abs_error_deg": None}
        return {
            "mae_deg": round(sum(abs(value) for value in values) / len(values), 7),
            "rmse_deg": round(math.sqrt(sum(value * value for value in values) / len(values)), 7),
            "max_abs_error_deg": round(max(abs(value) for value in values), 7),
        }

    maximum_transform_error = max(
        max((abs(value) for value in yaw_errors), default=0.0),
        max((abs(value) for value in pitch_errors), default=0.0),
    )
    if compared == 0:
        transform_status = "not_recorded_in_this_valtrainer_build"
    else:
        transform_status = "validated" if maximum_transform_error <= 0.0001 else "mismatch"
    return {
        "status": transform_status,
        "model": "ValTrainer PlayerView.Look: 0.07 degrees/count × sensitivity × zoom factor",
        "events_compared": compared,
        "events_missing_pre_post_camera_fields": missing,
        "pitch_clamp_events": clamp_count,
        "yaw_transform_error": metrics(yaw_errors),
        "pitch_transform_error": metrics(pitch_errors),
        "observed_view_delta": {
            "mean_abs_yaw_delta_deg": round(sum(abs(value) for value in view_yaw_deltas) / len(view_yaw_deltas), 7) if view_yaw_deltas else None,
            "mean_abs_pitch_delta_deg": round(sum(abs(value) for value in view_pitch_deltas) / len(view_pitch_deltas), 7) if view_pitch_deltas else None,
        },
        "note": "The expected transform is evaluated offline against the recorded base camera angles; it does not modify or replay live input.",
    }


def _analyze_one_session(
    *,
    link: dict[str, Any],
    game_file: Path,
    raw_rows: list[dict[str, Any]],
    recorder_clock_frequency_hz: int,
    physical_input_user_confirmed: bool,
    rawaccel_replay_validation: dict[str, Any] | None,
) -> dict[str, Any]:
    game = _load_gzip_json(game_file)
    game_id = str(_get(game, "SessionId", "session_id", default=""))
    mode_key = str(_get(game, "ModeKey", "mode_key", default=""))
    game_clock_domain = str(_get(game, "ClockDomain", "clock_domain", default=""))
    game_frequency = int(_get(game, "ClockFrequencyHz", "clock_frequency_hz", default=0) or 0)
    if game_id != str(link.get("game_session_id") or ""):
        return {"status": "session_id_mismatch", "game_session_id": link.get("game_session_id")}
    if mode_key != str(link.get("mode_key") or ""):
        return {"status": "mode_key_mismatch", "game_session_id": game_id}
    if (
        not link.get("clock_comparable")
        or link.get("clock_domain") != "windows_qpc"
        or game_clock_domain != "windows_qpc"
        or game_frequency <= 0
        or game_frequency != recorder_clock_frequency_hz
        or int(link.get("clock_frequency_hz") or 0) != recorder_clock_frequency_hz
    ):
        return {
            "status": "clock_not_comparable",
            "game_session_id": game_id,
            "recorder_clock_frequency_hz": recorder_clock_frequency_hz,
            "game_clock_frequency_hz": game_frequency,
            "link_clock_comparable": bool(link.get("clock_comparable")),
        }

    start_ns = _get(link, "start_timestamp_ns", "first_seen_timestamp_ns")
    end_ns = _get(link, "end_timestamp_ns", "last_seen_timestamp_ns")
    start_ns = start_ns if isinstance(start_ns, int) and start_ns > 0 else None
    end_ns = end_ns if isinstance(end_ns, int) and end_ns > 0 else None
    if start_ns is not None and end_ns is not None and end_ns < start_ns:
        return {"status": "invalid_link_window", "game_session_id": game_id}

    applied = _get(game, "AppliedInputEvents", "applied_input_events", default=[])
    if not isinstance(applied, list):
        applied = []
    raw_in_window: list[dict[str, Any]] = []
    for row in raw_rows:
        timestamp = row.get("timestamp_ns")
        if not isinstance(timestamp, int):
            continue
        if start_ns is not None and timestamp < start_ns:
            continue
        if end_ns is not None and timestamp > end_ns:
            continue
        raw_in_window.append(row)

    # Do not correlate arbitrary desktop input that happened between the game's
    # start/end beacons. The recorder samples foreground PID on a 50 ms cadence.
    game_process_id = _get(link, "process_id")
    game_process_id = game_process_id if isinstance(game_process_id, int) and game_process_id > 0 else None
    raw_game_foreground = [
        row for row in raw_in_window
        if game_process_id is not None and row.get("foreground_process_id") == game_process_id
    ]
    raw_pid_missing = sum(1 for row in raw_in_window if row.get("foreground_process_id") is None)
    raw_other_foreground = sum(
        1 for row in raw_in_window
        if row.get("foreground_process_id") is not None
        and (game_process_id is None or row.get("foreground_process_id") != game_process_id)
    )
    game_in_window: list[dict[str, Any]] = []
    for row in applied:
        if not isinstance(row, dict):
            continue
        timestamp = _get(row, "MonotonicTimestampNs", "monotonic_timestamp_ns")
        if not isinstance(timestamp, int):
            continue
        if start_ns is not None and timestamp < start_ns:
            continue
        if end_ns is not None and timestamp > end_ns:
            continue
        game_in_window.append(row)

    bin_ns = DEFAULT_BIN_MS * 1_000_000
    raw_output_bins, _, _ = _bucket_vectors(
        raw_game_foreground, ("timestamp_ns",), ("output_dx", "dx"), ("output_dy", "dy"),
        bin_ns=bin_ns, start_ns=None, end_ns=None,
    )
    game_bins, _, _ = _bucket_vectors(
        game_in_window, ("MonotonicTimestampNs", "monotonic_timestamp_ns"),
        ("Dx", "dx"), ("Dy", "dy"), bin_ns=bin_ns, start_ns=None, end_ns=None,
    )
    output_summary = _sum_vectors(raw_game_foreground, ("output_dx", "dx"), ("output_dy", "dy"))
    game_summary = _sum_vectors(game_in_window, ("Dx", "dx"), ("Dy", "dy"))
    post_driver_alignment = _compare_buckets(
        raw_output_bins, game_bins, bin_ms=DEFAULT_BIN_MS, max_lag_ms=DEFAULT_MAX_LAG_MS
    )

    device_paths = {
        str(row.get("device_path")) for row in raw_game_foreground if row.get("device_path")
    }
    physical_rows = [
        row for row in raw_game_foreground
        if row.get("physical_input_source") == "rawaccel_extra_info_user_confirmed"
        and row.get("physical_dx") is not None
        and row.get("physical_dy") is not None
    ] if physical_input_user_confirmed else []
    physical_alignment: dict[str, Any] = {
        "available": False,
        "reason": "original_input_channel_not_user_confirmed_or_not_present",
    }
    physical_summary = None
    if physical_rows:
        physical_bins, _, _ = _bucket_vectors(
            physical_rows, ("timestamp_ns",), ("physical_dx",), ("physical_dy",),
            bin_ns=bin_ns, start_ns=None, end_ns=None,
        )
        physical_alignment = _compare_buckets(
            physical_bins, game_bins, bin_ms=DEFAULT_BIN_MS, max_lag_ms=DEFAULT_MAX_LAG_MS
        )
        physical_summary = _sum_vectors(physical_rows, ("physical_dx",), ("physical_dy",))

    camera = _camera_transform(game_in_window)
    performance = analyze_target_performance(game)
    response_shape = analyze_empirical_response_shape(
        raw_game_foreground,
        physical_input_user_confirmed=physical_input_user_confirmed,
    )
    model_decision = evaluate_model_sufficiency(
        response_shape,
        performance,
        rawaccel_replay_validation,
    )
    return {
        "status": "available",
        "game_session_id": game_id,
        "mode_key": mode_key,
        "session_kind": _get(game, "SessionKind", "session_kind"),
        "valtrainer_file": str(game_file),
        "qpc": {
            "clock_domain": game_clock_domain,
            "clock_frequency_hz": game_frequency,
            "link_start_seen": bool(link.get("start_event_seen")),
            "link_end_seen": bool(link.get("end_event_seen")),
            "heartbeat_count": int(link.get("heartbeat_count") or 0),
            "window_start_ns": start_ns,
            "window_end_ns": end_ns,
            "alignment": "direct_qpc_timestamps_no_offset_correction",
        },
        "raw_input_post_driver": output_summary,
        "raw_input_foreground_filter": {
            "game_process_id": game_process_id,
            "raw_samples_in_link_window": len(raw_in_window),
            "samples_matching_game_foreground": len(raw_game_foreground),
            "samples_missing_foreground_pid": raw_pid_missing,
            "samples_with_other_foreground_pid": raw_other_foreground,
            "foreground_pid_poll_interval_ms": 50,
            "note": "Cross-stream correlation and empirical response use only Raw Input samples whose sampled foreground PID matches the linked ValTrainer process.",
n        },
        "valtrainer_applied_input": {
            **game_summary,
            "dropped_applied_input_events": int(_get(game, "DroppedAppliedInputEvents", "dropped_applied_input_events", default=0) or 0),
        },
        "device_attribution": {
            "raw_input_device_count": len(device_paths),
            "single_device_stream": len(device_paths) == 1,
            "device_paths": sorted(device_paths),
            "note": "ValTrainer receives the logical game input stream; it does not expose a physical mouse device handle per ScreenRelative event. Raw Input device counts are restricted to samples with matching foreground PID.",
        },
        "post_driver_to_game": post_driver_alignment,
        "physical_input_to_game": {
            "available": bool(physical_rows),
            "physical_input": physical_summary,
            "alignment": physical_alignment,
            "trusted_sample_count": len(physical_rows),
        },
        "camera_transform": camera,
        "performance_evaluation": performance,
        "empirical_response_shape": response_shape,
        "model_sufficiency_decision": model_decision,
        "interpretation_limits": [
            "The Windows Raw Input stream is device-tagged; ValTrainer ScreenRelative events are a logical game stream without a per-event physical device handle.",
            "A correlation peak is diagnostic evidence of temporal/shape similarity, not proof of a one-to-one packet mapping.",
            "The lag search does not alter timestamps or subtract observed UDP transport latency.",
            "Camera transform validation checks the recorded PlayerView.Look equation; it does not establish that the driver profile snapshot was active.",
        ],
    }


def analyze_end_to_end_input(
    telemetry_path: str | Path,
    linked_game_sessions: list[dict[str, Any]],
    *,
    recorder_clock_domain: str | None,
    recorder_clock_frequency_hz: int | None,
    recorder_clock_comparable: bool,
    physical_input_user_confirmed: bool,
    valtrainer_roots: Iterable[str | Path] | None = None,
    rawaccel_replay_validation: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Join AccelCalibrator and ValTrainer streams using exact session IDs and shared Windows QPC."""
    result: dict[str, Any] = {
        "schema_version": SCHEMA_VERSION,
        "status": "no_linked_game_session",
        "analysis_scope": "offline_only_no_input_injection_or_driver_control",
        "bin_ms": DEFAULT_BIN_MS,
        "lag_search_ms": DEFAULT_MAX_LAG_MS,
        "recorder_clock": {
            "domain": recorder_clock_domain,
            "frequency_hz": recorder_clock_frequency_hz,
            "cross_process_comparable": bool(recorder_clock_comparable),
        },
        "physical_input_user_confirmed": bool(physical_input_user_confirmed),
        "sessions": [],
    }
    if not linked_game_sessions:
        return result
    if (
        recorder_clock_domain != "windows_qpc"
        or not recorder_clock_comparable
        or not isinstance(recorder_clock_frequency_hz, int)
        or recorder_clock_frequency_hz <= 0
    ):
        result["status"] = "recorder_clock_not_comparable"
        return result
    path = Path(telemetry_path)
    if not path.is_file():
        result["status"] = "raw_input_telemetry_missing"
        return result
    try:
        with gzip.open(path, "rt", encoding="utf-8") as stream:
            raw_rows = [
                row for line in stream if line.strip()
                for row in [json.loads(line)] if isinstance(row, dict)
            ]
    except (OSError, EOFError, json.JSONDecodeError) as exc:
        result["status"] = "raw_input_telemetry_error"
        result["message"] = str(exc)
        return result

    roots = list(valtrainer_roots) if valtrainer_roots is not None else resolve_valtrainer_data_roots()
    analyses: list[dict[str, Any]] = []
    for link in linked_game_sessions:
        if not isinstance(link, dict):
            continue
        game_id = str(link.get("game_session_id") or "")
        mode_key = str(link.get("mode_key") or "")
        session_kind = str(link.get("session_kind") or "drill")
        if len(game_id) < 8 or not mode_key:
            analyses.append({"status": "invalid_game_session_link"})
            continue
        game_file = _find_session_file(roots, mode_key, session_kind, game_id)
        if game_file is None:
            analyses.append({
                "status": "valtrainer_session_file_not_found",
                "game_session_id": game_id,
                "mode_key": mode_key,
                "searched_roots": [str(root) for root in roots],
            })
            continue
        try:
            analyses.append(_analyze_one_session(
                link=link,
                game_file=game_file,
                raw_rows=raw_rows,
                recorder_clock_frequency_hz=recorder_clock_frequency_hz,
                physical_input_user_confirmed=physical_input_user_confirmed,
                rawaccel_replay_validation=rawaccel_replay_validation,
            ))
        except Exception as exc:
            analyses.append({
                "status": "analysis_error",
                "game_session_id": game_id,
                "message": f"{type(exc).__name__}: {exc}",
            })
    result["sessions"] = analyses
    available = [item for item in analyses if item.get("status") == "available"]
    if available:
        result["status"] = "available"
        result["available_session_count"] = len(available)
    elif analyses:
        statuses = sorted({str(item.get("status") or "unknown") for item in analyses})
        result["status"] = statuses[0] if len(statuses) == 1 else "no_comparable_game_session"
    return result
