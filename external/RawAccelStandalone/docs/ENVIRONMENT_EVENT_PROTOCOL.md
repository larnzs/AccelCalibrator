# Environment Event Protocol — v1

## Purpose and current scope

AccelCalibrator now exposes a small local event receiver so a controlled test environment or a companion process can provide timestamped target and crosshair observations during a mouse recording.

This is a transport contract, not an Aim Lab integration. AccelCalibrator does not currently read Aim Lab memory, inspect its rendering, inject input, or discover target/crosshair coordinates automatically. A sender must explicitly publish events. Target-relative metrics remain unavailable until a supported sender, coordinate transform, and clock alignment are validated.

## Listener lifecycle

- Transport: UDP
- Bind address: `127.0.0.1`
- Default port: `47631`
- Active only while a recording session is running
- Maximum datagram size: 8192 bytes
- `schema_version`: 1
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

Unknown top-level fields are rejected so a misspelled field is not silently discarded. Coordinates and scalar values must be finite numbers; booleans are not accepted as numbers. Identifiers must be non-empty strings of at most 128 characters.

## Event types

- `trial_start`, `trial_end`: mark the beginning/end of a trial.
- `target_spawn`: create a target track. Requires `target_id`, `coordinate_space`, and `target_position`.
- `target_update`: update target position and optionally velocity. Requires the same target fields as spawn.
- `target_despawn`: end a target track. Requires `target_id`.
- `crosshair_position`: publish a crosshair sample. Requires `coordinate_space` and `crosshair_position`.
- `shot`: publish a fire/click action; target_id is optional.
- `hit`, `miss`: publish a target outcome; requires `target_id`.

Coordinate spaces currently accepted:

- `normalized_screen`: x and y each range from 0.0 to 1.0; origin is top-left, x increases right, y increases down.
- `screen_pixels`: screen or viewport pixel coordinates; include viewport width/height for later normalization.
- `world_angles`: game view-angle-like coordinates. Units and axis convention must be documented by the sender.
- `world_units`: world-space coordinates. Units and transform must be documented by the sender.

The receiver validates basic structure, not the truth or meaning of a coordinate transform. For example, it cannot verify that a supplied crosshair coordinate actually matches the rendered crosshair.

## Timestamp synchronization

The sender should include `timestamp_ns = time.perf_counter_ns()` when it runs on the same Windows host as AccelCalibrator. This uses the host monotonic performance-counter clock and lets us align environment observations with Raw Input packet timestamps.

The receiver always records both:
- `timestamp_ns`: source timestamp if supplied, otherwise receiver receipt time.
- `received_timestamp_ns`: when AccelCalibrator received the datagram.

It also stores `source_timestamp_ns`, `clock_source`, `session_elapsed_s`, and `source_elapsed_s`. If a sender uses a different clock, omit the source timestamp until a clock mapping is available; receiver time can be used for rough ordering, but it includes network and scheduling delay.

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

The file is included in the compact Analysis Bundle. `summary.json` reports the number of accepted and dropped environment events and the bridge endpoint.

## Not yet implemented

- Aim Lab-specific data source or supported plugin/API adapter
- Automatic visual crosshair/target detection
- Coordinate transform calibration and validation
- Automatic pairing of mouse packets with target/crosshair samples
- Overshoot, undershoot, tracking error/lag, time-on-target, hit-rate or profile optimization

Those should be implemented as separate adapters and analyzers after the event sender and clock alignment are validated with a controlled known-motion test.
