# Session Linking and Clock Synchronization

## Goal

Phase 2 pairs one AccelCalibrator recording with the corresponding ValTrainer gameplay session without USBPcap. It keeps the existing channels distinct:

1. **Original input:** Raw Accel's optional setExtraInfo X/Y pair, accepted only after the existing device/configuration checks and explicit per-recording user confirmation.
2. **Post-driver output:** Windows Raw Input deltas delivered after the mouse filter / Raw Accel path.
3. **Game-applied input:** each Godot InputEventMouseMotion.ScreenRelative event at the point where ValTrainer applies it to View.Look.
4. **Game result and context:** ValTrainer's frame view angles, target-relative error, target identity, shots, hits, and mode-specific events.

The game-applied stream may already contain the Raw Accel transformation. It is not an original USB/HID report and is never relabelled as physical hand movement.

## Start a paired recording

1. Open AccelCalibrator and select the intended Raw Accel settings profile.
2. Confirm the file profile and, only when the selected mouse has setExtraInfo=true applied, enable the existing per-session original-input confirmation.
3. Press **RECORD**. The loopback event receiver starts with the recording.
4. Start one ValTrainer drill, Practice / Free Play session, or Sens Finder run.
5. Finish the ValTrainer run, then press **STOP** in AccelCalibrator.

ValTrainer sends a small game_session_start beacon, then a heartbeat about every two seconds, and a game_session_end beacon when its detailed session telemetry is finalized. If the first beacon races the listener startup, a later heartbeat can still establish the link. Beacons are sent to 127.0.0.1:47631; they contain identifiers and clock metadata, not movement samples.

## Pairing files

The AccelCalibrator recording folder contains:

- session.json: recorder-session ID, Raw Accel settings snapshot and fingerprints, QPC domain/frequency, and start timestamp.
- telemetry.jsonl.gz: losslessly compressed post-driver packet stream plus optional verified original-input values.
- environment_events.jsonl: accepted environment and game-session link events.
- paired_game_sessions.json: concise pairing manifest with the ValTrainer session ID(s), mode, lifecycle state, QPC comparability and transport-delay summary.
- summary.json and movement_analysis.json: derived movement diagnostics and integrity information.

The matching ValTrainer file is the .json.gz file in its documented telemetry folder. Its SessionId is the same game_session_id sent in the UDP beacons. The ValTrainer file includes:
- per-frame QPC ticks and nanoseconds alongside session-relative game time;
- per-event camera-applied mouse deltas, timestamp, frame index, sensitivity, zoom multiplier and resulting view angles;
- target-relative frame metrics, shots, mode events and final results;
- the user-selected Raw Accel profile label / configured Base Sens (metadata only).

Use game_session_id to pair these artifacts. Do not pair only by filename timestamps or wall-clock start time.

## Clock quality rules

Both applications use the Windows QueryPerformanceCounter clock for this integration:
- Python time.perf_counter_ns() and QueryPerformanceFrequency() in AccelCalibrator.
- .NET Stopwatch.GetTimestamp() and Stopwatch.Frequency in ValTrainer.

Each side records the clock domain and exact frequency. AccelCalibrator marks a link as same_windows_qpc only when the two domains are windows_qpc and the frequencies are identical. Otherwise, the timestamps remain preserved but the pair is marked not_comparable.

The manifest's transport_latency_ns reports the observed difference between the source beacon timestamp and its receive timestamp for matching QPC clocks. This is a diagnostic of local process scheduling / UDP delivery. It is **not** an estimated correction to apply to raw samples, and it must not be used to shift one stream until the clocks or event boundaries appear to line up.

ValTrainer frame timestamps and individual applied-input timestamps are captured at their respective recording points. The original mouse Raw Input packet timestamp is captured separately by AccelCalibrator. This makes it possible to measure timing relationships, but does not make the three event sources simultaneous: they pass through different Windows/Godot dispatch paths. Analyze lag distributions and retain their uncertainty rather than pairing solely by nearest sample index.

## Raw Accel configuration identity

At recording start AccelCalibrator stores:
- SHA-256 of the exact selected settings.json bytes;
- SHA-256 of the normalized selected-profile snapshot;
- the parsed profile snapshot itself, where available.

ValTrainer's beacon carries the selected profile label and configured Base Sens as context. These are labels/settings, not a live query of the active kernel driver's device-to-profile assignment. The report therefore explicitly keeps active_driver_profile_verified=false. A responding Raw Accel control endpoint, matching settings file, or profile name does not prove that this exact profile is active on the selected mouse.

No Raw Accel formulas, profile values, game sensitivity math, or mouse input path are changed by this integration.

## Integrity and limitations

- The UDP bridge is IPv4 loopback-only, active only during recording, and unauthenticated. Any local process can send events while it is active.
- UDP can lose or reorder beacons. The two-second heartbeat reduces the chance that a short startup race prevents pairing; missing end events are reported as incomplete rather than silently inferred.
- Game session IDs are unique for each ValTrainer run/cycle. Free Play auto-restarts therefore creates a new game session ID per saved cycle.
- The AppliedInputEvents array is bounded at one million entries per run. DroppedAppliedInputEvents exposes any cap overflow; a run with dropped events is not a complete per-event input trace.
- The game channel represents Godot's applied mouse motion, not original USB/HID counts.
- DPI and polling rate remain user-provided labels. setExtraInfo remains signed 16-bit per axis.
- USBPcap, HID report decoding, and native capture helpers are intentionally outside this phase. Hardware-level validation can be added later without changing this pairing contract.
