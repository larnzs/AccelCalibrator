# Data Dictionary — v0.6

## Session folder location

On Windows, session data is written to %LOCALAPPDATA%\\larnzs\\AccelCalibrator\\sessions. This is intentionally outside the PyInstaller distribution folder so replacing/updating the application does not replace previous recordings. On non-Windows development environments, the fallback is data/sessions under the application root.

## session.json

One immutable metadata snapshot for the recording.

| Field | Meaning |
|---|---|
| session_id | UUID for one recording session |
| started_at_utc | Session start timestamp in UTC |
| application_name, executable, process_id | Foreground application at recording start |
| mouse_dpi | User-entered hardware DPI; not automatically verified |
| polling_rate_hz | User-selected polling-rate label; not automatically verified |
| rawaccel_driver_detected, rawaccel_driver_version | Whether the Raw Accel control endpoint responded and its reported version |
| rawaccel_config_path | Selected/discovered settings file path |
| rawaccel_config_snapshot | Read-only normalized profile/device settings snapshot, not proof of in-memory driver state |
| rawaccel_extra_info_user_confirmed | User attestation that setExtraInfo was enabled/applied before recording |
| mousepad_width_cm, mousepad_height_cm | User-entered physical pad dimensions |
| mousepad_start_x_cm, mousepad_start_y_cm | User-entered initial mouse position from the left/top edges |

## telemetry.jsonl.gz

Losslessly compressed JSON Lines, one record per received relative mouse movement packet. Read it with Python's gzip.open(path, "rt", encoding="utf-8").

| Field | Unit | Meaning |
|---|---|---|
| timestamp_ns | ns | Local monotonic timestamp at application receipt |
| device_handle | identifier | Session-local Windows Raw Input handle |
| device_path | string | Raw Input device interface path, when Windows returns it |
| foreground_process_id | PID | Foreground window owner PID, sampled by a 50 ms lightweight timer and attached to received mouse packets |
| elapsed_s, dt_ms | s, ms | Session elapsed time and inter-event/fallback interval used for live display |
| timing_valid | boolean | False for the first movement sample and the first sample after a long event gap; those deltas remain in path totals but are excluded from speed, acceleration, jerk and movement-variation statistics |
| dx, dy | counts | Backward-compatible aliases for post-driver output |
| output_dx, output_dy | counts | X/Y values delivered in the Raw Input packet after the driver/filter path |
| physical_dx, physical_dy | counts | Original signed-16-bit X/Y decoded from Raw Accel ExtraInformation, only when trusted; otherwise null |
| candidate_physical_dx, candidate_physical_dy | counts | Decoded candidate values, retained for diagnostics but not trusted as physical input |
| rawaccel_extra_information | uint32 | Original 32-bit ExtraInformation field, when non-null |
| physical_input_source | string | Whether the physical channel passed device/config/confirmation checks |
| speed_counts_ms, acceleration_counts_ms2, jerk_counts_ms3 | counts-based | Post-driver output channel estimates |
| input_speed_counts_ms, input_acceleration_counts_ms2, input_jerk_counts_ms3 | counts-based | Physical-input estimates; null if physical input is not trusted |
| angle_deg, direction_change_deg | degrees | Post-driver output direction and change |
| input_angle_deg, input_direction_change_deg | degrees | Physical-input direction and change |
| speed_cm_s, input_speed_cm_s | cm/s | Estimated physical speed from input counts and entered DPI; null if unavailable |
| step_distance_cm, physical_step_distance_cm | cm | Physical step distance; null when not verified |
| output_step_distance_counts | counts | Post-driver output path length for this sample |
| mousepad_x_cm, mousepad_y_cm | cm | Reconstructed physical hand position after the sample, only with trusted input and configured pad |

Raw Accel's upstream setExtraInfo implementation packs original LastX into the low signed 16-bit word and original LastY into the high signed 16-bit word of ExtraInformation. Values outside the signed-16-bit range are truncated. AccelCalibrator only treats decoded values as hand input when the Raw Input device interface path is available, its BusQueryDeviceID matches the per-device mapping (or the default-device configuration applies), the control device responds, and the user explicitly reconfirms for that recording that the setting was applied.

The configured DPI is a user-provided value. Distance and speed values remain estimates, not an independent physical measurement. Foreground PID tagging uses a lightweight 50 ms poll, so focus attribution may lag an actual focus switch by up to approximately one timer interval.

## motion_aggregates.jsonl

One aggregate record every 50 ms while recent movement is present. Each record contains 50/100/250/500 ms windows. Each window keeps two separate sections:

- physical_input: only trusted original X/Y samples; includes path length, net displacement, speed, acceleration and direction change.
- post_accel_output: post-driver X/Y samples; includes output path, net displacement, speed, acceleration and direction change.

These are overlapping rolling windows, not independent gestures.

## movement_analysis.json

A streaming, bounded-memory analysis of the raw compressed packet stream.

| Section | Meaning |
|---|---|
| data_quality | Total packets, physical-channel coverage, expected sample-count check and trust status |
| foreground_context | Sample counts by foreground PID and observed focus switches, allowing future game telemetry to exclude app/desktop focus periods |
| physical_hand_input | Physical hand-path, displacement, speed percentiles, acceleration, jerk, direction changes, reversals, path efficiency, high-frequency velocity residual proxy, and nested X/Y axis_metrics; null if no trusted channel exists |
| post_accel_output | Corresponding metrics for the post-driver output stream, including independent X/Y axis_metrics |
| rawaccel_axis_configuration | Selected Raw Accel settings.json snapshot: X/Y curve parameters, Whole vs By Component mode, and Y/X output scaling; explicitly not proof of in-memory driver state |
| observed_acceleration_response | Empirical output/input packet-path ratios overall, per-axis and by physical input-speed band; not instantaneous sensitivity |
| movement_only_diagnostics | Explicit movement variation and reversal metrics; aim quality is marked not measured |
| aim_performance | Currently unavailable; requires target/crosshair/fire/hit event telemetry |
| optimization | No automatic profile recommendations until task outcome measurements exist |
| limitations | Data and measurement caveats |

Speed/acceleration statistics use only timing_valid samples. The first movement packet and the first packet after a long idle/event gap still contribute to distance and mousepad path, but not to time-derived metrics.

Each channel's axis_metrics contains independent X and Y signed travel, positive/negative/zero sample counts, timed sample count, direction reversal count, absolute-speed mean/p95/maximum, acceleration RMS/maximum, and jerk RMS/maximum. Reversals are counted only across timing-valid intervals; zero-delta packets do not reset the last nonzero sign, and invalid timing gaps reset reversal/derivative continuity.

The rawaccel_axis_configuration section distinguishes the vertical acceleration curve from final Y output scaling. In By Component mode a Y mode of noaccel disables the independent vertical curve, but Y/X output ratio may still scale Y. In Whole mode the X curve is shared and the vertical curve is not applied independently. This is derived from the selected settings-file snapshot only.

The high-frequency velocity residual is a low-pass residual proxy. It is not target-relative crosshair jitter, aim error, or proof that one acceleration profile is better. If more than one physical mouse device contributes trusted input, the report flags the mix; paths are not silently treated as one single-device trace. The foreground_context section reports sample counts by foreground PID and observed focus switches so later game telemetry can be correlated and non-game focus periods can be excluded. PID attribution is sampled every 50 ms, so a focus change can be assigned within approximately one timer interval.

## environment_events.jsonl

One normalized JSON object per accepted event received by the loopback-only UDP bridge. The listener binds to 127.0.0.1:47631 only while recording and accepts schema version 1 events for trials, target spawn/update/despawn, crosshair position, shot, hit, and miss.

Each row contains event type, trial/target identity, coordinate space, optional target/crosshair positions and velocity, source and receiver monotonic timestamps, clock-source label, session elapsed time, session ID, and a session-local sequence. The bridge validates finite numeric values, required identifiers and coordinates, coordinate-space labels, normalized-screen bounds, and payload size. It does not verify that a sender's target/crosshair data matches the actual rendered environment.

A sender on the same host should use time.perf_counter_ns() so events share the local monotonic clock with Raw Input. If no source timestamp is supplied, the receiver timestamp is used and includes UDP/scheduling delay. See docs/ENVIRONMENT_EVENT_PROTOCOL.md for the full schema and sample sender. The current build has no automatic Aim Lab/CS2 event adapter; this file stays empty unless a local sender publishes events.

## summary.json

Contains session counts, dropped packet/aggregate/environment-event counts, mousepad usage when verified physical input is available, physical hand movement totals, post-driver output movement totals, bridge endpoint/state metadata, embedded movement-analysis results and the names of separate report files.

Mousepad heatmap and Most Frequent X/Y ranges use only trusted physical-input deltas. If physical input cannot be verified, the app marks the mousepad usage result unavailable rather than drawing a hand heatmap from post-acceleration output.

## End-to-end performance and model reports

The end-to-end session entries under movement_analysis.json / end_to_end_input_analysis / sessions may include:

- performance_evaluation: per-target-focus angular error, normalized tracking error, acquisition and settling, overshoot / undershoot proxies, per-axis applied-input direction reversals, shot hit rate and per-angular-range summaries.
- empirical_response_shape: 10 ms original-input / post-driver path-gain windows grouped into observed-speed quantiles; available only with user-confirmed Original Input, timed samples and a single physical mouse device.
- model_sufficiency_decision: conservative outcome-coverage gate and descriptive model-family comparison (constant, two-regime Jump-like, smooth log-speed trend). This is an experiment-selection aid, not a profile recommendation.

Angular short / medium / long groups use initial target angular offset, not physical mouse travel or target world distance. Speed values use Raw Input interarrival estimates and are not calibrated physical IPS. The report never changes Raw Accel settings or proves the active in-memory driver profile.

## Compact Analysis Bundle

The Export Analysis Bundle ZIP contains session.json, summary.json, movement_analysis.json, motion_aggregates.jsonl, environment_events.jsonl when present, and analysis_manifest.json. It excludes telemetry.jsonl.gz because the full packet stream can be much larger; the original session folder retains it for detailed re-analysis.
