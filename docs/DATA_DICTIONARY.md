# Data Dictionary — v0.1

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
| \`rawaccel_config_snapshot\` | Compact snapshot of the selected profile, horizontal and vertical acceleration parameters, input-speed calculation, output DPI/ratios, rotation, angle snapping, and default device settings. This is a file snapshot, not proof of active profile/device assignment. |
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
| \`acceleration_counts_ms2\` | counts/ms² | Finite-difference change in packet speed |
| \`jerk_counts_ms3\` | counts/ms³ | Finite-difference change in estimated acceleration |
| \`angle_deg\` | degrees | Direction of the current nonzero delta |
| \`direction_change_deg\` | degrees | Absolute wrapped angle change from prior nonzero movement |

These derivatives are estimates based on message arrival timing. They are useful for initial research but are not guaranteed to equal the driver's internal input-speed calculation.

## \`summary.json\`

| Field | Meaning |
|---|---|
| \`session_id\` | UUID for the recording session |
| \`ended_at_utc\` | Session stop timestamp in UTC |
| \`sample_count\` | Total packets written to the session |
| \`dropped_samples\` | Packets skipped if the bounded writer queue filled |
| \`telemetry_file\` | Telemetry filename |
