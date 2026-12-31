# Raw Accel Base Sens Finder (not the Synchronous Settings Finder)

> This document describes `RawAccelSensFinderMode`, which searches the game's Raw Accel Base Sens value while an imported Synchronous profile remains fixed. It is not the Synchronous Settings Finder that compares Sync Speed, Motivity, Gamma and Smooth. The latter's authoritative implementation and experiment protocol are documented in `docs/sensfinder-rawaccel-syncronous.md`.

## Purpose and isolation

`RawAccelSensFinderMode` is a separate ValTrainer mode. It runs the multi-stage Sens Finder search against **Raw Accel Base Sens** while the selected external Synchronous profile remains active. It does not call or modify the normal `SensFinderMode`, its settings, or its result.

The complete core model and algorithms have an independent, name-prefixed copy in:

- `external/ValTrainer/ValTrainerGodot/src/Modes/RawAccelSensFinderCore.cs`

This is an isolated copy of the Sens Finder algorithm and task structures, including configuration, flick/micro target sets, floor-safe target placement, seeded strafe script, block/stage/result types, statistical scoring and component-best analysis. Raw Accel retains independent Wrist / Hybrid / Arm and usable-mousepad presets, but their limits are translated into Base Sens bounds at the configured DPI. The original core remains unchanged.

Raw Accel remains the external Windows kernel-mode driver (`rawaccel.sys`). ValTrainer never installs, activates, configures, simulates, or reapplies the driver. The imported profile is read-only analysis context; the experiment changes only ValTrainer's tested Base Sens value.

## Independent preferences

The Raw Accel mode has its own settings:

- `RawAccelSelectedProfile` — selected imported Synchronous profile.
- `RawAccelBaseSens` — last Base Sens accepted for Raw Accel experiments.
- `RawAccelSensFinderShort` — full or short protocol.
- `RawAccelSensFinderMicro` — include or skip the micro-adjustment trial set.
- `RawAccelSensFinderStyle` — Wrist / Hybrid / Arm Base Sens window.
- `RawAccelSensFinderPadCm` — usable mousepad width; 0 means not set.

These are independent Raw Accel preferences and do not read or write the normal Sens Finder's style, pad, Micro or Short values.

## Synchronous profile import

Use the Raw Accel application's official `settings.json` file. The importer keeps a private copy under ValTrainer's data directory and only accepts profile components whose acceleration mode is Synchronous or No Accel.

The importer reads:

- Combined / By Component input mode and Lp norm.
- X and Y Synchronous parameters: Motivity, Gamma, Sync Speed, Smooth, Gain toggle (the official JSON `gain` flag selects Raw Accel's Gain evaluator when true; when false the Legacy Synchronous evaluator is used).
- Domain/range weights and the input speed cap, using the official order: cap device-space input first, then apply Domain weights. Directional Range interpolation uses the pre-domain input angle.
- Output DPI and X/Y and directional DPI ratios.
- Input-speed, scale and output smoothing half-lives.

Profiles with rotation or angle snapping are rejected for now. Non-Synchronous acceleration components are not silently reinterpreted as Synchronous.

On the mode intro screen:

- **I** imports `settings.json`.
- **P** cycles imported Synchronous profiles.
- **C** records manual confirmation after the user checks the active profile in the Raw Accel application.
- **M** toggles the micro-adjustment component.
- **Q** toggles Full / Short protocol.
- **T** cycles Wrist / Hybrid / Arm Base Sens windows.
- **[ / ]** adjusts usable mousepad width.
- **Enter / click** starts the search.

The experiment is blocked until manual profile confirmation is recorded. This version still cannot query or verify the active kernel-driver profile.

The displayed curve is the official instantaneous Synchronous activation curve. Its horizontal axis is a dimensionless multiple of Sync Speed, not absolute IPS. Raw Accel normalizes input speed per device: when device DPI normalization is set, speed is converted to the 1000-DPI reference domain; when device DPI is zero, the driver uses counts/ms. The wrapper marks the minimum speed floor as JSON-ignored, so this version assumes its default value of zero. It avoids claiming an absolute speed because it does not identify which device configuration is active. The curve is not a replay of the driver's stateful input/scale/output smoothing. Profiles with smoothing enabled show a warning.

## Ported Sens Finder protocol

The Raw Accel mode now uses the full standard **search** flow rather than the earlier eight-block tracking-only experiment:

1. Each stage chooses two Base Sens candidates around a logarithmic centre, using the same multiplicative half-width schedule as normal Sens Finder. Wrist / Hybrid / Arm and usable pad width define an allowed Base Sens interval at the configured DPI. For strict windows, the centre is constrained so both tested candidates remain inside that interval; all candidate values remain inside the valid 0.001–10 input domain.
2. Candidate labels A/B are randomized and each stage uses a balanced ABBA or BAAB four-block order.
3. Every block contains the same stage-specific seeded flick set, optional micro-adjustment set, and the same seeded strafe trajectory. Alternating blocks mirror the tracking direction.
4. Flick scoring uses the original Fitts index-of-difficulty / movement-time score.
5. Micro scoring uses the original Fitts throughput score with the target-radius-normalized click error penalty.
6. Tracking uses the original on-target logit windows.
7. The stage combines available components using the standard weights: Flick 0.45 / Micro 0.30 / Tracking 0.25, or Flick 0.65 / Tracking 0.35 when Micro is disabled. Trial metrics are standardized within the stage and averaged inside each repeated block; Welch standard error is computed from the two block means per condition, not from individual trials treated as independent samples.
8. The search updates the centre in log space, applies the original tie / direction-flip and fatigue guardrails, and runs the final confirmation stage when needed.
9. The result reports the search centre, the best observed tested Base Sens, the discrete one-standard-error band of near-best tested values, every tested candidate, and which Base Sens each available component preferred independently.

Full and Short configurations use the original protocol parameters. Raw Accel has no effective cm/360 value in this mode. The style and pad presets only bound the scalar Base Sens parameter; they do not claim a fixed accelerated turn distance. The selected Synchronous profile and DPI remain fixed during the run and are captured in telemetry along with the style, pad width and resulting Base Sens bounds.

The best observed candidate and near-best band are descriptive, not a mandate to use one exact value or a guarantee of the global optimum. See docs/SENS_FINDER_PERFORMANCE_BANDS.md for the statistical rule and interpretation. The optional Try action updates only ValTrainer saved RawAccelBaseSens after the player clicks it. It does not edit settings.json, control the Raw Accel GUI, activate a profile, or modify the external driver. Compare settings are stored in RawAccelSensCompare1/2; neither flow changes Valorant imported sensitivity or normal Sens Finder preferences.
### Compare 2 Base Sens

The separate comparison UI is implemented in `RawAccelSensFinderCompare.cs`, cloned from the normal Sens Finder's compare workflow but with isolated Raw Accel state. Press **V** on the Raw Accel intro screen to enter two Base Sens values in the valid 0.001–10 domain. DPI and the selected Synchronous profile remain the fixed test context. The test uses randomized blind A/B labels and balanced eight-round ABBA/BAAB ordering, the same flick/micro/tracking tasks, the same scoring and Welch comparison, per-task winners, confidence, and midpoint. The comparison values are saved only to `RawAccelSensCompare1/2`; its result action updates only `RawAccelBaseSens`, and the "Keep my starting Base Sens" action restores the value held when the mode began. No eDPI or cm/360 value is calculated or displayed in this comparison.

For a headless developer placement check, run `--dev --rawaccel-sf-spawncheck`. This is a separate clone of the normal `--sf-spawncheck` and exercises the Raw Accel core's prefixed `RawAccelSfPlace` and target-set implementations.

## Telemetry boundaries

Raw Accel runs are saved separately as `.ratt.json` files under the Raw Accel telemetry data directory. They include:

- An imported-profile snapshot and theoretical curve samples.
- Applied movement delivered to ValTrainer by Godot for Flick, Micro and Tracking tasks (`AppliedDx`, `AppliedDy`), tagged by task, stage, block and Base Sens.
- Camera angles, target-relative angular error, target radius and on-target state.
- Per-trial task outcomes, per-block metrics, per-stage component comparisons, final recommendation and confidence.

AppliedDx / AppliedDy are not guaranteed to be physical USB counts. With Raw Accel active, they may already have been transformed by the external driver.

The following channels are not yet available:

- Hardware-side USB/HID movement and its device identity.
- A verified readout of which Raw Accel profile is active in the kernel driver.
- Coach's complete diagnosis/decision output connected to this Raw Accel telemetry. This is intentionally not routed through the standard Coach pipeline, which expects normal sensitivity and standard run metrics; a Raw Accel-specific Coach adapter remains future work.

Until the capture bridge is connected and its clock/coordinate alignment is validated, the mode explicitly marks hardware movement unavailable and active-profile verification false.

Raw Accel experiments are excluded from normal `.vtt` telemetry, Coach review, standard run history and progression. Their results live only in their `.ratt.json` file and their separate Base Sens setting.

## Verification status

The source port has passed the Godot .NET compile workflow. Runtime gameplay validation and physical mouse / HID capture are still pending. The common per-session analysis output is documented in docs/SESSION_ANALYSIS_TELEMETRY.md.

## Game integration and Raw Accel data path

The mode is registered in `Modes/ModeRegistry.cs` as `RawAccelSensFinderMode` and explicitly declares the measuring-drill/skin-effect policy, without changing shared `TrainingMode` behavior. It enters the same
`Main → GameSession → TrainingMode` lifecycle as the standard Sens Finder: `Attach` / `Begin`,
then `Update`, `Focus`, `Draw2D`, `ResultLines` and `ResultButtons`. The shared game loop,
camera, targets, input events and Mover are reused; the Raw Accel code does not duplicate the game
engine.

Raw Accel keeps `UsesStandardRunHistory = false` intentionally. Standard `.vtt`, `StatsStore`,
progression and Coach aggregation assume ordinary VALORANT sensitivity. Feeding an accelerated
Base Sens through those paths would mix incompatible units. Instead, Raw Accel writes an isolated
`.ratt.json` stream: imported Synchronous profile snapshot and theoretical curve, profile
confirmation status, configured DPI / polling rate, Raw Accel events, task-frame input samples,
trial outcomes, block/stage statistics, and search / comparison results. It also stores mode-specific events, frame timing, applied-delta rate, observed frame rate, and the game's player-movement speed metric.

The task-frame sample is taken inside the mode's `Update`, before `GameSession.RecordFrame`
clears the shared per-frame accumulator for calibration-only modes. It records
`IGame.AppliedMouseDelta`, view angles, target-relative angle/radius/error, on-target/click state,
simulation and wall-clock frame intervals, applied-delta magnitude/rate, and in-game movement
speed. These are **Godot-applied input values**; the Raw Accel kernel driver may already have
transformed them. Raw HID / USB counts are not yet available. DPI and polling rate are values
entered in ValTrainer settings, not device-probed values.

Raw Accel also has an isolated `Compare 2 Base Sens` flow (press `V` on its intro screen). It
uses the same randomized blind ABBA / BAAB order, shared flick/micro/tracking task sets, task
scoring, comparison statistics, confidence and per-task result split as the standard comparison.
Its values and result action use only `RawAccelSensCompare1/2` and `RawAccelBaseSens`; the normal
Sens Finder preferences and VALORANT sensitivity override are not modified.

The external driver stays independent and read-only from ValTrainer. Importing and displaying a
profile does not activate, edit or emulate `rawaccel.sys`. The user must verify and confirm the
selected profile in the Raw Accel application; its active kernel-driver state is not
programmatically verified.

The comparison HUD reports its own round counter, offers both "Use recommended Base Sens" and
"Keep my starting Base Sens", and stores the final comparison event before serializing the
`.ratt.json` evidence.
