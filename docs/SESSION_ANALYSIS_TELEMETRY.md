# Session Analysis Telemetry

## Purpose

ValTrainer writes one detailed analysis file for every live training session, whether or not the run qualifies for stats or personal bests. This includes ordinary drills, Free Play / Practice, standard Sens Finder and Raw Accel Sens Finder.

The new compressed JSON stream complements the existing binary .vtt files and Raw Accel .ratt.json stream. Neither existing format is replaced.

## Output folders

Files use compressed JSON (.json.gz) under the ValTrainer data directory:

| Session type | Folder |
|---|---|
| Standard Sens Finder | telemetry/sensfinder/ |
| Ordinary completed drills | telemetry/drills/ |
| Practice, Free Play, shortened or unranked runs | telemetry/practice/ |
| Raw Accel Sens Finder game-session stream | rawaccel/telemetry/ |
| Raw Accel mode-specific profile and trial stream | rawaccel/telemetry/ (.ratt.json) |

Each file name contains the UTC start time, mode key and a unique session identifier. The latest 200 .json.gz files are retained in each folder. Existing .vtt retention and Coach history are unchanged.

Every game session has a stable `SessionId`, independent from the AccelCalibrator recorder-session ID. When persistent data saving is enabled, ValTrainer emits small loopback UDP start, heartbeat (every two seconds), and end beacons. AccelCalibrator records the paired ID in `paired_game_sessions.json`; see [Session linking and clock synchronization](SESSION_LINKING_AND_CLOCK_SYNC.md).

On Windows the data directory is normally %APPDATA%/ValTrainer. In developer mode, persistent writes remain disabled unless the existing --data-dir and --write-data options are enabled.

## Per-frame data

Every live GameSession frame is sampled, including modes which opt out of standard .vtt history. Each frame contains:

- Session-relative time, simulation delta, wall-clock frame interval and observed FPS.
- Godot-applied X/Y mouse delta, magnitude and magnitude per second.
- Current sensitivity and any trial sensitivity override.
- View yaw / pitch, focus ID, target-relative yaw / pitch, target radius, target error and whether the crosshair is inside that angular target radius.
- Player ground speed, firing / ADS / crouch / alive / grounded flags, movement speed scale and engine time scale.

AppliedDx and AppliedDy are collected from Godot InputEventMouseMotion.ScreenRelative. They may already have been transformed by Raw Accel or another system driver. They are not raw USB/HID counts and must not be interpreted as physical hand movement.

Every frame also has a QPC timestamp in both raw Stopwatch ticks and nanoseconds, with the QPC frequency recorded in the session header. The `AppliedInputEvents` stream records each captured mouse-motion event at the point where `View.Look` applies it, including its own QPC timestamp, frame index, sensitivity, zoom multiplier, and resulting view yaw/pitch. The stream has a one-million-event safety cap; `DroppedAppliedInputEvents` reports any samples beyond that cap. A capped or incomplete stream must not be treated as lossless.

## Events, shots and results

The event stream includes the mode's existing gameplay events and additional Sens Finder boundaries. It records stage and block starts, tested sensitivity values, target spawn IDs, Flick / Micro spawn and result data, onset and movement timing, misses, micro corrections, overshoots, tracking starts, stage statistics and the final recommendation / confidence.

Ordinary gun drills include the shot stream: shot time, direction, hit zone, target identity, target-relative error, radius, movement speed and accuracy state.

The final result includes score, attempts, hits, kills, deaths, accuracy, Practice / real-run classification, exit status and the mode's result lines.

## Session lifecycle

- Completed normal drills are saved when their results are computed.
- Free Play saves one file per completed practice cycle before its automatic restart.
- Runs which leave the scene before completion are saved synchronously as abandoned or interrupted, when persistent data writes are enabled.
- Preview demos are not saved.
- The standard .vtt and Raw Accel .ratt.json streams remain separate and continue to be written under their existing rules.

## Sens Finder event joining

For ordinary Sens Finder, frame samples can be joined to Flick / Micro trials by FocusId and timestamps. sens_set and sens_block_start identify the selected candidate, while sens_stage_start, sens_stage_candidates and sens_stage_result identify each search comparison. Tracking windows remain represented by per-frame target-relative and on-target samples.

Raw Accel Sens Finder retains detailed trial / block / stage records in .ratt.json; this common session stream adds full game-loop frame coverage and session lifecycle context.

## Interpretation notes

- DPI and polling rate are user-configured settings, not hardware-probed values.
- The game-applied mouse stream is not a trusted physical-hand channel.
- Target-relative angles and hit state are generated by ValTrainer's own simulation.
- Frame interval uses the Godot process interval; simulation delta is separately stored and is clamped by the game loop.
- QPC timestamps are comparable to AccelCalibrator only when both session manifests declare `windows_qpc` and the same frequency. The paired-session beacon reports this check; matching units or similar-looking nanosecond numbers alone are not enough.
- The Raw Accel profile label and Base Sens included in the beacon are user-selected/configured metadata, not proof of which profile is active in the driver. AccelCalibrator separately stores hashes of its settings file and normalized profile snapshot.
- UDP start/end/heartbeat beacons are best-effort. A missing beacon does not mean the gameplay session or its local telemetry file is missing; the two session files can still be matched manually by the session ID if the ID is available.
