# Raw Accel Synchronous Sens Finder

## Purpose and isolation

RawAccelSensFinderMode is a separate ValTrainer mode. It does not modify or call the normal SensFinderMode, its search protocol, its cm/360 conversion, or its preferences.

Raw Accel remains the external Windows kernel-mode driver (rawaccel.sys). ValTrainer never installs, activates, configures, simulates, or reapplies the driver. The imported profile is read-only analysis context.

The mode has its own settings:
- RawAccelSelectedProfile — name of the imported Synchronous profile.
- RawAccelBaseSens — the last Base Sens accepted for Raw Accel experiments.

## Current Synchronous profile import

Use the Raw Accel application's official settings.json file. The importer keeps a private copy under ValTrainer's data directory and only accepts profile components whose acceleration mode is Synchronous or No Accel.

The first version reads:
- Combined / By Component input mode and Lp norm.
- X and Y Synchronous parameters: Motivity, Gamma, Sync Speed, Smooth, Gain toggle (the official JSON `gain` flag selects Raw Accel's Gain evaluator when true; when false the Legacy Synchronous evaluator is used).
- Domain/range weights and the input speed cap, using the official order: cap device-space input first, then apply Domain weights. Directional Range interpolation uses the pre-domain input angle.
- Output DPI and X/Y and directional DPI ratios.
- Input-speed, scale and output smoothing half-lives.

Profiles with rotation or angle snapping are rejected for now. Non-Synchronous acceleration components are not silently reinterpreted as Synchronous.

Press I on the mode's intro screen to import settings.json. Press P to cycle through imported Synchronous profiles. After checking that the selected profile is the one currently active in the Raw Accel application, press C to record manual confirmation. Starting the experiment is blocked until this confirmation is recorded. This version still cannot query or verify the active kernel-driver profile.

The displayed curve is the official instantaneous Synchronous activation curve. Its horizontal axis is a dimensionless multiple of Sync Speed, not absolute IPS. Raw Accel normalizes input speed per device: when device DPI normalization is set, speed is converted to the 1000-DPI reference domain; when device DPI is zero, the driver uses counts/ms. The wrapper marks the minimum speed floor as JSON-ignored, so this first version assumes its default value of zero. It avoids claiming an absolute speed because it does not identify which device configuration is active. The curve is not a replay of the driver's stateful input/scale/output smoothing. Profiles with smoothing enabled show a warning.

## First experiment

The initial experiment is an eight-block blind A/B tracking comparison:
- Two candidates straddle the starting Raw Accel Base Sens with equal multiplicative steps.
- The upper candidate is 1.20× the lower candidate (about ±9.5% around the starting value in log space), clamped to the supported sensitivity range.
- Their geometric midpoint is the starting Base Sens, so the first comparison can move in either direction.
- Candidate order is randomized; the block sequence is ABBA / BAAB.
- Each block uses the same seeded strafe trajectory, with mirrored direction balanced across conditions.
- Each block lasts eight seconds. One-second tracking windows are aggregated into one block score so correlated windows are not counted as independent samples.
- A clear result chooses the winning tested Base Sens. Otherwise the geometric midpoint is returned as the next Base Sens to try.

The result button updates only RawAccelBaseSens. It never changes Valorant's imported sensitivity or the normal Sens Finder preferences.

## Telemetry boundaries

Raw Accel runs are saved separately as .ratt.json files under the Raw Accel telemetry data directory. They include:
- An imported-profile snapshot and theoretical curve samples.
- Applied movement delivered to ValTrainer by Godot (AppliedDx, AppliedDy).
- Camera angles, target-relative angular error, target radius and on-target state.
- Per-block scores and the Base Sens comparison result.

AppliedDx / AppliedDy are not guaranteed to be physical USB counts. With Raw Accel active, they may already have been transformed by the external driver.

The following channels are not yet available in this first mode:
- Hardware-side USB/HID movement and its device identity.
- A verified readout of which Raw Accel profile is active in the kernel driver.

Until the capture bridge is connected and its clock/coordinate alignment is validated, the mode explicitly marks hardware movement unavailable and active-profile verification false.

Raw Accel experiments are excluded from normal .vtt telemetry, Coach review, standard run history and progression. Their results live only in their .ratt.json file and their separate Base Sens setting.

## Next iterations

1. Build and manually verify this first Synchronous import + tracking A/B flow.
2. Add targeted Flick and Micro-adjustment trials while keeping the normal Sens Finder untouched.
3. Extend the Synchronous analysis to use verified hardware and applied movement channels together.
4. Add other Raw Accel profile families as separate evaluators after their formulas and configuration schemas are verified against the official implementation.
