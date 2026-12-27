# AccelCalibrator

A standalone Windows desktop recorder for mouse telemetry and calibration research supporting Raw Accel / Adaptive Jump development.

**Current version:** 0.2.0  
**Status:** MVP — Windows runtime validation required

## Features

- Windows Raw Input capture for relative mouse movement.
- Foreground application and process detection.
- Raw Accel control-device detection and driver version query.
- Automatic Raw Accel settings.json discovery (with manual Browse and RAWACCEL_SETTINGS_PATH fallback).
- Read-only Current Settings panel with Basic and Advanced views for profile, horizontal/vertical Jump values, Gain, Smooth, output DPI/ratios, rotation, speed calculation, and device defaults.
- Compact Raw Accel configuration snapshot stored in session.json at Record start.
- Configurable floating telemetry HUD with Compact / Normal / Detailed layouts, opacity, and screen-corner placement.
- Session duration, sample and dropped-sample counters, and one-click access to the current or last session folder.
- Four live charts: velocity, acceleration, raw X/Y deltas, and velocity distribution; charts can be hidden when not needed.
- Session metadata, losslessly compressed raw telemetry, compact motion aggregates, and summary export.
- Jump-only calibration plan for measuring short / medium / long desktop pointer-control tasks and repeatability.
- Background telemetry writer so file I/O does not run in the Raw Input callback.
- Physical mouse travel estimates in centimeters and millimeters, with total path length separated from net displacement.
- Persistent mousepad width / height settings and a user-defined starting position to anchor relative Raw Input movement to physical pad coordinates.
- Mousepad movement heatmap weighted by physical path distance, plus the densest movement area and shortest X/Y ranges containing 80% of mapped movement.
- Raw Accel X/Y calculator and in-app guide for Jump curves: independently models horizontal and vertical profiles, Whole vs By Component, Domain / Range anisotropy, Y/X Ratio, directional output ratios, vector input, and high-speed sensitivity plateaus.
- Time-window movement distributions at 50, 100, 250, and 500 ms, sampled every 50 ms; distance bands describe windowed travel, not individual hand gestures.
- Compact Analysis Bundle export containing session metadata, summary statistics, and motion aggregates while excluding the high-volume compressed raw packet stream.

## Important limitations

- The recorder does not inject into games, read game memory, capture screenshots, keyboard input, or mouse buttons.
- A responding Raw Accel control device proves only that the control endpoint answered a version query. It does not prove that acceleration is enabled or which profile is assigned to a device.
- The Current Settings panel reads the discovered or selected settings.json file. It is a read-only file snapshot; it does not prove which profile or per-device configuration is currently active in the driver.
- Windows Raw Input captures relative movement before Raw Accel's output transformation. This MVP does not capture post-driver output.
- Hardware DPI and polling rate are user-entered labels, not automatically verified measurements.
- Physical mouse-distance estimates are derived from Raw Input counts and the entered DPI; actual accuracy depends on the accuracy of that DPI value.
- Mousepad coordinates are reconstructed by integrating relative movement from a user-entered start position. The heatmap represents path-distance density while the mouse is moving, not stationary dwell time; an inaccurate start point shifts the map's absolute placement.
- Mousepad movement ranges are not `cm/360`. A reliable cm/360 value also requires a known game / sensitivity and a validated relationship between mouse input and in-game angular output.
- The X/Y calculator evaluates Raw Accel's Jump curve for horizontal, vertical, and vector inputs. It does not simulate time-based EMA smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization. Other acceleration styles are reported as unsupported rather than approximated.
- Total path length is the sum of movement segments; net displacement is the straight-line distance from the start to the end of the session. They are intentionally reported separately.
- Movement distance bands are calculated from overlapping rolling time windows. Their counts are window observations, not independent gestures or a model of hand anatomy or comfort.
- The overlay is a standard topmost window. Some exclusive-fullscreen games may cover it; borderless mode is recommended for initial validation.
- Velocity, acceleration, and jerk are estimates derived from packet arrival times.

## Download the Windows package

**Latest build:** [Download AccelCalibrator for Windows x64](https://github.com/larnzs/AccelCalibrator/releases/download/continuous/AccelCalibrator-windows-x64.zip)

Every successful push to the `main` branch runs the Windows test suite, builds a standalone application, and updates the rolling GitHub Release named **Latest Windows package**. The download URL stays the same; the ZIP is replaced with the newest successful build.

The ZIP contains the application folder. Extract it, then run `AccelCalibrator.exe`. Python does not need to be installed on the test computer. Windows may show a SmartScreen warning because this MVP package is not code-signed.

Each workflow run also stores a commit-specific ZIP artifact in GitHub Actions for 30 days. Use that when you need to compare or retrieve a particular build.

The rolling package is a testing build, not a versioned stable release. Pushing a version tag matching `v*` continues to create a separate source-code release.

## Requirements

For running from source:
- Windows 10 or Windows 11
- Python 3.11, 64-bit recommended
- Dependencies in requirements.txt

## Run from source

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
4. Enter the physical mousepad width and height. Before pressing RECORD, place the mouse at the chosen start point and enter its approximate X/Y coordinates (measured from the left and top edges). These dimensions and the start point are remembered between launches.
5. Confirm the Current Settings panel found the expected settings.json and selected the intended file profile. If auto-discovery fails, use Browse settings.json or set RAWACCEL_SETTINGS_PATH.
6. Bring the application you want to monitor to the foreground.
7. Press RECORD, then return to the game.
8. Press STOP to finalize the session and calculate the mousepad ranges / heatmap.

Sessions are written to data/sessions/<timestamp>_<session-id>/ and include:
- session.json
- telemetry.jsonl.gz — all raw packet records, compressed with gzip without dropping fields.
- motion_aggregates.jsonl — one record every 50 ms when recent movement exists, with 50/100/250/500 ms rolling-window metrics.
- summary.json — session totals, windowed distance histograms, mousepad heatmap grid, most-frequent area, and 80% X/Y movement ranges.

Use **Export Analysis Bundle** to create a compact ZIP with session.json, summary.json, and motion_aggregates.jsonl. The high-volume telemetry.jsonl.gz is excluded by design. The compressed raw stream remains available separately when detailed inspection is needed.

## Development and tests

    py -3.11 -m venv .venv
    .venv\Scripts\Activate.ps1
    pip install -e .
    pip install pytest
    pytest -q

See docs/ARCHITECTURE.md, docs/DATA_DICTIONARY.md, and docs/CALIBRATION_PLAN.md.

## Roadmap

- Device enumeration and reliable mouse identity mapping.
- Polling-rate estimation with confidence intervals.
- Version-safe active Raw Accel profile inspection.
- Controlled short / medium / long desktop pointer-control trials and outcome labels.
- Pointer-position and mouse-input synchronization on a dedicated desktop calibration surface.
- Offline per-range comparison and explainable Jump parameter recommendations.
- Evaluate richer curve models only if measured results show that Jump cannot meet the pointer-control requirements.

## Privacy

All recordings are stored locally. The application does not upload data. Session files may contain application names, executable paths, process IDs, device handles, and precise mouse-movement timing. Review and anonymize data before sharing it.

## License

No license has been selected yet. All rights remain with the copyright holder until a license is added.
