# Raw Accel Standalone Toolkit

This directory preserves the original Windows/Python companion application that lived at the repository root before the Godot/ValTrainer integration.

It is deliberately kept as a **standalone project**. It is not imported by ValTrainer and does not change the normal Sens Finder or the new Raw Accel Sens Finder.

## Preserved capabilities

- Read-only parsing of Raw Accel `settings.json`, profile selection, and driver control-device/version probing.
- Raw Accel Jump X/Y and vector response calculator, including Whole / By Component, Domain, Range, output ratios, and Gain handling.
- Synchronous minimum/maximum sensitivity solver (Base Sensitivity + Motivity) and the associated mathematical evaluator.
- Windows Raw Input capture, optional Raw Accel ExtraInformation channel, post-driver telemetry, movement analysis, mousepad mapping/heatmap, and session export.
- Local loopback environment-event bridge for future controlled aim-test integrations.
- Original test suite and design/reference documentation.

## Separation and safety contract

Raw Accel remains the external Windows kernel-mode driver. This project only reads configuration snapshots and records/analyzes input. It does not write or activate Raw Accel profiles, inject input into games, or reimplement the Raw Accel driver inside an application.

The standalone Python tools here must remain independent from `external/ValTrainer`. In particular, do not connect their acceleration evaluator to ValTrainer's game input path; the Raw Accel Sens Finder consumes applied movement telemetry and does not apply acceleration a second time.

## Run on Windows

Requires 64-bit Windows, Python 3.11+, and the dependencies declared in `requirements.txt`.

From this directory:

```powershell
py -3.11 -m venv .venv
.\.venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
pip install -e .
pip install pytest
python -m adaptive_jump_recorder.app
```

To run the preserved tests:

```powershell
pytest -q
```

Or use `run_windows.bat` after installing the dependencies.

## Layout

- `src/adaptive_jump_recorder/` — standalone application, Raw Accel parser/calculators, capture, telemetry and analysis.
- `tests/` — the original Python tests.
- `docs/` — architecture, data dictionary, calibration plan, event protocol, and X/Y guide.
- `pyproject.toml` / `requirements.txt` — isolated Python project configuration.

The original root README from the source snapshot is retained in `docs/ORIGINAL_README.md` for historical reference.

## Source snapshot

Copied from the repository's original `main` tree at commit `e8301739be88d71511912d6ef8cc16caff259d6f`. This is a source-preservation change only; no build or runtime tests are claimed as part of this consolidation.
