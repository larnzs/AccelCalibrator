# Sensitivity & Acceleration Metrics Catalog

> Working reference for Sens Finder, Raw Accel tuning, replay analysis, and What to Fix.
>
> **This is a data inventory, not a UI or scoring specification.** It separates recorded values, values derivable from current samples, and values that still need a new capture path. Nothing here implies that the current optimizer already tunes that parameter.

## Status legend

- **[RECORDED]** A field exists in current telemetry or a report model.
- **[DERIVED]** It can be calculated from current samples, with the stated assumptions.
- **[PARTIAL]** Some forms are available, but not enough for the desired physical / driver-level interpretation.
- **[PLANNED]** New capture or experiment needed.
- **[NOT VERIFIED]** User-entered / imported value that the application cannot confirm from hardware or the active kernel driver.

---

# 1. Session identity and test setup

| Field | Status | Meaning / use |
|---|---|---|
| Session ID | [RECORDED] | Unique ID associating run telemetry, analysis report, and replay. |
| Mode key / mode name / category | [RECORDED] | Drill, Sens Finder, Raw Accel Sens Finder, Practice, etc. |
| Session kind | [RECORDED] | Drill, Sens Finder, Raw Accel Sens Finder, or Practice. |
| Start / end time | [RECORDED] | UTC session timestamps. |
| Duration | [RECORDED] | Session duration in seconds. |
| Completion status / exit reason | [RECORDED] | Completed, practice-completed, restarted-before-completion, or another status. |
| Base Sens / starting sensitivity | [RECORDED] | Sensitivity supplied to the game at session start. In Raw Accel Sens Finder this is the Base Sens being tested. |
| DPI | [RECORDED] [NOT VERIFIED] | User-configured DPI; not read back from mouse firmware. |
| Polling Rate | [RECORDED] [NOT VERIFIED] | User-configured polling rate; not measured from the USB device. |
| Sensitivity source | [RECORDED] | VALORANT import, ValTrainer override, or Raw Accel Base Sens. |
| FOV | [RECORDED] | Horizontal field of view used by the session. |
| Zoom sensitivity multiplier | [RECORDED] | ADS / scoped sensitivity multiplier. |
| Weapon | [RECORDED] | Active weapon at the time of the run. |
| Map / range layout | [RECORDED] | Map identifier; replay header also records range geometry where relevant. |
| Tier / difficulty | [RECORDED] | Difficulty tier used by the run. |
| Session flags | [RECORDED] | Standard history participation, Practice / Free Play, real run / practice, adaptive state. |

**Identity rule:** all files belonging to one run should share the same Session ID. File name or timestamp alone must not be used as the primary join key.

---

# 2. Raw Accel profile parameters

The current importer reads official Raw Accel Synchronous profile data. The profile snapshot is separate from the actual driver state: importing a JSON profile does not prove that the kernel driver is currently using that profile.

## 2.1 Global / vector parameters

| Parameter | Status | Meaning |
|---|---|---|
| Profile Name | [RECORDED] | Name of the imported profile. |
| Acceleration Mode | [RECORDED] | Synchronous in the current supported analyzer path. |
| Combine Magnitudes | [RECORDED] | Whole / combined vector mode versus By Component mode. |
| Lp Norm | [RECORDED] | Norm used to combine the weighted X/Y input vector in Combined mode. |
| Domain X | [RECORDED] | Horizontal input-domain weight. |
| Domain Y | [RECORDED] | Vertical input-domain weight. |
| Range X | [RECORDED] | Horizontal acceleration-range weight. |
| Range Y | [RECORDED] | Vertical acceleration-range weight. |
| Output DPI | [RECORDED] | Output DPI stored in the profile. |
| Y/X Output DPI Ratio | [RECORDED] | Vertical output DPI relative to horizontal. |
| L/R Output DPI Ratio | [RECORDED] | Left/right directional output ratio. |
| U/D Output DPI Ratio | [RECORDED] | Up/down directional output ratio. |
| Input Speed Cap / Maximum Speed | [RECORDED] | Upper limit applied to the input-speed calculation. |
| Input Smooth Half-life | [RECORDED] | Half-life for the input smoothing state, in milliseconds. |
| Scale Smooth Half-life | [RECORDED] | Half-life for the acceleration scale smoothing state, in milliseconds. |
| Output Smooth Half-life | [RECORDED] | Half-life for the output smoothing state, in milliseconds. |
| Rotation | [PARTIAL] | Parser reads the field but current analyzer rejects non-zero values; it is not in the current saved profile snapshot. |
| Angle Snap | [PARTIAL] | Parser reads the field but current analyzer rejects non-zero values; it is not in the current saved profile snapshot. |
| Hidden minimum input-speed floor | [PARTIAL] | Official profile JSON does not expose the hidden floor. The current snapshot records an assumption that the default floor is zero. |

## 2.2 X-axis acceleration parameters

| Parameter | Status | Meaning |
|---|---|---|
| X Mode | [RECORDED] | Synchronous or No Accel. |
| X Enabled | [RECORDED / DERIVED] | Whether the X Synchronous curve is active. |
| X Gain | [RECORDED] | Gain versus Velocity mode. |
| X Sync Speed | [RECORDED] | X-axis reference speed for Synchronous acceleration. |
| X Motivity | [RECORDED] | Controls acceleration strength / response in the Synchronous curve. |
| X Gamma | [RECORDED] | Controls the shape of the Synchronous response curve. |
| X Smooth | [RECORDED] | Per-axis Synchronous smoothing parameter. |

## 2.3 Y-axis acceleration parameters

| Parameter | Status | Meaning |
|---|---|---|
| Y Mode | [RECORDED] | Synchronous or No Accel. |
| Y Enabled | [RECORDED / DERIVED] | Whether the Y Synchronous curve is active. |
| Y Gain | [RECORDED] | Gain versus Velocity mode. |
| Y Sync Speed | [RECORDED] | Y-axis reference speed for Synchronous acceleration. |
| Y Motivity | [RECORDED] | Controls acceleration strength / response in the Synchronous curve. |
| Y Gamma | [RECORDED] | Controls the shape of the Synchronous response curve. |
| Y Smooth | [RECORDED] | Per-axis Synchronous smoothing parameter. |

**Important:** in Combined mode the current Raw Accel parser/evaluator uses the whole / X curve; it does not treat the Y curve as a second independent curve. In By Component mode the X and Y curves can be distinct.

---

# 3. Acceleration curve and per-frame response

The current build stores a theoretical curve, plus the game-observed input and aim response. It does **not** yet have a verified pre-driver physical mouse stream or the actual multiplier reported by the Raw Accel kernel driver.

## 3.1 Existing theoretical curve

| Field | Status | Meaning |
|---|---|---|
| Input Speed / Sync Speed Ratio | [RECORDED] | Dimensionless speed ratio; not an absolute physical speed. |
| Horizontal Multiplier | [RECORDED] | Theoretical curve multiplier for horizontal movement. |
| Vertical Multiplier | [RECORDED] | Theoretical curve multiplier for vertical movement. |

## 3.2 Existing applied-movement samples

The Raw Accel telemetry per-frame applied sample contains:

| Field | Status | Meaning |
|---|---|---|
| Time | [RECORDED] | Seconds from session start. |
| Task | [RECORDED] | Flick, Micro, Tracking, or current task phase. |
| Stage Index / Block Index | [RECORDED] | Search stage and block association. |
| Base Sens | [RECORDED] | Base Sens active for this frame. |
| Target ID | [RECORDED] | Current target identifier. |
| Clicked | [RECORDED] | Whether the trial recorded a click. |
| Applied DX / DY | [RECORDED, PARTIAL] | Godot ScreenRelative movement delivered to the game; it may already be driver-transformed. It is not raw physical HID movement. |
| Simulation Delta | [RECORDED] | Game simulation frame duration; clamped by the game. |
| Real Frame Delta | [RECORDED] | Wall-clock frame interval. |
| Applied Delta Magnitude | [RECORDED] | Magnitude of the observed ScreenRelative delta. |
| Applied Delta Magnitude / Second | [RECORDED, PARTIAL] | Observed delta rate; not physical hand speed. |
| Observed Frame Rate | [RECORDED] | Observed frame rate. |
| Player Movement Speed | [RECORDED] | In-game movement speed; zero for stationary drills. |
| View Yaw / Pitch | [RECORDED] | Current camera angles. |
| Focus Yaw / Pitch | [RECORDED] | Target-relative angular error. |
| Focus Radius | [RECORDED] | Target angular radius. |
| Target Error | [RECORDED] | Angular error magnitude. |
| On Target | [RECORDED] | Whether aim is within the target radius. |

## 3.3 Future driver / physical-input values

These are valuable for Raw Accel tuning, but must not be filled with inferred or mislabeled values.

| Proposed field | Status | Intended meaning |
|---|---|---|
| Pre-driver Raw X / Y Counts | [PLANNED] | Physical HID counts observed before Raw Accel transformation. |
| Pre-driver Vector Magnitude | [PLANNED] | Magnitude of the pre-driver physical input vector. |
| Pre-driver X / Y Speed | [PLANNED] | Physical movement speed by axis using a verified device clock / unit conversion. |
| Normalized Speed X / Y | [PLANNED] | Pre-driver axis speed divided by the matching Sync Speed. |
| Theoretical Multiplier X / Y per frame | [DERIVED, PLANNED] | Imported-profile evaluator output at that frame's pre-driver speed. |
| Actual Applied Multiplier X / Y | [PLANNED] | Driver-observed multiplier, only if a trustworthy driver-side output signal exists. |
| Effective Sens X / Y | [DERIVED, PLANNED] | Effective sensitivity for that moment, calculated from an explicitly defined and validated input/output model. |
| Output X / Y Counts | [PARTIAL] | Current passive WM_INPUT output may already be post-driver; it is not a guaranteed unmodified device stream. |
| Driver profile actually active | [NOT VERIFIED] | Current telemetry can record manual confirmation, but cannot independently attest the active kernel-driver profile. |

---

# 4. Raw Accel session telemetry

The current Raw Accel session telemetry file stores these groups.

## 4.1 Session header and integrity

- Schema Version
- Mode
- Started UTC
- Profile Name
- Accel Mode
- Input Mode
- Starting Base Sens
- DPI
- Configured Polling Rate
- Applied Input Source description
- Active Driver Profile Verified
- Profile Manually Confirmed
- Profile Selection Status
- Hardware Movement Available
- Hardware Movement Status
- Complete imported profile snapshot
- Saved file path

## 4.2 Raw Accel result collections

| Collection | Fields |
|---|---|
| Theoretical Curve | Input Speed / Sync Speed Ratio, Horizontal Multiplier, Vertical Multiplier |
| Applied Movement | All per-frame fields listed in §3.2 |
| Events | Time, Kind, A, B |
| Blocks | Block Index, Stage Index, Blind Label, Base Sens, Tracking On %, Mean Error Degrees, Mean Target Radius, Mean Flick Movement Time, Flick Samples, Micro Samples, Micro Settle, Micro Overshoots, Micro Exits, Score, Mirrored |
| Trials | Task, Stage Index, Block Index, Condition, Base Sens, Target Amplitude, Target Radius, Movement Time, Error in Target Radii, Hit, Scored, Misses Before Hit, Overshot, Exits |
| Stages | Step, Confirm, Compare, Centre, Half Width, Sens 0 / Sens 1, Winner, Difference, Standard Error, T Statistic, Flick / Micro / Track T, Accuracy, Flick N0 / N1, Micro N0 / N1, Track N0 / N1 |
| Search Result | All fields listed in §7.2 |
| Pair Comparison | All fields listed in §7.3 |

---

# 5. Raw input, game input, and camera response

Three streams must remain distinct in analysis.

## 5.1 Windows Raw Input packet

The passive WM_INPUT observer currently records:

- Sample Index
- Monotonic Timestamp Ticks
- Monotonic Timestamp Nanoseconds
- Seconds From Session Start
- Device Handle
- Device Path
- Output DX
- Output DY
- Foreground Process ID

**Interpretation:** these are observed WM_INPUT packets from the existing window procedure. They may already include Raw Accel processing. The current bridge does not provide a verified pre-driver HID stream.

## 5.2 Session frame stream

Each high-rate frame can contain:

- Frame Index
- Monotonic Timestamp Ticks / Nanoseconds
- Relative Time
- Simulation Delta
- Real Frame Delta
- Observed FPS
- View Yaw / Pitch
- Applied DX / DY
- Applied Delta Magnitude
- Applied Delta / Second
- Current Sensitivity
- Trial Sensitivity
- Focus ID
- Focus Yaw / Pitch
- Focus Radius
- Target Error
- On Target
- Player Ground Speed
- Trigger Held
- Fire Pressed This Frame
- ADS Held
- Crouching
- Grounded
- Alive
- Move Speed Scale
- Engine Time Scale
- Frame Flags

Frame flags: Firing, ADS, Accurate, Crouch, Blind, Alive, Airborne.

## 5.3 Applied-input event

Each camera-input event can contain:

- Event Index / Frame Index
- Monotonic Ticks / Nanoseconds
- Relative Time
- Game State
- DX / DY / Delta Magnitude
- Current Sensitivity
- Zoom Sensitivity Multiplier
- View Yaw / Pitch Before
- View Yaw / Pitch After
- Base Yaw / Pitch Before
- Base Yaw / Pitch After
- View Zoom

## 5.4 Shot event

Each recorded shot can contain:

- Shot Index
- Monotonic Ticks / Nanoseconds
- Relative Time
- Shot Yaw / Pitch
- Hit Zone
- Focus ID
- Error Yaw / Pitch
- Target Radius
- Player Ground Speed
- Accurate / Inaccurate
- Hit / Miss (derived from the recorded zone)

## 5.5 General session event

- Event Index
- Monotonic Ticks / Nanoseconds
- Relative Time
- Event Kind
- A / B numeric payloads
- Current Sensitivity

---

# 6. Standard Sens Finder and Raw Accel Sens Finder

## 6.1 Candidate-level result

One row exists for every tested Sens / Base Sens candidate.

| Field | Meaning |
|---|---|
| Sensitivity | Tested Sens or Base Sens value. |
| Baseline cm/360 | Available for standard Sens Finder; must remain absent in Raw Accel Base Sens mode. |
| Mean Block Score | Mean score over repeated blocks. |
| Block Score Standard Error | Uncertainty in the repeated block score. |
| Blocks / Stages | Evidence volume. |
| Within One Standard Error | Whether the candidate is inside the current one-standard-error comparison set. |
| Flick Trials / Hits / Hit Rate | Flick evidence. |
| Median Flick Movement Time | Median time for the primary flick. |
| Micro Trials / Hits / Hit Rate | Micro evidence. |
| Median Micro Movement Time | Time spent moving during Micro. |
| Median Micro Settle Time | Time to settle after Micro movement. |
| Mean Micro Click Error (target radii) | Normalized click error. |
| Micro Overshoots | Existing task-level Micro overshoot count. |
| Flick Replay Overshoots / Undershoots | Replay path classifications. |
| Micro Replay Overshoots / Undershoots | Replay path classifications. |
| Replay Frames Analyzed | Number of timeline samples used by the replay path analyzer. |
| Median Flick Over / Under Depth | Median angular depth beyond / short of the target edge, in degrees. |
| Median Micro Over / Under Depth | Median angular depth beyond / short of the target edge, in degrees. |
| Replay Start Time | Start of the candidate's first recorded attempt in the run. |
| Tracking Frames | Number of Tracking frames analysed. |
| Tracking On Target % | On-target share. |
| Mean Tracking Angular Error | Mean target-relative angular error. |

## 6.2 Overall Raw Accel Sens Finder result

- Starting Base Sens
- Recommended Base Sens
- Best Observed Base Sens
- Near-Best Range Minimum / Maximum
- All Tested Base Sens values
- Competitive Base Sens values
- Change Percentage
- Confidence
- Aborted / Abort Reason
- Confirmed / Confirmation T
- Search Steps
- Decisive Steps
- Direction Flips
- At Search Limit
- Micro Enabled
- Short Protocol
- Flick Best Base Sens
- Micro Best Base Sens
- Aiming Style: Wrist / Hybrid / Arm
- Usable Mousepad Width
- Overall Minimum / Maximum Base Sens
- Initial Minimum / Maximum Base Sens

## 6.3 Pair comparison

- Sens A / Sens B
- Suggested Base Sens
- Winner
- Strength
- T Statistic
- Difference
- Standard Error
- Flick T / Micro T / Tracking T
- Has Micro
- Confidence
- Aborted
- Flick Median Time A / B
- Flick Hit Percentage A / B
- Micro Settle A / B
- Micro Hit Percentage A / B
- Tracking On Target Percentage A / B

**Boundary:** this currently tunes Base Sens while keeping the imported Synchronous profile and DPI fixed. The fact that Sync Speed, Motivity, Gamma and Smooth are stored does not mean they have been independently tested or optimized.

---

# 7. Raw Accel tuning experiment records

## 7.1 Block result

- Block Index
- Stage Index
- Blind Label
- Base Sens
- Tracking On Percentage
- Mean Angular Error
- Mean Target Radius
- Mean Flick Movement Time
- Flick Sample Count
- Micro Sample Count
- Micro Settle Time
- Micro Overshoot Count
- Micro Exit Count
- Composite Score
- Mirrored Condition

## 7.2 Stage result

- Step
- Confirm / Compare flags
- Centre
- Half Width
- Sens 0 / Sens 1
- Winner
- Difference
- Standard Error
- T Statistic
- Flick / Micro / Tracking T
- Accuracy
- Flick N0 / N1
- Micro N0 / N1
- Tracking N0 / N1

## 7.3 Future independent acceleration experiments

These are **new experiment dimensions**, not existing results:

| Parameter under test | Variables to hold fixed | Evidence to compare |
|---|---|---|
| Sync Speed X | Base Sens, Y profile, DPI, all other X settings | Speed-band response, Flick / Micro / Tracking, Replay path |
| Sync Speed Y | Base Sens, X profile, DPI, all other Y settings | Vertical response, pitch error, overshoot / undershoot |
| Motivity X / Y | Sync Speed, Gamma, Smooth, Base Sens | Curve response by speed band and task |
| Gamma X / Y | Sync Speed, Motivity, Smooth, Base Sens | Response curve shape and movement precision |
| Smooth X / Y | Other axis / curve values, Base Sens, DPI | Start latency, peak speed, braking, jitter and settle |
| Gain / Velocity | All values except the mode being compared | Applied response by speed band |
| Domain X / Y | Curve parameters, Base Sens | Axis response and anisotropy |
| Range X / Y | Curve parameters, Base Sens | Horizontal / vertical gain difference |
| Combined / By Component | Same source profile values where mathematically comparable | Vector response for diagonal movement |
| Input Speed Cap | Other profile values | Saturation behaviour at high movement speeds |
| Input / Scale / Output half-life | Other profile values | Dynamic response lag and stability |

A valid tuning result needs randomized / balanced trial order, recorded profile snapshots per block, repeated samples, uncertainty, and the same replay-backed scoring for every condition. A theoretical curve alone is not proof of improved player performance.


## 7.4 Target-relative analysis fields for the Synchronous Settings Finder

These fields extend the existing per-frame target-relative data into candidate-level evidence. They are **not all implemented in the Raw Accel Settings Finder score yet**. A value marked [DERIVED] can be computed from existing samples, but still needs an analyzer and validation. [PLANNED] means the test protocol or capture schema must be extended.

### Target geometry and acquisition

| Proposed field | Status | Intended meaning |
|---|---|---|
| Normalized Crosshair Error | [DERIVED] | Target-centre angular error divided by current angular target radius. |
| Target Edge Margin | [DERIVED] | Target angular radius minus centre error; positive inside the angular boundary. |
| Centre / Edge Occupancy | [DERIVED] | Distribution of samples by normalized radial distance from target centre. |
| Along-axis Residual | [DERIVED] | Signed target-relative error projected onto the initial start-to-target approach axis. |
| Cross-track Residual | [DERIVED] | Target-relative error perpendicular to the approach axis. |
| First Target Entry Time | [DERIVED] | First timestamp at which the view ray enters the active target. |
| First Centre Crossing Time | [DERIVED] | First crossing of the target-centre plane along the approach axis. |
| Stable Acquisition Time | [DERIVED] | First entry followed by a task-defined uninterrupted in-target dwell. |
| On-target Dwell / Longest Dwell | [DERIVED] | Total and longest continuous time inside the target. |
| Exit / Re-entry Count | [DERIVED] | Number of target boundary exits and reacquisitions during one attempt. |
| Click / Endpoint Residual Vector | [DERIVED] | Two-dimensional angular error at click / task termination. |
| Final Edge Margin | [DERIVED] | Signed distance from the target boundary at click / termination. |

### Movement path and correction quality

| Proposed field | Status | Intended meaning |
|---|---|---|
| Along-axis Overshoot Depth | [DERIVED] | Amount the crosshair passes beyond the far edge along the target approach axis. |
| Undershoot Depth | [DERIVED] | Remaining along-axis distance before the near edge. |
| Cross-track Miss Distance | [DERIVED] | Perpendicular miss distance independent of along-axis overshoot. |
| Centre Crossing Count | [DERIVED] | Number of meaningful crossings through the target-centre plane. |
| Angular Path Length | [DERIVED] | Cumulative camera / crosshair angular travel over a trial. |
| Path Efficiency | [DERIVED] | Net angular displacement divided by cumulative path length over the same interval. |
| Cross-track Path Deviation | [DERIVED] | Accumulated deviation from the direct target approach axis. |
| Peak Angular Speed / Time-to-Peak | [DERIVED] | Maximum camera angular velocity and its time from movement onset. |
| Braking Onset / Stopping Distance | [DERIVED] | Sustained deceleration start and angular distance travelled before stopping. |
| Correction Count / Correction Efficiency | [DERIVED] | Distinct post-initial movements and whether each reduces target-relative error. |
| Target Re-entry (TRE) | [DERIVED] | Number of enter → exit → re-enter events per target attempt. |
| Task-Axis Crossing (TAC) | [DERIVED] | Meaningful crossings of the ideal start-to-target axis. |
| Movement Direction Changes (MDC) | [DERIVED] | Meaningful along-axis direction changes during acquisition. |
| Orthogonal Direction Changes (ODC) | [DERIVED] | Meaningful cross-track direction changes during acquisition. |
| Movement Variability (MV) | [DERIVED] | Spread of path samples around their mean cross-track offset. |
| Movement Error (ME) | [DERIVED] | Mean absolute cross-track deviation from the target approach axis. |
| Movement Offset (MO) | [DERIVED] | Signed mean cross-track deviation / directional path bias. |

### Tracking and jitter

| Proposed field | Status | Intended meaning |
|---|---|---|
| Normalized Tracking Error Median / RMS / P95 | [DERIVED] | Distribution of target-relative angular error normalized by target radius. |
| Target-relative Jitter RMS / P95 | [PARTIAL] | High-frequency residual error while tracking, in degrees and target radii. |
| Jitter Band Power / Dominant Frequency | [PARTIAL] | Frequency-domain tracking-error energy when timestamps and sampling rate support the analysis. |
| Target Direction Reversal Response | [DERIVED, PLANNED] | Error and crosshair response before / after known target direction changes. |
| Tracking Lag / Lead | [DERIVED, PLANNED] | Target-relative phase / time lag or anticipation, evaluated on validated target motion. |
| Physical Pre-driver Jitter | [PLANNED] | Device-side input variation measured before Raw Accel; never inferred from game-side deltas. |

### Target strata and statistical quality

| Proposed field | Status | Intended meaning |
|---|---|---|
| Target World Distance | [PLANNED] | Actual game-space distance to the target for near / medium / far strata. |
| Angular Target Radius / Movement Amplitude | [RECORDED] | Apparent target size and start-to-target angular distance. |
| Direction Stratum | [DERIVED] | Horizontal, vertical and diagonal target approach group. |
| Valid Sample Ratio / Timestamp Gap Count | [DERIVED] | Proportion of usable samples and count of intervals that invalidate derivative / jitter metrics. |
| Effective Target Width | [DERIVED] | Endpoint spread projected onto the task axis over a comparable sequence. |
| Effective Amplitude / Effective Index of Difficulty | [DERIVED] | Actual movement amplitude and task difficulty based on selection coordinates. |
| Sequence Throughput | [DERIVED] | Effective index of difficulty divided by movement time, calculated over a sequence rather than a single trial. |
| Holdout Layout / Seed Identity | [PLANNED] | Identifier for target sequences reserved for independent confirmation rather than parameter fitting. |

### Interpretation constraints

- The current live Raw Accel Sens Finder captures game-observed target-relative geometry, not verified physical hand movement.
- Jitter derived from current frame samples describes target-relative / game-observed output stability. It is not proof of raw sensor jitter or physical hand tremor.
- Spectral metrics require valid monotonic timestamps, a sufficient sample rate, appropriate resampling or irregular-sample handling, and sample-gap quality gates.
- Target world distance must not be inferred from angular radius alone. Record it explicitly for the dedicated near / medium / far test design.
- A theoretical Raw Accel curve, a derived effective sensitivity, and measured player performance are separate evidence layers and must remain separately labelled.



## 7.5 Synchronous response-curve analysis fields

These fields describe the theoretical Raw Accel response and the player's observed task outcomes. They must remain separate data groups.

### Theoretical curve descriptors

| Proposed field | Status | Intended meaning |
|---|---|---|
| Input Speed | [DERIVED] | The input-speed value supplied to the theoretical driver curve, with its unit and normalization state attached. |
| Output Velocity | [DERIVED] | The theoretical output-speed magnitude for the given input speed and selected profile. |
| Effective Sensitivity | [DERIVED] | Output velocity divided by input speed. |
| Actual Gain | [DERIVED] | Derivative of output velocity with respect to input velocity. Do not equate this with the selected Synchronous curve when Gain is OFF. |
| Response Elasticity | [DERIVED] | Dimensionless \(d\ln F / d\ln v\), describing percentage output-velocity change per percentage input-speed change. |
| Transition Progress | [DERIVED] | Normalized position between the low and high Synchronous response limits. |
| Transition Occupancy | [DERIVED, PLANNED] | Share of verified input-speed samples falling in low, transition and high response regions. |
| Transition Width / Steepest Region | [DERIVED] | Input-speed span and speed location of the strongest theoretical transition. |
| Response Curvature | [DERIVED] | Local change in actual Gain / response elasticity over log input speed; a model descriptor, not a direct player metric. |
| Curve Exposure by Task | [DERIVED, PLANNED] | Distribution of verified input-speed ratios relative to Sync Speed, stratified by Flick, Micro, Tracking, braking and correction phases. |
| Candidate Curve Snapshot | [RECORDED] | Exact imported settings plus generated output-velocity, sensitivity and Gain curves for that candidate. |

### DPI provenance and speed-unit resolution

| Proposed / existing field | Status | Intended meaning |
|---|---|---|
| Game Settings DPI | [RECORDED] | Configured DPI read from the game's settings. In the current Raw Accel Sens Finder path this is Main.I.Settings.Dpi. |
| Game DPI Source / Validity | [DERIVED] | Provenance and validity of the value supplied by the game; it is not proof of hardware-probed sensor CPI. |
| Raw Accel Default Device DPI | [RECORDED] | DPI-normalization value in the settings.json default-device configuration. |
| Raw Accel Matched Device DPI | [RECORDED] | DPI-normalization value associated with the resolved device entry. |
| Resolved DPI Normalization State | [DERIVED, PLANNED] | Whether the actual matched device's input-speed unit is counts/ms or normalized inches/second. Must remain unknown if device assignment is ambiguous. |
| Resolved Raw Accel Device Identity | [PARTIAL] | Device identity and assignment source used to resolve the settings profile / DPI normalization. |
| Sync Speed Candidate Unit | [DERIVED] | The unit for every Sync Speed candidate after resolving device normalization. |
| Game DPI / Raw Accel DPI Consistency | [DERIVED, PLANNED] | Warning when game-configured DPI and Raw Accel's normalization configuration disagree or cannot be reconciled. |

DPI rules:

- Use Game Settings DPI automatically; do not prompt for the same value again.
- Keep Game Settings DPI separate from Raw Accel Device DPI normalization.
- Do not silently assume a default DPI when the Game Settings value is invalid.
- Do not apply the proportional physical-DPI conversion when Raw Accel already normalizes the matched device to the 1000-DPI reference domain.
- Record the source and unit on every candidate and session so old results remain interpretable if the user's DPI configuration changes.

### Verified input-speed distribution

| Proposed field | Status | Intended meaning |
|---|---|---|
| Pre-driver Speed P10 / P25 / P50 / P75 / P90 / P95 / P99 | [PLANNED] | Quantiles of verified pre-driver input speed, separately by task / phase. |
| Speed Ratio Quantiles | [DERIVED, PLANNED] | Quantiles of input speed divided by the matching Sync Speed. |
| Low / Transition / High Curve Exposure | [DERIVED, PLANNED] | Fraction of intentional movement samples in each normalized curve region. |
| Flick / Micro / Tracking Speed Distribution | [DERIVED, PLANNED] | Per-task input-speed distributions, including separate tracking reversal and braking phases. |
| Input-speed Reconstruction Confidence | [DERIVED, PLANNED] | Trust score / status based on device mapping, time source, matched sample count, replay match quality and skipped samples. |

Do not calculate these distributions from game-side AppliedDeltaMagnitudePerSecond and label them physical hand speed. That value is post-driver / game-observed and may include aggregation by frame timing.

## 7.6 Recommendation diagnosis and experiment-quality fields

| Proposed field | Status | Intended meaning |
|---|---|---|
| Baseline Profile Snapshot | [RECORDED] | The player's starting, manually confirmed profile and associated settings context. |
| Candidate Profile Snapshot | [RECORDED] | Profile values for the specific candidate / block. |
| Fixed-Variable Verification | [DERIVED, PLANNED] | Check that all values except the intended test parameter remained identical. |
| Candidate Order / Familiarization State | [PLANNED] | Condition ordering and whether the candidate received its standard warm-up. |
| Diagnostic Pattern ID | [DERIVED, PLANNED] | The observed combination of task-specific symptoms used to generate possible causes. |
| Candidate Cause List | [DERIVED, PLANNED] | Plausible parameter explanations and the evidence supporting / contradicting each. |
| Parameter Interaction Flag | [DERIVED, PLANNED] | Indicates where Domain, Range, Motivity, Gamma, Smooth, Gain, output scale or input mode may confound interpretation. |
| Pareto Status | [DERIVED, PLANNED] | Whether a candidate is dominated across the declared performance objectives. |
| Practical Effect Size | [DERIVED, PLANNED] | Magnitude of improvement / regression relative to baseline and predefined meaningful thresholds. |
| Holdout Validation Result | [DERIVED, PLANNED] | Performance on target seeds / layouts not used for candidate selection. |
| Comfort / Confidence / Fatigue Rating | [RECORDED, PLANNED] | User-reported secondary experience measures; never merged silently into objective aim performance. |
| Recommendation Confidence / Reason | [DERIVED, PLANNED] | Confidence level, sample count, uncertainty, evidence and unresolved alternatives accompanying the suggested setting. |


---

# 8. Native session report and data quality

Every saved session report can carry the following top-level information:

- Schema Version
- Session ID
- Mode Key / Name / Session Kind
- Started UTC
- Status / Duration
- Starting Sensitivity
- DPI / configured Polling Rate
- Sensitivity Source
- User-selected Raw Accel profile name
- User-configured Raw Accel Base Sens
- Replay file path
- Full Raw Accel profile snapshot
- Raw Accel search result / pair comparison
- Raw Accel telemetry file path
- Raw Accel style and mousepad limits
- Minimum / Maximum Base Sens windows
- Native Data Quality summary
- Input Stream Correlation summary
- Camera Response summary
- Target Performance summary
- Input Movement summary
- Camera Path Model summary
- Sens Finder Performance summary
- Limitations

## 8.1 Data Quality

- Frame Count
- Applied Input Event Count
- Raw Input Event Count
- Dropped Applied Input Events
- Dropped Raw Input Events
- Distinct Raw Input Devices
- Raw Input Capture Status / Message
- Raw Input Callback Errors
- Raw Input Read Errors
- Has Camera Samples
- Has Target Performance Samples
- Has Post-Driver Raw Input
- Pre-Driver Physical Input Available
- Raw Accel Driver Curve Replay Available

## 8.2 Stream correlation

- Available
- Raw Input Bins
- Applied Input Bins
- Shared Bins
- Best Lag Milliseconds
- Horizontal Pearson Correlation
- Vertical Pearson Correlation
- Multiple Physical Devices
- Status

## 8.3 Camera response

- Horizontal / Vertical Sample Counts
- Expected Degrees per Count
- Observed Yaw / Pitch Degrees per Count
- Horizontal / Vertical Mean Absolute Error
- Horizontal / Vertical Root Mean Square Error
- Transform Consistent
- Status

## 8.4 Target performance

- Episode Count
- Focus Frames
- On Target Percentage
- Mean / RMS / P95 Angular Error
- Mean Normalized Angular Error
- Median Final Residual Error
- Median Acquisition Time
- Approach Direction Reversals
- Stable Settle Episodes
- Overshoot / Undershoot Proxy Episodes
- Shots / Hits / Misses / Hit Rate
- Short / Medium / Long target-range breakdowns

The range breakdown carries the same core fields: Episode Count, On Target %, Mean / RMS / P95 Error, Normalized Error, Final Residual, Acquisition Time, Reversals, Stable Settle, Over / Under Proxy, Shots, Hits, Misses, Hit Rate.

## 8.5 Input movement

- Sample Count
- Horizontal Travel Counts
- Vertical Travel Counts
- Vector Path Counts
- Horizontal Direction Reversals
- Vertical Direction Reversals
- Status

## 8.6 Camera path model (X and Y separately)

- Sample Count
- Minimum / Maximum Speed Counts per Second
- Distinct Log-Speed Bands
- Mean Normalized Gain
- Preferred Model
- Constant Model BIC
- Smooth Log-Speed Model BIC
- Slope per Log-Speed
- Sufficient Data
- Driver Curve Identifiable
- Status

These are estimates from the observable input/camera path. They must not be called the true Raw Accel driver curve unless the driver-level input/output streams are available and verified.

---

# 9. Generic Run Analysis metrics

These are the current metric keys emitted or consumed by the run analysis / coach pipeline. Some normalized share fields are derived from raw counts and should retain their sample counts alongside them.

## 9.1 Flicking and precision

| Metric key | Meaning |
|---|---|
| run.secs | Run duration. |
| sensfinder.sens | Sens value attached to a standard run. |
| flick.n | Flick trial count. |
| flick.n5 | Flicks of at least 5 degrees. |
| flick.amp_deg | Flick amplitude. |
| flick.r_deg | Target angular radius. |
| flick.n_prim | Valid primary flick count. |
| flick.mt_ms | Median primary movement time. |
| flick.peak_dps | Median peak angular speed. |
| flick.peak_cms | Median peak cm/s estimate. |
| flick.end_err_pct | Endpoint error percentage. |
| flick.perp_deg | Perpendicular path error. |
| flick.curv | Curvature. |
| flick.eta_p | Primary path efficiency. |
| flick.end_y_deg | Mean vertical endpoint error. |
| flick.n_low | Flicks ending low. |
| flick.n_over / flick.n_under | Overshoot / undershoot count. |
| flick.n_off | Off-target endpoint count. |
| flick.mean_overshoot_deg | Mean overshoot depth in degrees. |
| flick.mean_overshoot_pct | Mean overshoot as a percentage of flick distance. |
| flick.mean_undershoot_deg | Mean undershoot depth in degrees. |
| flick.gain | Mean movement gain on stationary targets. |
| flick.gain_small / flick.gain_large | Gain split by small / large flick amplitude. |
| flick.n_small / flick.n_large | Small / large flick sample counts. |
| flick.anticip | Anticipatory starts. |
| flick.onset_n / flick.onset_ms | Valid onset sample count and median onset time. |
| flick.n_hit | Static target hit count used for timing / correction metrics. |
| flick.nc | Average correction count. |
| flick.tc_ms | Median settle time. |
| flick.dwell_ms | Median time on target before click. |
| flick.eta | Overall path efficiency. |
| flick.ttk_ms | Median time-to-kill / hit component. |
| flick.n_corr | Correction movement count. |
| flick.corr_amp_deg / flick.corr_amp_r | Correction amplitude in degrees / target radii. |
| flick.mt_ref_ms | Fitts reference movement time. |
| flick.fitts_b | Fitts slope parameter. |
| flick.misses | Miss count. |
| flick.premature / flick.premature_dps | Premature shot count and median aim speed at those shots. |
| flick.snap / flick.snap_err_deg | No-micro shot count and median error. |
| flick.n_first / flick.first_hits | First-shot count / hits. |
| flick.shot_err_deg / flick.shot_err_r | First-shot error in degrees / target radii. |
| flick.precision_deg | Standard deviation of first-shot angular error. |
| flick.ttk_hit_ms | Median time to hit. |
| flick.fsh_pct | First-shot hit percentage. |
| flick.overshoot_share / flick.under_share | Share of off-target endpoints classified as over / under. |
| flick.snap_share / flick.premature_share | Share of misses classified as no-micro / premature. |
| flick.low_share | Share of flicks ending low. |

Head-sized target subset: head.n_first, head.first_hits, head.fsh_pct, head.n_hit, head.tc_ms, head.nc.

## 9.2 Tracking

- track.secs
- track.ontarget
- track.ontarget_tier
- track.vdrift_deg
- track.r_deg
- track.tau_ms
- track.tau_corr
- track.jitter
- track.lag_deg
- track.lag_r
- track.lag_all_deg
- track.reversals
- track.reacq_ms
- track.overrun_deg
- track.overrun_r
- track.overrun_excess_deg

## 9.3 Crosshair placement

- xhair.n
- xhair.pitch_deg
- xhair.pitch_abs_deg
- xhair.below
- xhair.below_pct
- xhair.gated
- xhair.nh
- xhair.err_deg
- xhair.err_ref_deg
- xhair.h_deg
- xhair.on_head
- xhair.on_head_pct

## 9.4 Movement

- move.stops
- move.counter
- move.counter_pct
- move.stop_ms
- move.shots
- move.moving
- move.moving_shot_pct
- move.early
- move.early_shot_pct
- move.moving_speed

## 9.5 Spray

- spray.n
- spray.v
- spray.v_abs
- spray.h
- spray.delay_n
- spray.delay_ms

## 9.6 Reaction, flash, speed and clutch

| Group | Metric keys |
|---|---|
| Reaction | react.n, react.ms, react.early |
| Flash | flash.n, flash.dodge_pct, flash.flashed_pct, flash.turn_n, flash.turn_ms, flash.dodge_tier |
| Speed | speed.n, speed.score_min, speed.tier |
| Clutch | clutch.n, clutch.glides, clutch.overflicks, clutch.glide_pct, clutch.mt90_ms, clutch.track_secs, clutch.track_on |

---

# 10. Replay / engagement data

## 10.1 Standard timeline (.vtt)

- Mode / Tier / Sens / DPI
- Weapon / Map
- Timestamp / Duration / FOV / Zoom Sens Multiplier
- Per-frame time, yaw, pitch, DX, DY
- Focus ID, target-relative yaw / pitch, target radius
- Player speed and state flags
- Per-shot time, yaw / pitch, hit zone, focus ID, target-relative error, radius, speed, accuracy
- Timed events and numeric event payloads

## 10.2 3D Rewind sidecar (.vtr)

- Replay Header: Mode, Map Key / Hash, Weapon, Enemy Color, Target Style, App Version
- Exact extra range solids / geometry
- Viewmodel, left-handed state, outlines, replay support
- Player samples: time, eye position, focus point, zoom, ADS blend, reload progress, blind strength, player state bits
- Bot tracks: entity ID / variant, spawn / end time, feet position, velocity, facing, aim pitch, crouch / grounded / visible / aiming flags
- Target tracks: entity ID, spawn / end time, world position, radius, visible / hot / flash flags
- Replay events: bot hit / death / shoot, player shot, weapon switch
- Timeline duration and recording support status

**Sampling:** player frames are represented in the .vtt stream at the game's frame rate. 3D entity tracks are decimated to about 60 Hz with additional samples at discontinuities / state changes. The high-rate .vtt path is the source for frame-level aim error; the .vtr is the world-space visual reconstruction.

## 10.3 Insight / What to Fix link

Current per-engagement TrialInfo fields:

- Target / bot ID and type
- Static / moving / predictable flags
- Hit / head / first-shot state
- Target appearance time
- Flick onset time
- Primary flick end time
- First on-target time
- First shot time
- Hit time
- Engagement end time
- Flick amplitude / target radius / screen direction
- Gain
- Over / Under flags
- Correction count
- First-shot error in target radii

Current Moment fields:

- Start time
- End time
- Diagnosis / event code
- Display label
- Associated trial index

TTK breakdown:

- Sample count
- React ms
- Flick ms
- Settle ms
- Click ms
- Total ms

Scatter-shot data:

- X / Y in target radii
- Hit Zone / Hit or Miss
- Time
- Moving / stationary state

The intended What to Fix relationship is **diagnosis → affected runs → moments → exact replay segment → before/after tuning comparison**. A problem card must not claim that a setting caused an error unless the captured evidence and controlled experiment support that conclusion.

---

# 11. Current What to Fix diagnosis IDs

These are the diagnosis identifiers present in the current code. They describe skill / execution problems; they are not all proof of a sensitivity or acceleration fault.

| ID | Meaning |
|---|---|
| OVERFLICK | Flick travelled past the stationary target. |
| UNDERFLICK | Flick stopped short of the target. |
| NO_MICRO | Shot fired straight after the primary flick without correction. |
| SLOW_MICRO | Micro correction / settle stage was slow or fragmented. |
| PREMATURE | Shot occurred while the crosshair was still moving. |
| HESITATE | Player remained on target before clicking. |
| GLIDE | Large turn was a slow glide rather than a fast flick. |
| CURVED | Primary flick path was curved / inefficient or ended low. |
| SLOW_START | Delay before the first movement toward the target. |
| SLOW_REACT | Reaction test or target reaction time was slow. |
| TRACK_BEHIND | Aim trailed the moving target. |
| TRACK_OVERRUN | Aim carried too far when the target changed direction. |
| JITTER | Aim path had excessive small oscillations. |
| SLOW_REACQ | Slow reacquisition after a target reversal. |
| XHAIR_LOW | Crosshair placement was vertically low. |
| XHAIR_WIDE | Crosshair placement was too far horizontally from the angle. |
| RUN_GUN | Shots were fired while moving. |
| CLUMSY_MOVE | Stopping / movement timing was poor. |
| SPRAY_VERT | Vertical spray control error. |
| SPRAY_HORIZ | Horizontal spray control error. |
| FLASH_SLOW | Slow turn-away / response to a flash. |

Each diagnosis can include:

- Diagnosis ID, skill, severity, title
- Evidence text and measured values
- Explanation / likely reasons
- Suggested fixes and recommended drills
- Sample count
- Possible / early-signal flag
- Importance weight
- SensFix flag and any sensitivity-related note

---

# 12. Replay archive and retention

The replay archive is intended to be the permanent source of run history:

- Every non-Demo live session writes a .vtt timeline when enough frames exist.
- Every non-Demo 3D session starts the 3D recorder, regardless of Career / Stats participation.
- 2D-only drills retain their .vtt timeline and open in the 2D Rewind view; they do not fabricate a 3D world.
- 3D-capable sessions additionally write a .vtr sidecar.
- Career / Coach telemetry keeps its existing path so old Coach / Stats links continue to work.
- Non-Career sessions use the universal telemetry/replays archive.
- Legacy Sens Finder recordings in telemetry/sensfinder-replays remain discoverable.
- Session analysis .json.gz and .analysis.json report pairs are retained with the replay history; the automatic 200-session pruning limit is disabled.
- The Replays screen reads headers first and loads full frame / world data only when a replay is opened.
- Sens Finder Test Log retains a replay action per candidate; the candidate's replay starts at that candidate's recorded trial time when available.

**No automatic count-based retention is applied to the new replay / session archive.** This uses disk space indefinitely. A future storage-management control must be explicit, must show the expected disk impact, and must never silently delete a replay that a report still references.

---

# 13. Measurement caveats and values that must not be fabricated

1. Configured DPI and polling rate are user inputs, not hardware read-back.
2. Current WM_INPUT capture is passive and may be post-driver; it is not a verified pre-Raw-Accel physical input stream.
3. Current Applied DX / DY is the movement delivered to the game, not raw HID counts.
4. Current Applied Delta Magnitude / Second is an observed game-input rate, not physical hand speed.
5. The imported profile snapshot does not prove which kernel-driver profile is active. Manual confirmation is different from automatic verification.
6. The current Raw Accel Sens Finder optimizes Base Sens while holding the imported Synchronous profile and DPI fixed.
7. Flick / Micro Replay over- and undershoot are meaningful against stationary targets. Tracking is continuous: it should use on-target, lag, jitter, reversal, and reacquisition metrics rather than a single Flick-style label.
8. Session-level target over / under values are conservative episode proxies; they must remain distinct from replay-path classifications and angular depths.
9. A theoretical Raw Accel multiplier curve is not an observed driver multiplier.
10. A recommended setting must come from a tested candidate / controlled comparison, not from a label or correlation alone.

---

# 14. Decisions still needed before UI / optimizer design

This catalog intentionally leaves placement and interpretation decisions open for review:

- Which profile parameters should appear in the main report versus advanced details?
- Which acceleration parameters should be tuned first: Sync Speed, Motivity, Gamma, Smooth, Gain / Velocity, Domain / Range, or the combined-mode settings?
- Should X and Y be optimized independently, or should the first experiment compare whole-profile conditions?
- Which Replay metrics are primary objectives, and which are explanatory diagnostics?
- How should Flick, Micro, Tracking, and directional / speed-band results be weighted in a final recommendation?
- What minimum sample size and uncertainty should be required before a What to Fix card recommends a Sens / acceleration change?
- Which raw values should be exported per trial, per block, per stage, and per full session?

No new optimizer behaviour is specified by this file. It is a shared inventory for deciding those questions before implementation.

## 15. Raw Accel Synchronous Finder implementation coverage (prototype, 2026-12-31)

This remains a constrained implementation of the Synchronous Settings Finder design. The authoritative mathematical definitions and experiment decisions remain in [the Synchronous textbook](docs/sensfinder-rawaccel-syncronous.md). A value is not a measured metric merely because its field exists; unavailable data must stay null / unavailable and its source must remain explicit.

Implemented and captured in schema-3 Synchronous run history:

- **Discrete target-relative trials:** time-stamped crosshair-minus-target yaw/pitch error, angular target radius, world distance, click state and collider-hit state, target amplitude, direction and marginal strata. Raw trial samples are retained with the derived analysis.
- **Target geometry:** normalized angular error, angular edge margin, on-target ratio/dwell, entry/exit/re-entry, centre crossing, onset/entry/click timing, along-axis overshoot, endpoint underreach, cross-track miss, path length / net displacement / efficiency, correction and direction-change counts, movement variability/error/offset, peak angular speed, braking and stopping distance.
- **Acquisition:** Flick spawn-to-click; separate first entry, movement onset, first entry to click, dwell and stable acquisition. The current stable-acquisition threshold is 80 ms for Flick only; Micro / Tracking stable dwell remains unavailable pending task-specific rules.
- **Task design / strata:** deterministic balanced marginal target distance, angular size, amplitude and eight-direction categories for Flick/Micro; per-dimension marginal summaries. This is not a full factorial design.
- **Tracking:** timestamped yaw/pitch target-relative error and velocity, target reversal error, yaw/pitch reversal count, crosshair response lag/lead, reacquisition, normalized error mean/RMS/P95, and a game-observed high-frequency residual RMS/P95.
- **Spectrum:** one-sided FFT of scalar target-relative residual magnitude, returned only when sampling regularity and minimum duration/sample-count gates pass. It is not physical hand jitter and does not infer hardware / physiological frequency bands.
- **Fitts:** sequence-level throughput by task and angular-size condition only, requiring at least five successful comparable selections; effective width uses the SD of signed terminal crosshair error projected onto the approach axis relative to target centre (without adding initial amplitude), with effective amplitude, effective index of difficulty and movement time.
- **Statistics:** independent-session t interval, Welch candidate-minus-baseline interval and independent Cohen's (d), each withheld until at least three valid sessions exist in both relevant conditions. The six predeclared holdout guardrails use Bonferroni-adjusted 95% family-wise intervals; any unresolved interval (including one crossing the harmful direction) blocks a candidate recommendation. Three is a reporting floor, not statistical power. A normal-approximation planning helper requires explicit pilot SD, smallest meaningful difference, family-wise alpha, target power and comparison count; it does not choose these values for the user.
- **Experimental recommendation:** independent baseline and candidate screening sessions, matched baseline/winner holdouts, regression checks based on whether a 95% interval lies wholly in the harmful direction, and a clear distinction between “no resolved regression” and equivalence.
- **Three-layer diagnosis:** theoretical curve/profile, measured gameplay outcomes, and experiment context / telemetry limitations with one-variable follow-up hypotheses.

Still unavailable / not implemented:

- Verified live pre-driver raw-HID input speed, physical hand-speed quantiles, curve-exposure percentages or sensor-level jitter.
- Automatic profile-order randomization/counterbalancing across ABBA/BAAB sessions, warm-up and fatigue/rest scheduling.
- User-approved smallest meaningful effect, pilot-derived variance, alpha/power and a pre-registered stopping / confirmation protocol. A sample-size planning helper exists, but no numerical sample size is authoritative until those values are approved.
- Persisted candidate-profile order counterbalancing (ABBA/BAAB or equivalent), warm-up / familiarization and rest/fatigue scheduling.
- Comfort, effort, confidence and fatigue self-report.
- Full target-distance × angular-size × amplitude × direction factorial cells and task-general stable-acquisition thresholds.
- Full By Component / unequal-axis calibration and Sync Speed × Motivity / Gamma × Smooth interaction sweeps.

**Interpretation limit:** all target-relative trajectories and Tracking jitter residuals are observed inside the game after the external driver may have transformed input. They cannot be relabelled as physical mouse motion or pre-driver HID data. A green deterministic checker validates implementation; it does not prove population-level aim improvement.
