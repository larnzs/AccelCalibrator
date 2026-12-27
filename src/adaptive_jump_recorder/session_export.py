from __future__ import annotations

import json
import zipfile
from pathlib import Path


ANALYSIS_FILES = (
    "session.json",
    "summary.json",
    "trials.jsonl",
    "visual/frames.jsonl",
    "visual/capture_status.json",
)


def export_analysis_bundle(session_dir: str | Path, destination: str | Path) -> Path:
    """Export compact session metadata and visual samples, deliberately excluding raw telemetry."""
    source = Path(session_dir).expanduser().resolve()
    target = Path(destination).expanduser().resolve()
    if not source.is_dir():
        raise FileNotFoundError(f"Session directory does not exist: {source}")
    if target == source or source in target.parents:
        raise ValueError("The analysis bundle must be saved outside the session folder.")

    target.parent.mkdir(parents=True, exist_ok=True)
    manifest = {
        "format": "AccelCalibrator analysis bundle",
        "version": 1,
        "included": [],
        "excluded": ["telemetry.jsonl"],
        "note": (
            "Raw per-packet telemetry is intentionally excluded. Mouse distance and "
            "movement-range aggregates are included in summary.json and trials.jsonl."
        ),
    }

    with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for relative in ANALYSIS_FILES:
            path = source / relative
            if path.is_file():
                archive.write(path, arcname=relative)
                manifest["included"].append(relative)

        frames_dir = source / "visual" / "frames"
        if frames_dir.is_dir():
            for frame in sorted(frames_dir.glob("*.jpg")):
                relative = frame.relative_to(source).as_posix()
                archive.write(frame, arcname=relative)
                manifest["included"].append(relative)

        archive.writestr(
            "analysis_manifest.json",
            json.dumps(manifest, indent=2, ensure_ascii=False),
        )

    return target
