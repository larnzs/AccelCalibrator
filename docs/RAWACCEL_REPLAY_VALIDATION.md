# Raw Accel replay validation (Phase 3)

## Purpose

Phase 3 adds a deterministic, offline replay of the Raw Accel 1.7.0 mouse-filter transformation. It compares the driver's expected post-filter integer X/Y counts with the Windows Raw Input post-driver X/Y values recorded by AccelCalibrator.

The replay is deliberately downstream of capture. It does not install, emulate, control or replace the Raw Accel kernel driver, and it never applies its calculated output to the live mouse stream.

## Input channels

Each compared row must contain all of the following:

- physical_dx / physical_dy: the original signed 16-bit pair written by Raw Accel into MOUSE_INPUT_DATA.ExtraInformation before changing the packet, accepted only when the matching device configuration and the user's per-recording confirmation allow it.
- output_dx / output_dy: the post-driver values observed through Windows Raw Input.
- A matched device interface path and a resolved device configuration.
- A timestamp suitable for a per-device interval estimate, unless the device configuration locks time to a fixed polling interval.

Rows without a trusted original pair are not replayed. Candidate ExtraInformation values are never silently treated as physical input.

## What is modelled

The replay follows the Raw Accel 1.7.0 source pipeline and its profile schema:

- Curve modes: No Accel, Classic, Jump, Natural, Synchronous, Power and Lookup (LUT), including Legacy and Gain/Velocity variants where Raw Accel implements both.
- Whole/combined and By Component X/Y processing, domain and range weights, Lp distance, and directional range interpolation.
- Input-speed, scale and output-speed EMA smoothers, including the driver's trend smoothing constants.
- Input speed cap, rotation, angle snapping, device DPI normalization, Output DPI, Y/X output scaling and directional left/up multipliers.
- Per-device polling/time settings, profile assignment from the matched device entry, and the default-first-profile rule.
- Driver fractional carry and truncation to integer output counts.

A matched device's profile mapping is read from the settings snapshot. If there is no device-specific profile name, Raw Accel's first profile is used as the default. The profile selected in the AccelCalibrator UI is not substituted for the driver's device assignment.

## Timing and interpretation

The Raw Accel driver calculates its time interval in the kernel callback, dividing the callback's QPC interval by the number of packets in that callback. Windows Raw Input is timestamped after the filter stack and does not expose those kernel callback batch boundaries. Therefore:

- poll_time_lock with a configured polling rate is replayed using the exact fixed interval from the settings snapshot.
- Otherwise, the replay estimates the driver's per-packet interval from consecutive Raw Input timestamps for the same device, then applies the configured minimum/maximum clamp and any polling-rate minimum.
- The first sample for an auto-time device is skipped because its preceding interval is unavailable.
- The report labels the time source and preserves skipped-sample counts. It must not be interpreted as a bit-exact proof of the kernel's internal callback schedule.

A high exact-match rate is consistency evidence between the captured channels and the profile snapshot. It does not prove the driver currently has that profile loaded in memory. Device profile selection and configuration values are derived from settings.json, not queried from active per-device kernel state.

## Report

movement_analysis.json now contains rawaccel_replay_validation with:

- per-device profile source and selected profile name;
- sample count, exact X/Y and pair match rates;
- mean absolute error, RMSE and maximum absolute error in counts;
- timing source counts, skipped-sample reasons and replay-limit state;
- explicit limitations and active_driver_profile_verified: false.

The report is diagnostic only. Failure to replay or a poor match does not affect the original telemetry file, recorder shutdown, export bundle or gameplay.

## Out of scope

USBPcap/HID report capture remains deferred. This phase validates the Raw Accel ExtraInformation original channel against post-driver Raw Input; it does not yet infer physical USB report timing or claim to reproduce the game camera's complete input queue and yaw/pitch path. The synchronized ValTrainer camera-applied event stream remains a separate evidence channel for subsequent cross-stream analysis.

## Upstream references

- Raw Accel 1.7.0 driver callback and modifier pipeline: https://github.com/RawAccelOfficial/rawaccel/blob/master/driver/driver.cpp and https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp
- Curve implementations: https://github.com/RawAccelOfficial/rawaccel/tree/master/common
- Raw Accel configuration serialization: https://github.com/RawAccelOfficial/rawaccel/blob/master/wrapper/wrapper.cpp
