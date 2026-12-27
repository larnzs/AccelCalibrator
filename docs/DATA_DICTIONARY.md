# Data Dictionary — v0.4

## \`session.json\`

| Field | Meaning |
|---|---|
| \`session_id\` | UUID for one recording session |
| \`started_at_utc\` | Session start timestamp in UTC |
| \`application_name\` | Foreground process name at start |
| \`executable\` | Foreground executable path, when accessible |
| \`process_id\` | Foreground process ID |
| \`mouse_dpi\` | User-entered hardware DPI (not auto-verified) |
| \`polling_rate_hz\` | User-selected polling rate (not auto-verified) |
| \`rawaccel_driver_detected\` | Whether the Raw Accel control device responded |
| \`rawaccel_driver_version\` | Version returned by the Raw Accel driver |
| \`rawaccel_config_path\` | Automatically discovered or manually selected Raw Accel \`settings.json\` path |
| \`rawaccel_config_snapshot\` | Compact snapshot of the selected settings-file profile. It is not proof of active profile/device assignment. |
| \`capture_method\` | Input capture method |
| \`notes\` | Scope and capture limitations |
| \`mousepad_width_cm\`, \`mousepad_height_cm\` | User-entered physical pad dimensions used for coordinate reconstruction |
| \`mousepad_start_x_cm\`, \`mousepad_start_y_cm\` | User-entered initial mouse position, measured from the left / top pad edges |

The selected Raw Accel profile snapshot also normalizes the anisotropy vectors to `domain_xy.x/y` and `range_xy.x/y`, Lp norm, Output DPI, Y/X Ratio and the negative-direction L/R / U/D output ratios for the X/Y calculator.

## \`telemetry.jsonl.gz\`

Losslessly compressed JSON Lines stream. One row per relative mouse movement packet. Decompress with standard gzip tools or Python's \`gzip.open(path, "rt", encoding="utf-8")\`.

| Field | Unit | Meaning |
|---|---|---|
| \`timestamp_ns\` | nanoseconds | Local monotonic timestamp when the app received the packet |
| \`device_handle\` | hex string | Session-local Windows Raw Input device handle; not a persistent device ID |
| \`elapsed_s\` | seconds | Time since Record started |
| \`dt_ms\` | milliseconds | Time since previous mouse movement packet, bounded for derivative stability |
| \`dx\`, \`dy\` | counts | Relative raw mouse movement for this packet |
| \`speed_counts_ms\` | counts/ms | Magnitude of packet delta divided by packet interval |
| \`speed_cm_s\` | cm/s | Estimated physical mouse speed from raw counts and entered DPI |
| \`step_distance_cm\` | cm | Physical path length represented by this packet |
| \`step_distance_mm\` | mm | Same packet path length in millimeters |
| \`acceleration_counts_ms2\` | counts/ms² | Finite-difference change in packet speed |
| \`jerk_counts_ms3\` | counts/ms³ | Finite-difference change in estimated acceleration |
| \`angle_deg\` | degrees | Direction of the current nonzero delta |
| \`direction_change_deg\` | degrees | Absolute wrapped angle change from prior nonzero movement |
| \`mousepad_x_cm\`, \`mousepad_y_cm\` | cm | Reconstructed mouse position after this packet, relative to the configured pad's left / top edges |

Physical distance uses \`hypot(dx, dy) / DPI × 2.54\`. Values are estimates because hardware DPI is manually entered and may differ from measured CPI. Raw Input is captured before Raw Accel's output transformation, so these values estimate physical mouse travel rather than post-driver pointer travel.

The speed, acceleration, and jerk values are estimates based on message arrival timing. They are useful for initial research but are not guaranteed to equal the driver's internal input-speed calculation.

## \`motion_aggregates.jsonl\`

One record every 50 ms while recent nonzero mouse movement exists. Each record contains the same monotonic timestamp and four rolling windows.

| Window | Meaning |
|---|---|
| \`50ms\` | Recent movement in the last 50 milliseconds |
| \`100ms\` | Recent movement in the last 100 milliseconds |
| \`250ms\` | Recent movement in the last 250 milliseconds |
| \`500ms\` | Recent movement in the last 500 milliseconds |

Each window includes sample count, summed X/Y counts, total path length, net displacement, mean and maximum physical speed, mean and maximum absolute physical acceleration, and mean direction change when available. Physical distances are rounded to two decimal places.

The distance-band histograms in \`summary.json\` count rolling-window observations. Consecutive observations overlap in time; they are not independent hand gestures. This replaces the earlier idle-gap burst histogram, which could describe an arbitrarily long continuous movement as one burst.

## \`summary.json\`

| Field | Meaning |
|---|---|
| \`session_id\` | UUID for one recording session |
| \`ended_at_utc\` | Session stop timestamp in UTC |
| \`sample_count\` | Total packets received by the recorder |
| \`dropped_samples\` | Raw packets skipped if the bounded writer queue filled |
| \`dropped_aggregate_records\` | Aggregate records skipped if the bounded writer queue filled |
| \`telemetry_file\` | Compressed raw telemetry filename |
| \`motion_aggregates_file\` | Lower-rate aggregate filename |
| \`aggregate_interval_ms\` | Requested interval between aggregate records |
| \`aggregate_windows_ms\` | Rolling-window durations represented in each aggregate |
| \`aggregate_record_count\` | Aggregate records queued by the recorder |
| \`mousepad_usage\` | Optional physical mousepad heatmap grid, mapped / off-pad path lengths, densest 80% movement area, and 80% X/Y axis intervals |
| \`mouse_physical_movement.dpi\` | DPI used for physical-distance estimates |
| \`mouse_physical_movement.total_path_distance_cm\` | Sum of all packet movement lengths in centimetres |
| \`mouse_physical_movement.total_path_distance_mm\` | Same path length in millimetres |
| \`mouse_physical_movement.net_displacement_cm\` | Straight-line displacement from summed X/Y counts |
| \`mouse_physical_movement.net_displacement_mm\` | Same net displacement in millimetres |
| \`mouse_physical_movement.window_distance_histograms\` | Per-window distributions across fixed physical distance bands |
| \`mouse_physical_movement.most_common_50ms_distance_band_cm\` | Most frequent observed travel band in 50 ms rolling windows |

The total path length and net displacement are intentionally reported separately. Both are based on Raw Input counts and user-entered DPI; neither is an independent physical measurement.

When mousepad dimensions are configured, `mousepad_usage` is also written to `summary.json`. It contains the path-distance weighted grid (`heatmap.grid_path_distance_cm`), cell dimensions, mapped / off-pad path lengths, the densest area containing 80% of mapped path distance, and the shortest independent X and Y intervals containing 80% of path distance on each axis. These are movement-path statistics, not stationary dwell time or a direct comfort / cm/360 measurement. Absolute placement depends on the user-entered starting X/Y coordinate.

## Compact analysis bundle

The **Export Analysis Bundle** ZIP contains \`session.json\`, \`summary.json\`, \`motion_aggregates.jsonl\`, and \`analysis_manifest.json\`. It intentionally excludes \`telemetry.jsonl.gz\`, the full raw packet stream, so the exported bundle remains practical to share. The raw compressed file stays in the original session folder for detailed inspection.
