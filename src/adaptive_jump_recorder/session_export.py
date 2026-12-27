from __future__ import annotations

import json
import zipfile
from pathlib import Path


ANALYSIS_FILES = ("session.json", "summary.json")


def export_analysis_bundle(session_dir: str | Path, destination: str | Path) -> Path:
    """Export compact session metadata and aggregates, excluding raw packet telemetry."""
    source = Path(session_dir).expanduser().resolve()
    target = Path(destination).expanduser().resolve()
    if not source.is_dir():
        raise FileNotFoundError(f"Session directory does not exist: {source}")
    if target == source or source in target.parents:
        raise ValueError("The analysis bundle must be saved outside the session folder.")

    target.parent.mkdir(parents=True, exist_ok=True)
    manifest = {
        "format": "AccelCalibrator compact mouse-calibration bundle",
        "version": 1,
        "included": [],
        "excluded": ["telemetry.jsonl"],
        "note": (
            "Contains session metadata and physical-movement aggregates. "
            "Raw per-packet telemetry is intentionally excluded to keep the bundle small."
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
