# Architecture Notes — v0.3

## Principles

1. AccelCalibrator is a standalone user-mode Windows application. It does not alter the mouse stream, inject code into a game, or read game memory.
2. Physical hand input and post-driver output are separate telemetry channels. Ordinary Raw Input is not silently labeled as physical hand movement.
3. Raw Accel's setExtraInfo path is used only after checking the selected settings snapshot, matching the Raw Input device path, driver availability, and explicit user confirmation that the setting was applied.
4. The Raw Input callback performs bounded decoding/numeric work only. JSON serialization, compression, disk writes, and full-session analysis happen outside the callback.
5. Raw packet telemetry is losslessly compressed. Analysis streams the file in bounded memory rather than loading a full hour-long session into RAM.
6. Raw Input registration is session-scoped: validate at startup, unregister while idle, register on RECORD, and unregister immediately on STOP. The native event filter also skips all WM_INPUT decoding outside active recording.
7. The live UI retains only a 10,000-sample ring buffer; lossless full-session data is written to disk by a bounded 16,384-item background queue. Gzip uses fast compression level 1 to reduce writer CPU cost; queue overflow is counted and invalidates data-quality verification.
8. Foreground PID polling runs only during a recording, at 50 ms intervals.
9. Movement-only diagnostics never claim to measure aim quality. Target-relative metrics require timestamped environment/game events.
10. Raw Accel remains an external dependency. The project does not patch the upstream driver.
11. A loopback-only UDP environment bridge accepts validated, timestamped target/crosshair/trial events only while recording. Event I/O uses the bounded background writer and is reported independently from raw mouse packet drops.
12. Movement analysis reports X and Y independently for each trusted telemetry channel; a single vector reversal count is not used as a substitute for horizontal/vertical reversals.

## Data flow

    Windows Raw Input (WM_INPUT)
            |
            +--> lLastX / lLastY ----------------------> post-driver output
            |
            +--> ulExtraInformation
                      |
                      v
              signed-16-bit X/Y decode
                      |
              settings/device/driver checks
                      |
              explicit user confirmation
                      |
                      v
              physical hand input (trusted only)
                      |
                      +---------------------+
                                            |
                                            v
                             SessionRecorder.add_raw_motion()
                                            |
                                  bounded queue / ring buffer
                                            |
                             background lossless JSONL writer
                                            |
                             telemetry.jsonl.gz + aggregates
                                            |
                              streaming MovementAnalyzer
                                            |
                    +-----------------------+--------------------+
                    |                                            |
            movement_analysis.json                         summary.json
            movement-only diagnostics                   hand pad heatmap
            and data-quality status                     and movement stats

    Local test/companion process
               |
       UDP 127.0.0.1:47631
               |
       EnvironmentEventBridge
               |
       schema validation + timestamps
               |
       SessionRecorder.add_environment_event()
               |
       bounded background writer
               |
       environment_events.jsonl
               |
       compact Analysis Bundle

## Raw Accel ExtraInformation contract

The upstream Raw Accel driver optionally writes the original LastX / LastY values into MOUSE_INPUT_DATA.ExtraInformation as two signed 16-bit values before it modifies the mouse packet. The application decodes the low word as X and the high word as Y with signed extension.

The setting is available at default-device and per-device configuration levels. Raw Accel starts with the default-device configuration and overrides it only when a matching device ID is found. AccelCalibrator therefore:
- Reads setExtraInfo from the user's selected settings.json snapshot.
- Matches the Raw Input device interface path against Raw Accel's BusQueryDeviceID hardware identifier; the interface path and bus ID are different strings.
- Uses the default configuration only when a device path is available and no per-device hardware ID matches.
- Refuses to trust physical input when the Raw Input device interface path is unavailable.
- Requires a user confirmation checkbox after the user has applied the setting in Raw Accel.
- Records candidate raw ExtraInformation values separately but does not count them as physical input unless all trust conditions pass.

The settings file is only a snapshot. The application cannot prove that the driver has reloaded the selected configuration; user confirmation is an explicit per-session attestation, not cryptographic/runtime verification. A user must reconfirm after each new recording starts. Raw Accel stores each original axis in a signed 16-bit field, so values outside that range are truncated by the upstream interface.

## Timing and analysis

Windows Raw Input packet timestamps use the local monotonic performance counter when AccelCalibrator receives the message. Velocity, acceleration, jerk, direction changes, and the low-pass high-frequency velocity residual are derived from those arrival timestamps. They do not necessarily reproduce Raw Accel's internal polling/timebase or speed processor.

The analyzer reads telemetry.jsonl.gz sequentially. The first movement sample and the first sample after a long inter-event gap are retained for path totals but excluded from time-derived speed, acceleration, jerk and velocity-residual metrics. A lightweight 50 ms foreground-PID sampler tags each received mouse packet; the report summarizes process sample counts and focus switches so game sessions can later exclude desktop/application focus periods. This is an approximate focus tag with up to one timer interval of attribution uncertainty, not a per-packet synchronous OS query. It produces:
- Separate physical_hand_input and post_accel_output summaries.
- Sample coverage and integrity checks.
- Speed-band empirical output/input path ratios, clearly labeled as packet-path observations rather than instantaneous sensitivity.
- Path efficiency, direction reversals, and a low-pass velocity-residual proxy for each channel.
- Foreground process sample distribution and observed focus switches for later game-event correlation.
- Explicit aim_performance.available = false and a reason until target/crosshair/hit event telemetry exists.
- An empty recommendation set until task outcomes can be measured.

The analyzer uses fixed-size histograms for speed percentiles and bounded state for motion statistics. The raw stream is the source of truth for later re-analysis.

## Mousepad coordinates

When physical input is trusted and pad dimensions/start coordinates are supplied, only the physical-input channel moves the reconstructed hand position and accumulates the mousepad heatmap. Output deltas never contaminate the hand-position map. If verified physical input is unavailable, the app marks the mousepad analysis unavailable rather than mapping post-acceleration output as hand travel.

The grid measures path-distance density. It does not measure stationary dwell time, ergonomics, target position, or cm/360.

## Game / environment boundary

The project still does not implement an Aim Lab or FFA adapter. A generic local UDP receiver is now available while recording, but it only stores events explicitly sent by a separate local test environment or companion process. It cannot infer target distance, target velocity, crosshair position, overshoot, undershoot, endpoint error, hit rate, tracking error, lag, time-on-target, or recoil control from mouse deltas alone.

A supported sender should provide:
- Trial/session/profile/condition identifiers and a documented monotonic clock.
- Target identity, position, radius/shape, velocity and spawn/despawn times.
- Crosshair or view-angle position at corresponding timestamps.
- Fire/click and hit/miss outcomes.
- Coordinate-space declarations, viewport dimensions, and known world/screen transforms.

The receiver validates event shape and records source/receive timestamps, but it cannot verify that coordinates match the rendered scene or that a clock transform is correct. The full contract is documented in docs/ENVIRONMENT_EVENT_PROTOCOL.md. AimPerformanceAnalyzer should only pair mouse motion with target/crosshair streams after a controlled timing/coordinate validation test. No game-memory reading or injection should be added as a shortcut.

## Module boundaries

- windows_capture.py: WM_INPUT capture, device interface path and Raw Input fields.
- input_channels.py: signed ExtraInformation decode and device-setting trust resolution.
- system_probe.py: foreground process, Raw Accel control-device status, read-only settings snapshot.
- telemetry.py: session lifecycle, dual-channel samples, queue, aggregates and summaries.
- motion_analysis.py: bounded-memory movement-only analysis with separate X/Y metrics for physical-input and post-driver channels.
- environment_bridge.py: loopback-only UDP ingestion, event schema validation, and source/receive timestamp capture.
- mousepad_analysis.py: physical hand path heatmap and X/Y movement ranges.
- session_export.py: compact, privacy-conscious analysis bundle including the low-volume environment event stream.
- Session files live in %LOCALAPPDATA%\\larnzs\\AccelCalibrator\\sessions on Windows, outside the replaceable app bundle.
- Future: GameTelemetryAdapter, AimPerformanceAnalyzer, and ProfileOptimizer, implemented only when a supported environment event contract exists.
