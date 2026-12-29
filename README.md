# AccelCalibrator

A standalone Windows desktop recorder for mouse telemetry and calibration research supporting Raw Accel / Adaptive Jump development.

**Current version:** 0.4.0  
**Status:** MVP — Windows runtime validation required

## Features

- Windows Raw Input capture with separate post-driver output and optional Raw Accel original-input telemetry via setExtraInfo.
- Foreground application and process detection.
- Raw Accel control-device detection and driver version query.
- Automatic Raw Accel settings.json discovery (with manual Browse and RAWACCEL_SETTINGS_PATH fallback).
- Read-only Raw Accel 1.7 settings parser and Current Settings panel with independent X/Y curve details, Whole vs By Component mode, Domain/Range, output ratios, and advanced curve parameters.
- Compact Raw Accel configuration snapshot stored in session.json at Record start.
- Configurable floating telemetry HUD with Compact / Normal / Detailed layouts, opacity, and screen-corner placement.
- Session duration, sample and dropped-sample counters, and one-click access to the current or last session folder.
- Four live charts: velocity, acceleration, raw X/Y deltas, and velocity distribution; charts can be hidden when not needed.
- Session metadata, losslessly compressed dual-channel telemetry, 50 ms foreground-process tagging during recording, compact motion aggregates, a movement-analysis report, and summary export.
- Windows QPC clock metadata and per-session SHA-256 fingerprints for both the selected Raw Accel settings file and normalized profile snapshot.
- ValTrainer session pairing through loopback start / heartbeat / end beacons, with a shared game-session ID and exact QPC frequency validation.
- Compact paired_game_sessions.json manifest with link completeness, clock comparability, and observed local UDP transport-delay percentiles.
- Session folders are stored under the user's Local AppData directory, outside the replaceable PyInstaller application bundle, so recordings persist across app updates.
- Jump-only calibration plan for measuring short / medium / long desktop pointer-control tasks and repeatability.
- Background telemetry writer so file I/O does not run in the Raw Input callback; the live UI uses a bounded 10,000-sample ring buffer and a bounded 16,384-item writer queue.
- Session-scoped Raw Input registration: the app unregisters while idle and only processes WM_INPUT during an active recording.
- 50 ms foreground-process PID tagging so later game-session analysis can separate game focus from desktop / app focus.
- Original-input-derived physical hand-travel estimates in centimeters and millimeters when Raw Accel setExtraInfo is configured and confirmed, with path length separated from net displacement; post-driver output travel is reported independently.
- Persistent mousepad width / height settings and a user-defined starting position to anchor relative Raw Input movement to physical pad coordinates.
- Mousepad movement heatmap weighted by physical path distance, plus the densest movement area and shortest X/Y ranges containing 80% of mapped movement.
- Raw Accel X/Y calculator and in-app guide for Jump curves: independently models horizontal, vertical, and vector inputs, Whole vs By Component, Domain / Range anisotropy, Y/X Ratio, directional output ratios, and high-speed sensitivity plateaus.
- Synchronous sensitivity range calculator: enter only the desired minimum and maximum sensitivity; the app calculates Base Sensitivity and Motivity. Sync Speed, Gamma, Smooth, Domain and Gain/Velocity remain separate Human Feel settings.
- Time-window movement distributions at 50, 100, 250, and 500 ms, sampled every 50 ms; distance bands describe windowed travel, not individual hand gestures.
- Separate per-axis X/Y movement analysis for signed travel, positive/negative packets, direction reversals, absolute speed percentiles, acceleration RMS, and jerk, independently for trusted physical input and post-driver output.
- Loopback-only UDP environment event bridge on 127.0.0.1:47631 while recording, accepting timestamped trial, target, crosshair, shot, hit, miss, and ValTrainer game-session lifecycle events.
- Compact Analysis Bundle export containing session metadata, movement analysis, summary statistics, motion aggregates, timestamped environment events, and paired ValTrainer session manifest while excluding the high-volume compressed raw packet stream.

## Important limitations

- The recorder does not inject into games, read game memory, capture screenshots, keyboard input, or mouse buttons. The UDP event bridge is loopback-only; it accepts explicit target/crosshair events and ValTrainer session-link beacons, but it is not an Aim Lab or CS2 adapter and does not discover target/crosshair coordinates by itself.
- A responding Raw Accel control device proves only that the control endpoint answered a version query. It does not prove that acceleration is enabled or which profile is assigned to a device.
- The Current Settings panel reads the discovered or selected settings.json file. It is a read-only file snapshot; it does not prove which profile or per-device configuration is currently active in the driver.
- Original hand input is not assumed from ordinary Raw Input. It is trusted only when Raw Accel setExtraInfo is present and enabled for the matching device, applied in the driver, and explicitly confirmed in AccelCalibrator. In Raw Accel 1.7.0 the optional setExtraInfo field is omitted from settings.json when false. If the Raw Accel UI does not expose a way to enable it and no matching true value exists in settings.json, leave confirmation off: the session will be output-only and cannot produce a physical hand path or pad heatmap. Raw Input X/Y are stored separately as post-driver output.
- Hardware DPI and polling rate are user-entered labels, not automatically verified measurements.
- Physical hand-distance estimates use the original X/Y deltas packed into Raw Accel ExtraInformation as signed 16-bit values, converted using the user-entered hardware DPI. Accuracy depends on the DPI and the Raw Accel/device configuration. The upstream ExtraInformation representation can truncate values outside the signed 16-bit range.
- Mousepad coordinates are reconstructed by integrating relative movement from a user-entered start position. The heatmap represents path-distance density while the mouse is moving, not stationary dwell time; an inaccurate start point shifts the map's absolute placement.
- Mousepad movement ranges are not `cm/360`. A reliable cm/360 value also requires a known game / sensitivity and a validated relationship between mouse input and in-game angular output.
- The X/Y calculator evaluates Raw Accel's Jump curve for horizontal, vertical, and vector inputs. It does not simulate time-based EMA smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization. Other acceleration styles are reported as unsupported rather than approximated.
- Total path length is the sum of movement segments; net displacement is the straight-line distance from the start to the end of the session. They are intentionally reported separately.
- Movement distance bands are calculated from overlapping rolling time windows. Their counts are window observations, not independent gestures or a model of hand anatomy or comfort.
- The overlay is a standard topmost window. Some exclusive-fullscreen games may cover it; borderless mode is recommended for initial validation.
- Velocity, acceleration, and jerk are estimates derived from Raw Input packet arrival timestamps, not the driver's exact internal speed processor timebase. The first packet and first packet after a long idle gap remain in path totals but are excluded from timing-derived metrics.
- The movement-only high-frequency velocity residual is a low-pass residual proxy. It is not crosshair jitter, target-relative error, or a direct measure of aim quality.
- Overshoot, undershoot, endpoint error, hit rate, tracking error/lag, time-on-target, and recoil-control quality are deliberately unavailable until a supported environment sender supplies target/crosshair/fire/hit events and a validated coordinate transform. ValTrainer supplies its own camera-applied mouse events and simulation outcomes in its local session file; the two files are paired by game_session_id and are clock-comparable only when both declare the same Windows QPC frequency. No Aim Lab-specific or CS2-specific event adapter is included. The analyzer does not invent missing metrics or recommend an optimal profile from hand motion alone.
- QPC pairing beacons are best-effort loopback UDP. Matching QPC domains/frequencies makes timestamps comparable, but does not make the Raw Input, Godot dispatch and camera-application paths simultaneous. Transport-delay percentiles are diagnostic only, not timestamp corrections. Raw Accel settings/profile fingerprints and labels are snapshots, not proof of the active kernel-driver profile.

## Download the Windows package

**Latest build:** [Download AccelCalibrator for Windows x64](https://github.com/larnzs/AccelCalibrator/releases/download/continuous/AccelCalibrator-windows-x64.zip)

Every successful push to the `main` branch runs the Windows test suite, builds a standalone application, and updates the rolling GitHub Release named **Latest Windows package**. The download URL stays the same; the ZIP is replaced with the newest successful build.

The ZIP contains the application folder. Extract it, then run `AccelCalibrator.exe`. Python does not need to be installed on the test computer. Windows may show a SmartScreen warning because this MVP package is not code-signed.

Each workflow run also stores a commit-specific ZIP artifact in GitHub Actions for 30 days. Use that when you need to compare or retrieve a particular build.

The rolling package is a testing build, not a versioned stable release. Updating `VERSION` on `main` (together with the matching version in `pyproject.toml`) publishes a versioned GitHub Release containing both the Windows x64 application ZIP and a source ZIP. Pushing a matching `v*` tag does the same.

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
6. Check the Raw Accel settings snapshot. If the matching device (or default device) contains setExtraInfo=true and you have applied that configuration, you may confirm it in AccelCalibrator. Raw Accel 1.7.0 omits this field when disabled. If your Raw Accel UI does not expose this setting or the JSON contains no true value, leave confirmation off; the app will correctly record output-only data rather than pretending it knows physical hand movement.
7. Bring the application you want to monitor to the foreground.
8. Press RECORD, then return to the application.
9. Press STOP to finalize the dual-channel movement analysis and, when verified physical input is available, calculate the mousepad ranges / heatmap.

For a ValTrainer comparison, leave RECORD running, launch the desired ValTrainer drill or Sens Finder, complete the game session, then press STOP in AccelCalibrator. ValTrainer automatically emits small loopback session beacons; no plugin, game-memory access, USBPcap, or manual ID entry is required.

Sessions are written to data/sessions/<timestamp>_<session-id>/ and include:
- session.json
- telemetry.jsonl.gz — all raw packet records, compressed with gzip without dropping fields.
- motion_aggregates.jsonl — one record every 50 ms when recent movement exists, with 50/100/250/500 ms rolling-window metrics.
- summary.json — session totals, data-quality status, dual-channel movement summary, windowed distance histograms, and optional mousepad heatmap/ranges.
- movement_analysis.json — movement-only diagnostics, separate X/Y metrics, Raw Accel axis-configuration snapshot, and explicit target-relative aim limitations.
- environment_events.jsonl — timestamped target/crosshair/trial events and ValTrainer link beacons accepted through the loopback UDP bridge.
- paired_game_sessions.json — ValTrainer session IDs, session lifecycle and QPC comparability / transport-delay diagnostics.

Use **Export Analysis Bundle** to create a compact ZIP with session.json, summary.json, movement_analysis.json, motion_aggregates.jsonl, environment_events.jsonl, and paired_game_sessions.json. The high-volume telemetry.jsonl.gz is excluded by design. The compressed raw stream remains available separately when detailed inspection is needed. Pair a ValTrainer .json.gz file by the game_session_id recorded in paired_game_sessions.json; see docs/SESSION_LINKING_AND_CLOCK_SYNC.md.

## Development and tests

    py -3.11 -m venv .venv
    .venv\Scripts\Activate.ps1
    pip install -e .
    pip install pytest
    pytest -q

See docs/ARCHITECTURE.md, docs/DATA_DICTIONARY.md, docs/CALIBRATION_PLAN.md, docs/ENVIRONMENT_EVENT_PROTOCOL.md, and docs/SESSION_LINKING_AND_CLOCK_SYNC.md.

## Roadmap

- Device enumeration and reliable mouse identity mapping.
- Polling-rate estimation with confidence intervals.
- Version-safe active Raw Accel profile inspection.
- A small reference sender and then a supported Aim Lab / dedicated test-environment adapter for target and crosshair events.
- Controlled short / medium / long trials with synchronized pointer/crosshair position, target motion, and outcome labels.
- Coordinate transforms and timing validation between the environment event clock and mouse telemetry clock.
- Offline per-range comparison and explainable Jump parameter recommendations.
- Evaluate richer curve models only if measured results show that Jump cannot meet the pointer-control requirements.

## Privacy

All recordings are stored locally. The application does not upload data. Session files may contain application names, executable paths, process IDs, device handles, hardware/device interface identifiers (which can include device-specific identifiers), and precise mouse-movement timing. Review and anonymize data before sharing it.

## License

No license has been selected yet. All rights remain with the copyright holder until a license is added.
