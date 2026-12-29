# Phase 7 — Native ValTrainer Analysis (Retire the Standalone Calculator)

## Goal

Move the remaining AccelCalibrator capture, replay, correlation, performance-analysis, and report workflow into ValTrainer itself. ValTrainer becomes the single user-facing application for training, recording, and analysis. The standalone AccelCalibrator application is not a permanent runtime dependency.

This phase is a migration, not a rewrite-from-scratch: preserve the validated Phase 3–6 behavior and prove parity before removing the old implementation.

## Target architecture

- ValTrainer owns the full session lifecycle and session file. There is no separate recorder process that must be started before the game.
- A Windows Raw Input observer inside the ValTrainer process records device path, timestamp, post-driver X/Y, foreground/process attribution where available, and the trusted Raw Accel ExtraInformation original-input pair where it can be safely verified.
- Existing in-game telemetry continues to record applied logical input, QPC timestamps, target-focus frames, shots, and camera yaw/pitch.
- Analysis runs against the same session data and clock domain. The Phase 4 UDP lifecycle bridge and cross-process session join become unnecessary for native sessions; retain compatibility readers for old paired-session bundles during migration.
- The ValTrainer analysis UI presents session quality, Raw Accel replay validation, target performance, and overall / X / Y response-model findings.
- Export remains available as a self-contained session/report bundle for debugging and sharing.

## Current implementation — Raw Accel settings in ValTrainer

The Settings → General → Aim & Account → Sensitivity area now includes a Raw Accel section:

- Automatic discovery checks the optional RAWACCEL_SETTINGS_PATH environment override, then the running Raw Accel UI process (including its PID and executable folder), Windows uninstall registry entries, and common install/application-data folders.
- The settings file is opened with read-only access and shared read access. ValTrainer does not write settings.json or communicate with the kernel driver to change settings.
- The UI displays the detected source, PID when the running process provided the path, file version, profile values, axis modes, synchronous/jump parameters, X/Y domain and range, and device/profile mappings.
- Import File keeps manual selection available and persists the chosen path in ValTrainer's own settings. Auto Detect clears that override and restores process/path discovery.
- Profile selection in ValTrainer selects only which profile from the settings file is displayed. It does not change a device's assignment in Raw Accel.
- The file snapshot is not proof of the profile/device currently active in the driver. UI process PID is discovery context, not driver-state verification.
- Automatic refresh runs while the Settings → General page is open.

## Current implementation — native Windows Raw Input capture

ValTrainer now has a passive Windows Raw Input observer in the native GameSession pipeline:

- The observer subclasses Godot's existing native window procedure and listens for the WM_INPUT messages already delivered there. It does not call RegisterRawInputDevices, create a second registration target, install a low-level mouse hook, or consume native messages.
- Every observed message is passed through DefSubclassProc so Godot's existing mouse handling remains intact.
- Capture is enabled only while a non-preview, save-enabled GameSession is in Countdown/Running and the mouse is captured. It is disabled on pause/focus loss, buying/results states, restart completion, and scene exit.
- It stores QPC timestamp, post-driver RAWMOUSE lLastX/lLastY, hDevice, device interface path, foreground PID, and the raw ulExtraInformation value. Device paths are matched against Raw Accel's per-device BusQueryDeviceID prefix, with default-device configuration fallback.
- The ExtraInformation word is decoded as two signed 16-bit values into *candidate* original-input deltas. They are never marked trusted in this phase: the data still requires matched-device configuration and explicit user confirmation before physical-input analysis can use it.
- Packets are stored inside the same compressed SessionAnalysisTelemetry file as game-applied ScreenRelative events. The two streams remain distinct and share the Windows QPC clock domain.
- A per-session cap prevents unbounded telemetry growth; excess packets are counted as dropped.
- A headless dev self-test is available with `--dev --rawinput-capture-check` for signed-pair decoding, HID path matching, and device/default configuration resolution.

Important implementation boundary: this observer depends on Godot delivering WM_INPUT to its window while the game is captured. A successful C# build does not prove that a particular Windows/Godot/display-driver combination emits packets to the subclass. Real-device runtime validation is still required. If no packets arrive, telemetry reports the capture status/counts rather than substituting ScreenRelative values and pretending they are raw device data.

## Migration order

### 7.1 — Inventory and compatibility contract
- Treat current Phase 3–6 JSON output and Python tests as the reference behavior.
- Document every input field, unit, trust condition, skip reason, threshold, and output field.
- Define a versioned native session schema. Keep older session readers working.

### 7.2 — Native Windows input capture
- Implement a C# Raw Input observer owned by the ValTrainer process.
- Match devices using stable device identifiers and keep per-device data separate.
- Keep the Raw Accel setExtraInfo channel opt-in and explicitly user-confirmed. If the original-input payload cannot be validated, mark it unavailable; never infer or fabricate it.
- Do not feed captured Raw Input back into gameplay. Do not inject, transform, suppress, or reapply mouse movement.
- Keep Raw Accel as the external kernel-mode driver. ValTrainer does not install, control, emulate, or modify it.

### 7.3 — Native replay and input-response analysis
- Port the Phase 3 Raw Accel 1.7.0 offline replay and its device/profile mapping rules.
- Port Phase 4 stream diagnostics using the in-process QPC timeline; distinguish post-driver raw input from game-applied logical input.
- Port Phase 6 combined, X-axis, and Y-axis response models and all evidence-quality gates.
- Preserve the explicit limitations: replay agreement is snapshot consistency, not proof of active kernel profile; automatic timing remains estimated where kernel packet-batch boundaries are unavailable; observed counts/ms are not calibrated physical IPS.

### 7.4 — Native target-performance analysis
- Port Phase 5 target-focus episode, tracking, acquisition, stable-settle, overshoot/undershoot proxy, per-axis input correlation, hit-rate, and coverage calculations.
- Keep short / medium / long labels tied to initial angular target offset, not physical mouse travel or world distance.
- Do not claim controlled repeatability unless target/task conditions are actually controlled and repeated.

### 7.5 — In-game analysis UI
- Add a session analysis view accessible from the ValTrainer menu/results flow.
- Show data-quality blockers before showing model conclusions.
- Display combined, X, and Y findings separately.
- A richer curve is only an A/B candidate; the tool never changes Raw Accel settings or claims an automatically optimal profile.
- Include export of raw telemetry and analysis report.

### 7.6 — Parity, acceptance, and retirement
- Build golden fixtures from the existing Python test suite and compare native C# outputs with documented tolerances.
- Run the same real mouse / Raw Accel / ValTrainer sessions through both paths and investigate any material differences.
- Require successful Windows build, full automated tests, device-level runtime validation, and report parity before retiring the standalone application.
- After parity is accepted, remove the standalone calculator UI and runtime workflow. Keep only the minimal migration tools or old-format import path that is still required; do not keep two permanent analyzers.

## Acceptance criteria

1. A user can launch ValTrainer, train, stop, and open a complete analysis without launching AccelCalibrator.
2. Raw Input capture is device-attributed and never affects gameplay input.
3. Original physical input is used only when the ExtraInformation channel is explicitly validated and confirmed.
4. Phase 3–6 calculations match the reference fixtures within documented numerical tolerances.
5. The report clearly distinguishes measured facts, estimates, unsupported conclusions, and missing data.
6. No automatic changes are made to Raw Accel settings.json or to the external driver.
7. The standalone calculator is retired only after the above conditions pass.

## Explicit non-goals for this phase

- Implementing or replacing the Raw Accel kernel driver.
- Injecting mouse input or applying acceleration a second time.
- Claiming exact active-profile verification from a saved settings.json snapshot.
- USBPcap/HID report capture.
- External Aim Lab / CS2 telemetry adapters.
