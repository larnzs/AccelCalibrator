from __future__ import annotations

import json
import zipfile
from pathlib import Path


ANALYSIS_FILES = (
    "session.json",
    "summary.json",
    "movement_analysis.json",
    "motion_aggregates.jsonl",
    "environment_events.jsonl",
    "paired_game_sessions.json",
)


def export_analysis_bundle(session_dir: str | Path, destination: str | Path) -> Path:
    """Export session metadata and time-window aggregates, excluding compressed raw packets."""
    source = Path(session_dir).expanduser().resolve()
    target = Path(destination).expanduser().resolve()
    if not source.is_dir():
        raise FileNotFoundError(f"Session directory does not exist: {source}")
    if target == source or source in target.parents:
        raise ValueError("The analysis bundle must be saved outside the session folder.")

    target.parent.mkdir(parents=True, exist_ok=True)
    manifest = {
        "format": "AccelCalibrator compact mouse-calibration bundle",
        "version": 5,
        "included": [],
        "excluded": ["telemetry.jsonl.gz", "telemetry.jsonl"],
        "note": (
            "Contains session metadata, summary statistics, dual-channel movement analysis, "
            "50/100/250/500 ms rolling-window aggregates, timestamped target/crosshair environment "
            "events, paired ValTrainer session IDs, QPC clock-comparison metadata, and optional mousepad movement "
            "analysis / heatmap data. The full packet stream "
            "remains in telemetry.jsonl.gz."
        ),
    }

    with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for relative in ANALYSIS_FILES:
            path = source / relative
            if path.is_file():
                archive.write(path, arcname=relative)
                manifest["included"].append(relative)
        archive.writestr(
            "analysis_manifest.json",
            json.dumps(manifest, indent=2, ensure_ascii=False),
        )

    return target
