# Environment Event Protocol — v1 and v2

## Purpose and current scope

AccelCalibrator now exposes a small local event receiver so a controlled test environment or a companion process can provide timestamped target and crosshair observations during a mouse recording.

This is a transport contract, not an Aim Lab integration. AccelCalibrator does not read Aim Lab memory, inspect protected game state, inject input, or discover target/crosshair coordinates automatically. A sender must explicitly publish target/crosshair events. ValTrainer additionally emits version 2 session-link beacons so its own per-frame and event-level camera telemetry can be paired with a concurrent AccelCalibrator recording.

## Listener lifecycle

- Transport: UDP
- Bind address: `127.0.0.1`
- Default port: `47631`
- Active only while a recording session is running
- Maximum datagram size: 8192 bytes
- `schema_version`: 1 for target / crosshair / trial events; 2 for ValTrainer game-session lifecycle beacons
- Only IPv4 loopback senders are accepted

The listener does not bind to a LAN/public interface. Any local process can send datagrams to the loopback port while the recorder is active; do not treat the bridge as an authenticated API.

## Event envelope

Every datagram is one UTF-8 JSON object. The receiver accepts only these fields:

| Field | Type | Meaning |
|---|---|---|
| schema_version | integer | Must be 1; optional, defaults to 1 |
| event_type | string | One of the event types below |
| timestamp_ns | positive integer | Optional sender monotonic timestamp; preferably `time.perf_counter_ns()` on the same host |
| trial_id | string | Required for every event; stable identifier for one trial/condition |
| target_id | string | Required for target_spawn, target_update, target_despawn, hit, and miss |
| coordinate_space | string | Coordinate units for supplied positions |
| target_position | object{x,y} | Target center/location |
| target_velocity | object{x,y} | Optional target velocity in units per second |
| crosshair_position | object{x,y} | Crosshair coordinate in the declared coordinate space |
| target_radius | number | Optional positive target radius in the same position units |
| viewport | object{width,height} | Optional positive dimensions, useful for screen coordinate transforms |
| metadata | object | Optional JSON object of at most 2048 encoded bytes |
| game_session_id | string | Required by v2 lifecycle beacons; stable ValTrainer session ID |
| clock_domain | string | Required by v2; currently `windows_qpc` |
| clock_frequency_hz | positive integer | QPC frequency used to interpret ticks |
| clock_timestamp_ticks | positive integer | Raw QPC ticks at source timestamp |
| process_id | positive integer | ValTrainer process ID |
| mode_key, session_kind | string | ValTrainer mode and session category |
| rawaccel_profile_name | string | Optional user-selected profile label; not proof of active driver state |
| rawaccel_base_sensitivity | number | Optional configured Base Sens value; metadata only |
| status, exit_reason | string | End status and bounded reason for `game_session_end` |

Unknown top-level fields are rejected so a misspelled field is not silently discarded. Coordinates and scalar values must be finite numbers; booleans are not accepted as numbers. Identifiers must be non-empty strings of at most 128 characters.

## Event types

- `trial_start`, `trial_end`: mark the beginning/end of a trial.
- `target_spawn`: create a target track. Requires `target_id`, `coordinate_space`, and `target_position`.
- `target_update`: update target position and optionally velocity. Requires the same target fields as spawn.
- `target_despawn`: end a target track. Requires `target_id`.
- `crosshair_position`: publish a crosshair sample. Requires `coordinate_space` and `crosshair_position`.
- `shot`: publish a fire/click action; target_id is optional.
- `hit`, `miss`: publish a target outcome; requires `target_id`.

Version 2 also accepts ValTrainer lifecycle beacons:
- `game_session_start`: sent when ValTrainer creates the session telemetry.
- `game_session_heartbeat`: sent about every two seconds while the game session is active.
- `game_session_end`: sent when the ValTrainer session telemetry is finalized; requires `status` and may include `exit_reason`.

These lifecycle events require `schema_version: 2`, `game_session_id`, `clock_domain: "windows_qpc"`, `clock_frequency_hz`, `clock_timestamp_ticks`, `process_id`, `mode_key`, and `session_kind`. They do not contain frame or mouse samples; those remain in the ValTrainer `.json.gz` file.

Coordinate spaces currently accepted:

- `normalized_screen`: x and y each range from 0.0 to 1.0; origin is top-left, x increases right, y increases down.
- `screen_pixels`: screen or viewport pixel coordinates; include viewport width/height for later normalization.
- `world_angles`: game view-angle-like coordinates. Units and axis convention must be documented by the sender.
- `world_units`: world-space coordinates. Units and transform must be documented by the sender.

The receiver validates basic structure, not the truth or meaning of a coordinate transform. For example, it cannot verify that a supplied crosshair coordinate actually matches the rendered crosshair.

## Timestamp synchronization

A Python sender on the same Windows host should include `timestamp_ns = time.perf_counter_ns()`, which uses the Windows performance counter (QPC). ValTrainer emits the equivalent clock through `.NET Stopwatch.GetTimestamp()` and reports `Stopwatch.Frequency`. AccelCalibrator marks the clocks directly comparable only when both sides identify `windows_qpc` and the exact frequency matches. The source timestamps are preserved; no timestamp is shifted to hide transport or scheduling delay.

The receiver always records both:
- `timestamp_ns`: source timestamp if supplied, otherwise receiver receipt time.
- `received_timestamp_ns`: when AccelCalibrator received the datagram.

It also stores `source_timestamp_ns`, `clock_source`, `session_elapsed_s`, and `source_elapsed_s`. The receiver records its own clock domain and frequency. For same-QPC sources it additionally reports the observed send-to-receive delay as `transport_latency_ns`; this is a transport diagnostic, not a clock correction. For other clock domains, cross-process comparability remains false until a validated mapping exists.

UDP does not guarantee delivery or ordering. The receiver assigns a monotonically increasing session-local `sequence` to accepted events. The recorder tracks accepted and dropped event counts separately.

## Example sender

Run this from another local process while AccelCalibrator is recording:

```python
import json
import socket
import time

DESTINATION = ("127.0.0.1", 47631)
sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

def send_event(event):
    event = {
        "schema_version": 1,
        "timestamp_ns": time.perf_counter_ns(),
        **event,
    }
    payload = json.dumps(event, separators=(",", ":")).encode("utf-8")
    sock.sendto(payload, DESTINATION)

send_event({
    "event_type": "trial_start",
    "trial_id": "horizontal-tracking-01",
    "metadata": {"scenario": "horizontal", "condition": "baseline"},
})

send_event({
    "event_type": "target_spawn",
    "trial_id": "horizontal-tracking-01",
    "target_id": "target-01",
    "coordinate_space": "normalized_screen",
    "target_position": {"x": 0.75, "y": 0.50},
    "target_velocity": {"x": -0.10, "y": 0.0},
    "target_radius": 0.025,
})

send_event({
    "event_type": "crosshair_position",
    "trial_id": "horizontal-tracking-01",
    "coordinate_space": "normalized_screen",
    "crosshair_position": {"x": 0.48, "y": 0.51},
    "viewport": {"width": 1.0, "height": 1.0},
})

send_event({
    "event_type": "hit",
    "trial_id": "horizontal-tracking-01",
    "target_id": "target-01",
})

send_event({
    "event_type": "trial_end",
    "trial_id": "horizontal-tracking-01",
})

sock.close()
```

This example demonstrates the protocol only; its sample coordinates and outcomes are synthetic and must not be used as measurement data.

## Output file

Accepted events are written to `environment_events.jsonl`, one normalized JSON object per line. Each record also includes:

- `session_id` and session-local `sequence`
- `received_timestamp_ns`
- `clock_source`
- `session_elapsed_s`
- `source_elapsed_s` when a sender timestamp is supplied

The file is included in the compact Analysis Bundle. `summary.json` reports the number of accepted and dropped environment events and the bridge endpoint. Version 2 lifecycle beacons are summarized into `paired_game_sessions.json`, which records the ValTrainer ID, mode, QPC comparability, first/last/start/end timestamps, heartbeat count, and transport-delay percentiles. The compact Analysis Bundle includes this manifest.

## ValTrainer pairing and interpretation

Start AccelCalibrator recording before entering a ValTrainer run. ValTrainer sends a start beacon and repeats a heartbeat every two seconds; this allows a run to be linked even if the first beacon arrives before the UDP listener becomes active. Stop/finalize the game run before stopping AccelCalibrator where possible so the end beacon is also recorded. The beacons use the same loopback-only port and are best-effort; they never block gameplay or carry high-volume telemetry.

The ValTrainer `.json.gz` file stores per-frame QPC timestamps and each applied mouse-motion event separately. Pair it with the recorder folder using `game_session_id` in `paired_game_sessions.json`. Compare QPC tick values only when `clock_comparable` is true. The latency percentiles describe local UDP scheduling/transport delay and must not be subtracted from source timestamps as an assumed correction.

The Raw Accel profile name and configured Base Sens are user-selected labels. The recorder also stores SHA-256 fingerprints of the selected settings file and normalized profile snapshot. None of these proves that the profile was active in the kernel driver at runtime. Original input is only treated as verified when the existing `setExtraInfo` checks and per-session confirmation pass. USBPcap is not required by this phase.

## Not yet implemented

- Aim Lab-specific data source or supported plugin/API adapter
- Automatic visual crosshair/target detection
- Coordinate transform calibration and validation
- Automatic pairing of mouse packets with target/crosshair samples
- Overshoot, undershoot, tracking error/lag, time-on-target, hit-rate or profile optimization

Those should be implemented as separate adapters and analyzers after the event sender and clock alignment are validated with a controlled known-motion test.
