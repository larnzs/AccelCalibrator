# Raw Accel math / analysis reference

This folder is retained as a source reference for Raw Accel calibration, curve math, X/Y response and telemetry-analysis algorithms.

The standalone PySide GUI, calculator dialog, overlay, Windows launcher, packaging metadata and executable build have been removed. There is no application entry point and no release artifact is produced from this folder.

Reusable mathematics and analysis modules remain under `src/adaptive_jump_recorder`; the most relevant module is `rawaccel_calculator.py`, which contains the Jump curve, Synchronous parameter solving, X/Y response and related formula helpers.

Tests remain under `tests`. Run them from the repository root with the root test-only Python workflow.
