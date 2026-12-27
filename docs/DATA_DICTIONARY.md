# Data Dictionary — v0.5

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
| physical_hand_input | Physical hand-path, displacement, speed percentiles, acceleration, jerk, direction changes, reversals, path efficiency and high-frequency velocity residual proxy; null if no trusted channel exists |
| post_accel_output | Corresponding metrics for the post-driver output stream |
| observed_acceleration_response | Empirical output/input packet-path ratios overall, per-axis and by physical input-speed band; not instantaneous sensitivity |
| movement_only_diagnostics | Explicit movement variation and reversal metrics; aim quality is marked not measured |
| aim_performance | Currently unavailable; requires target/crosshair/fire/hit event telemetry |
| optimization | No automatic profile recommendations until task outcome measurements exist |
| limitations | Data and measurement caveats |

Speed/acceleration statistics use only timing_valid samples. The first movement packet and the first packet after a long idle/event gap still contribute to distance and mousepad path, but not to time-derived metrics.

The high-frequency velocity residual is a low-pass residual proxy. It is not target-relative crosshair jitter, aim error, or proof that one acceleration profile is better. If more than one physical mouse device contributes trusted input, the report flags the mix; paths are not silently treated as one single-device trace. The foreground_context section reports sample counts by foreground PID and observed focus switches so later game telemetry can be correlated and non-game focus periods can be excluded. PID attribution is sampled every 50 ms, so a focus change can be assigned within approximately one timer interval.

## summary.json

Contains session counts, dropped packet/aggregate counts, mousepad usage when verified physical input is available, physical hand movement totals, post-driver output movement totals, embedded movement-analysis results and the names of separate report files.

Mousepad heatmap and Most Frequent X/Y ranges use only trusted physical-input deltas. If physical input cannot be verified, the app marks the mousepad usage result unavailable rather than drawing a hand heatmap from post-acceleration output.

## Compact Analysis Bundle

The Export Analysis Bundle ZIP contains session.json, summary.json, movement_analysis.json, motion_aggregates.jsonl, and analysis_manifest.json. It excludes telemetry.jsonl.gz because the full packet stream can be much larger; the original session folder retains it for detailed re-analysis.
