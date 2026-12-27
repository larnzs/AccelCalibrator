# AccelCalibrator

A standalone Windows desktop recorder for mouse telemetry and calibration research supporting Raw Accel / Adaptive Jump development.

**Current version:** 0.1.0  
**Status:** MVP — Windows runtime validation required

## Features

- Windows Raw Input capture for relative mouse movement.
- Foreground application and process detection.
- Raw Accel control-device detection and driver version query.
- Optional parsing of a user-selected settings.json snapshot.
- Floating always-on-top telemetry overlay.
- Four live charts: velocity, acceleration, raw X/Y deltas, and velocity distribution.
- Session metadata, JSONL telemetry, and summary export.
- Background telemetry writer so file I/O does not run in the Raw Input callback.

## Important limitations

- The recorder does not inject into games, read game memory, capture screenshots, keyboard input, or mouse buttons.
- A responding Raw Accel control device proves only that the control endpoint answered a version query. It does not prove that acceleration is enabled or which profile is assigned to a device.
- A selected settings.json is only a file snapshot; the driver may have a different active configuration.
- Windows Raw Input captures relative movement before Raw Accel's output transformation. This MVP does not capture post-driver output.
- Hardware DPI and polling rate are user-entered labels, not automatically verified measurements.
- The overlay is a standard topmost window. Some exclusive-fullscreen games may cover it; borderless mode is recommended for initial validation.
- Velocity, acceleration, and jerk are estimates derived from packet arrival times.

## Requirements

- Windows 10 or Windows 11
- Python 3.11, 64-bit recommended
- Dependencies in requirements.txt

## Quick start

Double-click run_windows.bat, or run manually in PowerShell:

    py -3.11 -m venv .venv
    .venv\Scripts\Activate.ps1
    python -m pip install --upgrade pip
    pip install -r requirements.txt
    $env:PYTHONPATH = "$PWD\src"
    python -m adaptive_jump_recorder.app

## Recording

1. Launch the recorder.
2. Confirm that Raw Input capture reports READY.
3. Enter the mouse DPI and select a polling-rate label if known.
4. Optionally select a Raw Accel settings.json snapshot.
5. Bring the target game to the foreground.
6. Press RECORD, then return to the game.
7. Press STOP to finalize the session.

Sessions are written to data/sessions/<timestamp>_<session-id>/ and include session.json, telemetry.jsonl, and summary.json.

## Development and tests

    py -3.11 -m venv .venv
    .venv\Scripts\Activate.ps1
    pip install -e .
    pip install pytest
    pytest -q

See docs/ARCHITECTURE.md and docs/DATA_DICTIONARY.md.

## Releases

A GitHub Actions workflow creates a GitHub Release and attaches a source ZIP whenever a version tag matching v* is pushed.

To publish the first release after pushing the repository:

    git tag v0.1.0
    git push origin v0.1.0

The workflow runs the test suite on Windows before publishing the release.

## Roadmap

- Device enumeration and reliable mouse identity mapping.
- Polling-rate estimation with confidence intervals.
- Version-safe active Raw Accel profile inspection.
- Controlled calibration scenarios and target-performance labels.
- Input/output correlation after a safe, documented Raw Accel telemetry interface exists.
- Adaptive Jump algorithm and optional upstream contribution.

## Privacy

All recordings are stored locally. The application does not upload data. Session files may contain application names, executable paths, process IDs, device handles, and precise mouse-movement timing. Review and anonymize data before sharing it.

## License

No license has been selected yet. All rights remain with the copyright holder until a license is added.
