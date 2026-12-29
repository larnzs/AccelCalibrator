# Phase 7 — Native ValTrainer Session Analysis

## Goal

ValTrainer owns the training session, input telemetry, analysis report and in-game report viewer. The supported Native analysis path uses only observable data. It does not invent a pre-driver mouse signal or claim to know the active kernel profile.

## Implemented

### Read-only Raw Accel settings

- Settings can discover or manually import settings.json and display its profile parameters.
- The file is opened read-only. Selecting a profile changes only the displayed snapshot; it does not change device assignments.
- A file snapshot does not prove which profile is active in the Raw Accel kernel driver.
- This settings reader is independent of Native session analysis.
- No ExtraInformation or setExtraInfo channel is assumed by the Native recorder or analyzer.

### Passive Windows Raw Input

- A passive subclass of Godot's existing window procedure observes WM_INPUT. It does not register a competing Raw Input target, install a low-level mouse hook, consume messages or reapply movement.
- Capture runs only for saved, non-preview sessions while the game is captured and in Countdown/Running.
- The Native stream stores QPC timestamp, post-driver RAWMOUSE lLastX/lLastY, device interface path and foreground PID.
- It does not decode or use ulExtraInformation and does not depend on a Raw Accel setExtraInfo setting.
- Empty capture is reported explicitly; ScreenRelative events are never substituted and relabelled as Raw Input.

### Native session analysis and UI

Each saved SessionAnalysisTelemetry now contains a versioned NativeAnalysis object and a compact *.analysis.json sidecar. The Stats screen links to INPUT ANALYSIS, which reads the newest reports locally.

The report includes:

1. Data-quality counters, device count, capture status and dropped/error counts.
2. 10 ms QPC-bin Pearson correlation and a bounded ±50 ms lag diagnostic between post-driver Raw Input and Godot game-applied input.
3. Camera-transform validation using the implemented VALORANT-style look equation: 0.07 × sensitivity × (zoom multiplier / zoom when zoomed) degrees per count.
4. Target-focus episodes with angular error, on-target percentage, acquisition time, 50 ms stable-settle detection, conservative overshoot/undershoot geometry proxies and shot hit/miss counts.
5. Separate X/Y descriptive camera-path models (constant vs. smooth trend over log observed game-input speed), with sample-count, speed-span and six-band coverage gates.
6. Sens Finder-specific candidate reports: all tested sensitivities, per-block composite means and standard errors, a best observed candidate, a discrete near-best tested band, and per-candidate Flick/Micro/Tracking summaries. Raw Accel uses Base Sens and explicitly labels cm/360 as unaccelerated baseline conversion.

## Evidence boundaries

- Windows Raw Input observed here is post-driver. It is not original physical hand movement.
- No pre-driver physical-input channel is collected. Exact Raw Accel replay and identification of its internal acceleration curve are unavailable and are reported as such.
- X/Y response models normalize the already-applied game input against ValTrainer's camera transform. They describe the game-input-to-camera path only; they are not Raw Accel curve fits and cannot recommend a driver profile.
- QPC-bin correlation is diagnostic. Event coalescing and multiple devices prevent assuming one-to-one packet identity.
- Overshoot/undershoot are target-relative angular geometry proxies, not physical-hand classifications.
- The imported settings file is not proof of the active kernel profile.
- A successful CI build is not proof that a particular Windows/Godot/display-driver combination delivers WM_INPUT during live play. A real Windows mouse session is still required for runtime acceptance.
- Mousepad physical-distance heatmaps and exact raw-hand travel remain outside this Native migration until a trustworthy pre-driver source signal exists.

## Migration acceptance

- Native capture remains passive and cannot alter gameplay.
- Analysis is saved automatically with the same session and can be opened from Stats → INPUT ANALYSIS without starting a second application.
- Automated checks cover response-model math, Sens Finder candidate-band logic, paired artifact retention/export, a synthetic capture-to-report/save/load/ZIP path, and Godot headless target-placement checks for both standard and Raw Accel Sens Finder. Live physical WM_INPUT delivery still requires a real Windows mouse session.
- No Raw Accel driver replay, active-profile claim, automatic setting change or physical hand-distance estimate is presented without supporting data.
- The standalone Python project is retained as a legacy/reference tool until supported features have equivalent Native evidence and real-device validation. It is not required to view Native ValTrainer reports.
