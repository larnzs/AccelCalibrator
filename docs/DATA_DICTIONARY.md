# Data Dictionary — v0.2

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

## \`telemetry.jsonl\`

One row per relative mouse movement packet.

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

Physical distance uses \`hypot(dx, dy) / DPI × 2.54\`. Values are estimates because hardware DPI is manually entered and may differ from measured CPI. Raw Input is captured before Raw Accel's output transformation, so these values estimate physical mouse travel rather than post-driver pointer travel.

The speed, acceleration, and jerk values are estimates based on message arrival timing. They are useful for initial research but are not guaranteed to equal the driver's internal input-speed calculation.

## \`summary.json\`

| Field | Meaning |
|---|---|
| \`session_id\` | UUID for one recording session |
| \`ended_at_utc\` | Session stop timestamp in UTC |
| \`sample_count\` | Total packets received by the recorder |
| \`dropped_samples\` | Packets skipped if the bounded writer queue filled |
| \`telemetry_file\` | Raw telemetry filename |
| \`mouse_physical_movement.dpi\` | DPI used for physical-distance estimates |
| \`mouse_physical_movement.total_path_distance_cm\` | Sum of all packet movement lengths in centimetres |
| \`mouse_physical_movement.total_path_distance_mm\` | Same path length in millimetres |
| \`mouse_physical_movement.net_displacement_cm\` | Straight-line displacement from summed X/Y counts |
| \`mouse_physical_movement.net_displacement_mm\` | Same net displacement in millimetres |
| \`mouse_physical_movement.movement_burst_histogram\` | Count of movement bursts in each physical-length range |
| \`mouse_physical_movement.dominant_movement_range_cm\` | Range containing the largest number of movement bursts |

A movement burst ends when the next nonzero mouse packet arrives more than 120 ms after the previous packet. The histogram describes observed pointer-device movement lengths; it is not a measurement of hand anatomy, comfort, or task success.

## Compact analysis bundle

The **Export Analysis Bundle** ZIP contains \`session.json\`, \`summary.json\`, and \`analysis_manifest.json\`. It intentionally excludes \`telemetry.jsonl\`, which can contain tens of thousands of rows. This compact bundle is suitable for sharing high-level session metadata and physical-movement aggregates.
