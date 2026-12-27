from __future__ import annotations

import gzip
import json
import math
from pathlib import Path
from typing import Any

from .motion_analysis import _ChannelAccumulator


DISTANCE_MIN_M = 1
DISTANCE_MAX_M = 100
DISTANCE_BIN_COUNT = DISTANCE_MAX_M - DISTANCE_MIN_M + 1
MAX_CROSSHAIR_SAMPLES_PER_TARGET = 4096


def _distance_bin(distance_m: float) -> int:
    return max(
        DISTANCE_MIN_M,
        min(DISTANCE_MAX_M, int(math.floor(float(distance_m) + 0.5))),
    )


def _point_distance(a: dict[str, Any], b: dict[str, Any]) -> float:
    return math.hypot(float(a["x"]) - float(b["x"]), float(a["y"]) - float(b["y"]))


def _projection(point: dict[str, Any], origin: dict[str, Any], ux: float, uy: float) -> float:
    return (
        (float(point["x"]) - float(origin["x"])) * ux
        + (float(point["y"]) - float(origin["y"])) * uy
    )


class _TargetTrace:
    def __init__(self, target: dict[str, Any]) -> None:
        self.target_id = str(target["target_id"])
        self.trial_id = str(target["trial_id"])
        self.distance_m = float(target["target_distance_m"])
        self.coordinate_space = target.get("coordinate_space")
        self.target_radius = target.get("target_radius")
        self.initial_target_position = dict(target["target_position"])
        self.initial_crosshair_position: dict[str, Any] | None = None
        self.last_crosshair_position: dict[str, Any] | None = None
        self.target_moved = False
        self.crosshair_sample_count = 0
        self.errors: list[float] = []
        self.max_progress_units = 0.0
        self.initial_error_units: float | None = None
        self._direction_to_target: tuple[float, float] | None = None
        self.samples_truncated = False

    def update_target(self, target: dict[str, Any]) -> None:
        position = target.get("target_position")
        if position is not None and _point_distance(position, self.initial_target_position) > 1e-9:
            self.target_moved = True
        velocity = target.get("target_velocity")
        if velocity is not None and math.hypot(float(velocity["x"]), float(velocity["y"])) > 1e-9:
            self.target_moved = True
        if target.get("coordinate_space") != self.coordinate_space:
            self.target_moved = True
        if target.get("target_distance_m") is not None:
            self.distance_m = float(target["target_distance_m"])
        if position is not None:
            target["target_position"] = position

    def add_crosshair(self, event: dict[str, Any], target: dict[str, Any]) -> None:
        crosshair = event.get("crosshair_position")
        target_position = target.get("target_position")
        if crosshair is None or target_position is None:
            return
        if event.get("coordinate_space") != target.get("coordinate_space"):
            return

        crosshair = dict(crosshair)
        target_position = dict(target_position)
        error = _point_distance(crosshair, target_position)
        self.crosshair_sample_count += 1
        if len(self.errors) < MAX_CROSSHAIR_SAMPLES_PER_TARGET:
            self.errors.append(error)
        else:
            self.samples_truncated = True

        if self.initial_crosshair_position is None:
            self.initial_crosshair_position = crosshair
            initial_dx = float(target_position["x"]) - float(crosshair["x"])
            initial_dy = float(target_position["y"]) - float(crosshair["y"])
            initial_error = math.hypot(initial_dx, initial_dy)
            self.initial_error_units = initial_error
            if initial_error > 1e-12:
                self._direction_to_target = (
                    initial_dx / initial_error,
                    initial_dy / initial_error,
                )
        elif self._direction_to_target is not None and not self.target_moved:
            ux, uy = self._direction_to_target
            progress = _projection(
                crosshair,
                self.initial_crosshair_position,
                ux,
                uy,
            )
            self.max_progress_units = max(self.max_progress_units, progress)
        self.last_crosshair_position = crosshair

    def result(self) -> dict[str, Any]:
        errors = self.errors
        mean_error = sum(errors) / len(errors) if errors else None
        sorted_errors = sorted(errors)
        p95_error = (
            sorted_errors[min(len(sorted_errors) - 1, math.ceil(len(sorted_errors) * 0.95) - 1)]
            if sorted_errors else None
        )
        overshoot = None
        undershoot = None
        endpoint_error = None
        overshoot_detected = None
        if (
            not self.target_moved
            and self.initial_crosshair_position is not None
            and self.last_crosshair_position is not None
            and self.initial_error_units is not None
            and self._direction_to_target is not None
        ):
            ux, uy = self._direction_to_target
            final_progress = _projection(
                self.last_crosshair_position,
                self.initial_crosshair_position,
                ux,
                uy,
            )
            overshoot = max(0.0, self.max_progress_units - self.initial_error_units)
            undershoot = (
                max(0.0, self.initial_error_units - final_progress)
                if overshoot <= 1e-9 else 0.0
            )
            endpoint_error = _point_distance(
                self.last_crosshair_position,
                self.initial_target_position,
            )
            overshoot_detected = overshoot > 1e-9

        return {
            "trial_id": self.trial_id,
            "target_id": self.target_id,
            "target_distance_m": round(self.distance_m, 2),
            "coordinate_space": self.coordinate_space,
            "crosshair_sample_count": self.crosshair_sample_count,
            "mean_target_error_coordinate_units": round(mean_error, 5) if mean_error is not None else None,
            "p95_target_error_coordinate_units": round(p95_error, 5) if p95_error is not None else None,
            "minimum_target_error_coordinate_units": round(min(errors), 5) if errors else None,
            "endpoint_error_coordinate_units": round(endpoint_error, 5) if endpoint_error is not None else None,
            "overshoot_coordinate_units": round(overshoot, 5) if overshoot is not None else None,
            "undershoot_coordinate_units": round(undershoot, 5) if undershoot is not None else None,
            "overshoot_detected": overshoot_detected,
            "target_was_moving": self.target_moved,
            "sample_storage_truncated": self.samples_truncated,
            "interpretation": (
                "Overshoot and undershoot are measured along the initial crosshair-to-target direction "
                "for a static target. Units are the declared coordinate space, not physical mouse centimetres."
            ),
        }


class _DistanceBucket:
    def __init__(self, distance_m: int, dpi: int) -> None:
        self.distance_m = distance_m
        self.output = _ChannelAccumulator()
        self.physical = _ChannelAccumulator(dpi=dpi)
        self.sample_count = 0
        self.timed_sample_count = 0
        self.physical_sample_count = 0
        self.trial_ids: set[str] = set()
        self.distance_sum = 0.0
        self.distance_count = 0
        self.aim_traces: list[dict[str, Any]] = []

    def add_sample(
        self,
        row: dict[str, Any],
        *,
        trial_id: str | None,
        measured_distance_m: float,
        dpi: int,
    ) -> None:
        timestamp = int(row.get("timestamp_ns") or 0)
        dt_ms = float(row.get("dt_ms") or 0.0)
        if dt_ms <= 0:
            dt_ms = 1.0
        timing_valid = bool(row.get("timing_valid", True))
        output_x = int(row.get("output_dx", row.get("dx", 0)) or 0)
        output_y = int(row.get("output_dy", row.get("dy", 0)) or 0)
        self.output.add(output_x, output_y, dt_ms, timing_valid=timing_valid)
        self.sample_count += 1
        self.timed_sample_count += int(timing_valid)
        if trial_id:
            self.trial_ids.add(trial_id)
        self.distance_sum += measured_distance_m
        self.distance_count += 1

        physical_x = row.get("physical_dx")
        physical_y = row.get("physical_dy")
        if physical_x is not None and physical_y is not None:
            self.physical.add(
                int(physical_x),
                int(physical_y),
                dt_ms,
                timing_valid=timing_valid,
            )
            self.physical_sample_count += 1

    def result(
        self,
        *,
        physical_input_user_confirmed: bool,
        base_cm360: dict[str, float] | None,
        yx_output_ratio: float | None,
    ) -> dict[str, Any]:
        output = self.output.result()
        physical = (
            self.physical.result()
            if self.physical_sample_count > 0 and physical_input_user_confirmed
            else None
        )
        output_path = float(output.get("path_distance_counts") or 0.0)
        physical_path = (
            float(physical.get("path_distance_counts") or 0.0)
            if physical is not None else 0.0
        )
        output_axes = output.get("axis_metrics") or {}
        physical_axes = physical.get("axis_metrics") or {} if physical is not None else {}
        x_input = float((physical_axes.get("x") or {}).get("absolute_delta_counts") or 0.0)
        y_input = float((physical_axes.get("y") or {}).get("absolute_delta_counts") or 0.0)
        x_output = float((output_axes.get("x") or {}).get("absolute_delta_counts") or 0.0)
        y_output = float((output_axes.get("y") or {}).get("absolute_delta_counts") or 0.0)
        x_ratio = x_output / x_input if x_input > 0 else None
        y_ratio = y_output / y_input if y_input > 0 else None
        path_ratio = output_path / physical_path if physical_path > 0 else None

        empirical_cm360_x = (
            base_cm360["cm_per_360"] / x_ratio
            if base_cm360 is not None and x_ratio is not None and x_ratio > 0 else None
        )
        empirical_cm360_y = (
            (base_cm360["cm_per_360"] / yx_output_ratio / y_ratio)
            if base_cm360 is not None
            and yx_output_ratio is not None
            and yx_output_ratio > 0
            and y_ratio is not None
            and y_ratio > 0 else None
        )
        return {
            "distance_m": self.distance_m,
            "mean_observed_target_distance_m": (
                round(self.distance_sum / self.distance_count, 2)
                if self.distance_count else None
            ),
            "sample_count": self.sample_count,
            "timed_sample_count": self.timed_sample_count,
            "physical_input_sample_count": self.physical_sample_count,
            "trial_count": len(self.trial_ids),
            "trial_ids": sorted(self.trial_ids),
            "physical_hand_input": physical,
            "post_accel_output": output,
            "observed_acceleration_response": {
                "overall_output_to_input_path_ratio": round(path_ratio, 5) if path_ratio is not None else None,
                "x_absolute_counts_ratio": round(x_ratio, 5) if x_ratio is not None else None,
                "y_absolute_counts_ratio": round(y_ratio, 5) if y_ratio is not None else None,
                "empirical_cm_per_360_x": round(empirical_cm360_x, 2) if empirical_cm360_x is not None else None,
                "empirical_cm_per_360_y": round(empirical_cm360_y, 2) if empirical_cm360_y is not None else None,
                "note": (
                    "Empirical X/Y output-to-original-input ratios for this distance bin. "
                    "cm/360 values are derived from the unaccelerated baseline and this observed packet ratio; "
                    "they are estimates, not the driver's exact instantaneous curve."
                ),
            },
        }


class _DistanceContext:
    def __init__(self) -> None:
        self.active_targets: dict[str, dict[str, Any]] = {}
        self.focused_target_id: str | None = None
        self.current_trial_id: str | None = None
        self.traces: dict[tuple[str, str], _TargetTrace] = {}

    def _active_target(self, target_id: str | None = None) -> dict[str, Any] | None:
        if target_id and target_id in self.active_targets:
            return self.active_targets[target_id]
        if self.focused_target_id and self.focused_target_id in self.active_targets:
            return self.active_targets[self.focused_target_id]
        if len(self.active_targets) == 1:
            return next(iter(self.active_targets.values()))
        return None

    def apply(self, event: dict[str, Any]) -> None:
        event_type = event.get("event_type")
        trial_id = event.get("trial_id")
        if event_type == "trial_start":
            self.current_trial_id = str(trial_id) if trial_id else None
            self.active_targets.clear()
            self.focused_target_id = None
            return
        if trial_id and self.current_trial_id is None:
            self.current_trial_id = str(trial_id)
        if trial_id and self.current_trial_id and str(trial_id) != self.current_trial_id:
            # Do not silently mix concurrent trials; reset context to the new trial.
            self.current_trial_id = str(trial_id)
            self.active_targets.clear()
            self.focused_target_id = None

        target_id = str(event.get("target_id")) if event.get("target_id") is not None else None
        if event_type == "target_spawn" and target_id:
            if event.get("target_distance_m") is None:
                return
            target = {
                "target_id": target_id,
                "trial_id": str(trial_id or self.current_trial_id or "unlabelled-trial"),
                "target_distance_m": float(event["target_distance_m"]),
                "target_position": event.get("target_position"),
                "target_velocity": event.get("target_velocity"),
                "target_radius": event.get("target_radius"),
                "coordinate_space": event.get("coordinate_space"),
                "viewport": event.get("viewport"),
            }
            self.active_targets[target_id] = target
            self.traces[(target["trial_id"], target_id)] = _TargetTrace(target)
            return
        if event_type == "target_update" and target_id in self.active_targets:
            target = self.active_targets[target_id]
            trace = self.traces.get((target["trial_id"], target_id))
            if trace:
                trace.update_target(event)
            if event.get("target_distance_m") is not None:
                target["target_distance_m"] = float(event["target_distance_m"])
            if event.get("target_position") is not None:
                target["target_position"] = event["target_position"]
            if event.get("target_velocity") is not None:
                target["target_velocity"] = event["target_velocity"]
            if event.get("coordinate_space") is not None:
                target["coordinate_space"] = event["coordinate_space"]
            return
        if event_type == "target_focus":
            self.focused_target_id = target_id
            return
        if event_type == "target_despawn" and target_id:
            self.active_targets.pop(target_id, None)
            if self.focused_target_id == target_id:
                self.focused_target_id = None
            return
        if event_type == "crosshair_position":
            target = self._active_target(target_id)
            if target is None:
                return
            trace = self.traces.get((target["trial_id"], target["target_id"]))
            if trace:
                trace.add_crosshair(event, target)
            return
        if event_type == "trial_end":
            self.active_targets.clear()
            self.focused_target_id = None
            self.current_trial_id = None

    def current_distance_target(self) -> dict[str, Any] | None:
        return self._active_target()

    def aim_results_by_distance(self) -> dict[int, dict[str, Any]]:
        grouped: dict[int, list[dict[str, Any]]] = {}
        for trace in self.traces.values():
            item = trace.result()
            distance_bin = _distance_bin(float(item["target_distance_m"]))
            grouped.setdefault(distance_bin, []).append(item)

        results: dict[int, dict[str, Any]] = {}
        for distance_bin, traces in grouped.items():
            errors = [
                float(trace["mean_target_error_coordinate_units"])
                for trace in traces
                if trace["mean_target_error_coordinate_units"] is not None
            ]
            static = [trace for trace in traces if not trace["target_was_moving"]]
            overshoots = [
                float(trace["overshoot_coordinate_units"])
                for trace in static
                if trace["overshoot_coordinate_units"] is not None
            ]
            undershoots = [
                float(trace["undershoot_coordinate_units"])
                for trace in static
                if trace["undershoot_coordinate_units"] is not None
            ]
            results[distance_bin] = {
                "target_trace_count": len(traces),
                "crosshair_sample_count": sum(trace["crosshair_sample_count"] for trace in traces),
                "coordinate_spaces": sorted({
                    str(trace["coordinate_space"])
                    for trace in traces if trace["coordinate_space"] is not None
                }),
                "mean_trial_target_error_coordinate_units": (
                    round(sum(errors) / len(errors), 5) if errors else None
                ),
                "static_target_trial_count": len(static),
                "overshoot_detected_trial_count": sum(
                    bool(trace["overshoot_detected"]) for trace in static
                ),
                "mean_overshoot_coordinate_units": (
                    round(sum(overshoots) / len(overshoots), 5) if overshoots else None
                ),
                "mean_undershoot_coordinate_units": (
                    round(sum(undershoots) / len(undershoots), 5) if undershoots else None
                ),
                "trials": traces,
            }
        return results


def _read_environment_events(path: str | Path | None) -> list[dict[str, Any]]:
    if path is None:
        return []
    event_path = Path(path)
    if not event_path.is_file():
        return []
    events: list[dict[str, Any]] = []
    with event_path.open("r", encoding="utf-8") as handle:
        for line in handle:
            if not line.strip():
                continue
            try:
                event = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(event, dict):
                continue
            try:
                timestamp = int(event.get("timestamp_ns") or event.get("received_timestamp_ns") or 0)
            except (TypeError, ValueError):
                continue
            if timestamp > 0:
                event["_analysis_timestamp_ns"] = timestamp
                events.append(event)
    events.sort(key=lambda event: int(event["_analysis_timestamp_ns"]))
    return events


def analyze_distance_condition_files(
    telemetry_path: str | Path,
    environment_events_path: str | Path | None,
    *,
    dpi: int,
    physical_input_user_confirmed: bool,
    base_cm360: dict[str, float] | None = None,
    yx_output_ratio: float | None = None,
) -> dict[str, Any]:
    """Build 100 fixed target-distance bins using timestamp-aligned mouse and environment events."""
    buckets = {
        distance: _DistanceBucket(distance, dpi)
        for distance in range(DISTANCE_MIN_M, DISTANCE_MAX_M + 1)
    }
    events = _read_environment_events(environment_events_path)
    context = _DistanceContext()
    event_index = 0
    unclassified_samples = 0
    ambiguous_target_samples = 0
    previous_timestamp: int | None = None
    total_samples = 0

    with gzip.open(Path(telemetry_path), "rt", encoding="utf-8") as handle:
        for line in handle:
            if not line.strip():
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue
            if not isinstance(row, dict):
                continue
            total_samples += 1
            timestamp = int(row.get("timestamp_ns") or 0)
            if timestamp <= 0:
                unclassified_samples += 1
                continue

            while (
                event_index < len(events)
                and int(events[event_index]["_analysis_timestamp_ns"]) <= timestamp
            ):
                context.apply(events[event_index])
                event_index += 1

            target = context.current_distance_target()
            if target is None:
                if len(context.active_targets) > 1 and not context.focused_target_id:
                    ambiguous_target_samples += 1
                else:
                    unclassified_samples += 1
                continue

            distance_m = float(target["target_distance_m"])
            distance_bin = _distance_bin(distance_m)
            trial_id = str(target["trial_id"])
            buckets[distance_bin].add_sample(
                row,
                trial_id=trial_id,
                measured_distance_m=distance_m,
                dpi=dpi,
            )
            previous_timestamp = timestamp

    # Process trailing crosshair/target outcome events after the last mouse packet.
    while event_index < len(events):
        context.apply(events[event_index])
        event_index += 1

    aim_results = context.aim_results_by_distance()
    bins: list[dict[str, Any]] = []
    for distance in range(DISTANCE_MIN_M, DISTANCE_MAX_M + 1):
        output = buckets[distance].result(
            physical_input_user_confirmed=physical_input_user_confirmed,
            base_cm360=base_cm360,
            yx_output_ratio=yx_output_ratio,
        )
        output["target_relative_aim"] = aim_results.get(
            distance,
            {
                "target_trace_count": 0,
                "crosshair_sample_count": 0,
                "coordinate_spaces": [],
                "mean_trial_target_error_coordinate_units": None,
                "static_target_trial_count": 0,
                "overshoot_detected_trial_count": 0,
                "mean_overshoot_coordinate_units": None,
                "mean_undershoot_coordinate_units": None,
                "trials": [],
            },
        )
        bins.append(output)

    observed = [item["distance_m"] for item in bins if item["sample_count"] > 0]
    return {
        "schema_version": 1,
        "distance_definition": {
            "minimum_m": DISTANCE_MIN_M,
            "maximum_m": DISTANCE_MAX_M,
            "bin_width_m": 1,
            "bin_assignment": "Nearest whole metre; original measured distance is retained as a per-bin mean.",
            "distance_is_a_context_label": (
                "Raw Accel does not receive target distance. Distance bins describe the environment during a trial; "
                "they do not directly select a driver curve."
            ),
        },
        "coverage": {
            "total_distance_bins": DISTANCE_BIN_COUNT,
            "observed_distance_bins_with_mouse_samples": len(observed),
            "missing_distance_bins": [
                distance for distance in range(DISTANCE_MIN_M, DISTANCE_MAX_M + 1)
                if distance not in observed
            ],
            "total_mouse_samples": total_samples,
            "classified_mouse_samples": sum(item["sample_count"] for item in bins),
            "unclassified_mouse_samples": unclassified_samples,
            "ambiguous_multi_target_samples": ambiguous_target_samples,
            "target_trace_count": len(context.traces),
        },
        "base_cm360": base_cm360,
        "physical_units_precision": "All reported path/range/cm/360 centimetres and millimetres are rounded to 2 decimal places; raw packet telemetry retains higher precision for re-analysis.",
        "by_target_distance_m": bins,
        "limitations": [
            "Each mouse sample is assigned to the focused target. Without a target_focus event, automatic assignment is only allowed when exactly one target is active in the trial.",
            "In multi-target scenes, ambiguous samples are excluded rather than attributed to an arbitrary target.",
            "Overshoot and undershoot are computed only for a static target with timestamped crosshair positions. Their unit is the event coordinate space (for example pixels or normalized-screen units), not physical mouse centimetres.",
            "For moving targets, crosshair-to-target error is reported but static-target overshoot/undershoot is suppressed.",
            "A target distance label alone does not determine the aiming angle; actual target/crosshair coordinates and the game coordinate transform are also required.",
            "At least one repeated trial per distance is needed for useful comparisons; bins with no samples are explicitly marked missing.",
        ],
    }
