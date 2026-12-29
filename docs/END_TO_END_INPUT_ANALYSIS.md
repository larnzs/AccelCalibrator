# End-to-end input analysis (Phase 4)

## Purpose

Phase 4 joins AccelCalibrator's device-tagged Windows Raw Input stream with the logical mouse input and camera response recorded by the exact matching ValTrainer game session. It is an offline analysis only: it never injects input, changes the live mouse stream, or controls the Raw Accel driver.

## Session matching and clocks

- AccelCalibrator receives the game_session_id from ValTrainer's loopback start/heartbeat/end beacons.
- It searches only the expected ValTrainer telemetry folder and filename for that mode, then verifies the full SessionId inside the compressed JSON. The eight-character filename suffix is only a lookup optimization, not the join key.
- Analysis requires windows_qpc, the same QPC frequency on both applications, and a linked game session marked clock-comparable. A missing or mismatched clock prevents cross-process time alignment.
- Timestamps are used directly. No offset adjustment is applied, and measured UDP transport latency is not subtracted.
- It filters device-tagged Raw Input samples to the foreground PID carried by the linked ValTrainer lifecycle beacon. Samples from other foreground processes or with missing PID attribution are excluded from cross-stream correlation and empirical response fitting. Foreground PID is sampled every 50 ms, so transitions can be attributed with approximately one poll interval of uncertainty.

## Compared streams

1. Windows Raw Input post-driver X/Y deltas, with per-device paths.
2. ValTrainer InputEventMouseMotion.ScreenRelative X/Y events, which may already have passed through Raw Accel and are not raw HID counts.
3. When explicitly confirmed and present, the separately retained original input pair from Raw Accel setExtraInfo.

The report sums vectors into global-QPC 10 ms bins and measures Pearson correlation over non-empty bins. A bounded +/-50 ms lag search is diagnostic; positive lag means the ValTrainer stream is later than Raw Input. It does not assert one-to-one packet correspondence. When multiple physical mouse devices contribute to Raw Input, the game stream cannot be attributed to one device because ValTrainer does not record a per-event device handle.

## Camera transform validation

ValTrainer also records the base camera yaw/pitch immediately before and after each applied mouse event and the current view zoom. Offline analysis checks the recorded values against the PlayerView.Look transform:

- yaw: 0.07 × Dx × sensitivity × zoom factor
- pitch: -0.07 × Dy × sensitivity × zoom factor, clamped to the game's pitch range.

The expected transform is compared against the base camera angles saved by ValTrainer. This validates the game-side mouse-to-camera math for those events; it does not validate whether Raw Accel's active in-memory driver profile matches the settings file.

## Interpretation and limitations

- Original input -> post-driver replay remains the separate Phase 3 validation.
- Post-driver Raw Input -> ValTrainer applied input is a temporal and vector-shape comparison, not a hardware packet identity guarantee.
- The ValTrainer applied stream is the logical input delivered to the game; it may already be transformed by a system driver.
- Correlation and lag depend on movement density, event coalescing and the selected bin width. Treat them as diagnostics, not calibration corrections.
- USBPcap/HID capture remains deferred.
