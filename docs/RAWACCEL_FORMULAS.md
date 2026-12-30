# Raw Accel curve maths in ValTrainer

This document describes the Raw Accel mathematics now carried in the Godot game. It separates theoretical profile evaluation from measurements of the user's real mouse movement.

## 1. Data and trust boundaries

Every non-Demo run now snapshots the selected read-only Raw Accel profile from `settings.json` into the Replay metadata. If the run is Raw Accel Sens Finder, the Replay also points to its detailed `.ratt.json` sidecar.

The Replay-linked `.metrics.json` contains:

- The imported profile snapshot, including axis modes, Jump / Synchronous parameters, Domain / Range, output DPI ratios, speed cap and all three smoothing half-lives.
- The theoretical X/Y curve samples.
- The complete RunAnalysis metric dictionary.
- Per-frame observed input, camera kinematics, target error and normalized target error.
- Engagement-level trial details and issue moments.
- Native capture quality, stream correlation, camera response, target performance and Sens Finder candidate results.
- Raw Accel Sens Finder per-frame applied samples, events, blocks, trials, stages, search result and comparison result when the `.ratt.json` file exists.

**Important:** Godot's `InputEventMouseMotion.ScreenRelative` values may already have been transformed by Raw Accel. The game records those as *game-observed input*, not as pre-driver physical HID counts. The theoretical evaluator must not be fed post-driver values and then described as a measurement of the actual driver curve. The active kernel profile and device assignment are also not independently verified merely because a settings file was read.

## 2. Runtime boundary: no double processing

The runtime path is intentionally one-way:

```text
Windows / external driver pipeline (Raw Accel may filter here)
        |
        v
Godot InputEventMouseMotion.ScreenRelative
        |
        v
GameSession._Input
        |
        v
PlayerView.Look (game sensitivity / zoom mapping)
        |
        v
UpdateCamera
```

ValTrainer does not install, emulate, or reapply Raw Accel. The game consumes the mouse-motion delta received from Godot and maps it to the camera once. Since an external driver may already have transformed the stream, `ScreenRelative` is game-observed input, **not** a verified pre-driver HID delta.

`RawAccelCurveMath` is limited to pure theoretical evaluation of a selected profile's curve. It can answer questions such as how a configured multiplier changes across hypothetical speed ratios, or which parts of the curve may explain a player's tracking difficulty. It has no stateful packet processor and no API that accepts mouse deltas or emits replacement movement. Do not feed live `AppliedDx/AppliedDy` into the curve as pre-driver input, and do not use theoretical curve output to change camera movement.

The correct diagnostic interpretation is:

- **Observed performance:** read the game's resulting aim / camera / target-relative telemetry.
- **Profile explanation:** inspect the imported profile snapshot and evaluate theoretical curve multipliers at clearly labelled hypothetical speed ratios.
- **Recommendation:** correlate those two evidence sets to explain likely sensitivity behavior. A settings snapshot or theoretical curve is not proof of the driver's active profile or actual pre-driver hand motion.

This boundary is a hard architectural rule: the Raw Accel analysis path must never sit between `InputEventMouseMotion` and `PlayerView.Look`.

## 3. Jump curve

Let:

- (v) be the input speed presented to the curve after speed normalization and Domain weighting.
- (X) be Jump Input.
- (Y) be Jump Output.
- (S) be Smooth, in the range [0, 1].
- (g) indicate Gain mode.

The curve delta is (Delta = Y - 1). The smoothing rate used by the Jump sigmoid is

[
k = egin{cases}
0, & SX < 1 \
2pi/(SX), & SX ge 1
end{cases}
]

### LEGACY / Sensitivity curve

When (k=0), the multiplier is a step:

[
M_{J}(v) = egin{cases}
1, & v < X \
Y, & v ge X
end{cases}
]

When (k>0), it is a smoothed step:

[
M_{J}(v) = 1 + rac{Y-1}{1 + e^{k(X-v)}}
]

At the threshold (v=X), the smoothed curve is halfway between 1 and (Y).

### GAIN curve

Gain mode integrates the acceleration delta and divides it by speed:

[
M_{J,G}(v) = 1 + rac{1}{v}int_0^v left(M_{J}(u)-1ight),du
]

For (k=0) and (vge X), this reduces to

[
M_{J,G}(v) = 1 + (Y-1)rac{v-X}{v}
]

The S-shaped case uses the analytic antiderivative of the logistic step. The implementation uses stable exponential / logarithm branches to avoid overflow at very low or high speed.

### Jump reference points

- Below the threshold, LEGACY remains at 1 when Smooth is zero.
- At the smoothed threshold, the multiplier is the midpoint between 1 and Jump Output.
- At high speed, LEGACY approaches Jump Output.
- GAIN approaches Jump Output progressively; it does not jump immediately to the plateau.

## 4. Synchronous curve

Let:

- (m) be Motivity ((m>1)).
- (gamma) be Gamma ((gamma>0)).
- (s) be Sync Speed ((s>0)).
- (S) be Smooth ([0, 1]).
- (v) be input speed after Domain weighting.

Define

[
q = rac{gamma}{ln(m)}lnleft(rac{v}{s}ight)
]

and

[
p = egin{cases}
16, & S=0 \
0.5/S, & S>0
end{cases}
]

### LEGACY / Sensitivity curve

For the sharp / hard-clamped case (pge16),

[
M_{S}(v) = m^{operatorname{clamp}(q,-1,1)}
]

Thus the low-speed plateau is (1/m), the curve crosses 1 at Sync Speed, and the high-speed plateau is (m).

For the smoothed case (p<16),

[
M_{S}(v) =
m^{operatorname{sgn}(q)left(	anh(|q|^p)ight)^{1/p}}
]

This retains the logarithmic speed relationship while softening the transition.

### GAIN curve

Synchronous Gain uses the integrated LEGACY activation:

[
M_{S,G}(v) = rac{1}{v}int_0^v M_{S}(u),du
]

The upstream implementation computes this integral on a logarithmic lookup table from (2^{-3}) through (2^9), with eight intervals per octave, then linearly interpolates the integral and divides by speed. ValTrainer retains that table-based method instead of replacing it with a different approximation.

## 5. Domain, Range, vector mode and output order

### Domain

For input components (x,y), frame interval (Delta t), and configured device DPI (D), the normalized speed scale is

[
f_D = egin{cases}
1000/D, & D>0\
1, & D	ext{ is not configured}
end{cases}
]

The speed components before curve evaluation are based on (|x|f_D/Delta t) and (|y|f_D/Delta t), multiplied by Domain X/Y respectively.

### Input Speed Cap

A positive Input Speed Cap clamps the input-vector speed before Domain weighting. Zero means no configured cap. The hidden Raw Accel minimum input-speed floor is not exposed by the profile JSON; reports disclose that the default zero-floor assumption is being used.

### By Component mode

X and Y speeds are evaluated independently against their own axis curves and Range weights. Each component receives its own curve scale.

### Whole / Combined mode

The weighted input speed uses the configured Lp norm:

[
v = left((|x|D_X)^p + (|y|D_Y)^pight)^{1/p}
]

The max-norm branch is used for the high-norm setting. The directional reference angle is calculated from the input vector, and Range X/Y is interpolated by that angle:

[
R(	heta)=R_X+rac{2	heta}{pi}(R_Y-R_X)
]

One shared X curve is then applied to both output components. The Y curve is not an independent curve in Whole mode.

### Range

Range scales only the acceleration delta:

[
M_R = 1 + (M-1)R
]

A Range value of 0 disables the curve delta; 1 applies the curve unchanged; values above 1 amplify the delta.

### Output stage

After curve evaluation and the configured temporal smoothing stages, the output receives:

1. Output DPI scaling relative to input device DPI.
2. Y/X output ratio on the vertical component.
3. Left / Right output ratio on negative X movement.
4. Up / Down output ratio on negative Y movement.

The output DPI and directional-ratio values remain imported profile metadata. ValTrainer's in-game analyzer does not build an output vector or emulate this driver stage. It does not use these values to change camera movement.

## 6. Stateful smoothing

Raw Accel exposes three distinct half-life parameters; they are not interchangeable:

- **Input smoothing** operates on the normalized input-speed signal. The linear EMA keeps a trend state.
- **Scale smoothing** operates on the computed curve multiplier. It uses a simple EMA.
- **Output smoothing** operates on the output movement magnitude / components. It uses a linear EMA with a trend state.

For a half-life (h) and a time interval (Delta t), the base coefficient follows the half-life relationship

[
w = 2^{-1/h},quad
alpha(Delta t)=1-w^{Delta t}
]

The cutoff coefficient is derived from (1-sqrt{1-w}). Linear smoothing also maintains a trend estimate and damps that trend between updates. ValTrainer does not create or run these per-packet state machines. Their configured half-life values remain read-only profile metadata, and the plotted curve is an instantaneous theoretical curve rather than the driver's history-dependent live output.

A static curve graph deliberately excludes stateful smoothing: the same instantaneous input speed can produce a different smoothed result depending on the preceding movement history.

## 6. Per-run aim metric families

The same Replay-linked report stores the full metric dictionary produced by RunAnalysis and a per-frame time series. The families are:

| Family | What it measures |
|---|---|
| Flick & Micro | Movement amplitude/time, peak speed, path efficiency, curvature, perpendicular error, gain, endpoint error, overshoot/undershoot depth, correction count, settle, dwell, first-shot error and hit rate. |
| Head precision | First-shot outcomes, hit rate and settle / correction behaviour for head-sized targets. |
| Tracking | On-target time, angular lag, normalized lag, response time, jitter, reversals, reacquisition and overrun after target direction changes. |
| Crosshair placement | Horizontal/vertical error at target appearance, low placement share, on-head share and sample counts. |
| Movement | Stop timing, counter-strafe share, shots while moving, early shots after stopping and movement speed. |
| Spray | Vertical residual, absolute vertical residual, horizontal residual and pull-down delay. |
| Reaction | Reaction sample count, median response and early responses. |
| Flash | Dodge result, fully-flashed share and turn-away latency. |
| Speed / Clutch | Speed-drill score and tier; clutch glide, overflick, movement-time and tracking behaviour. |

### Overshoot / undershoot interpretation

Stationary-target Flick / Micro classification is based on the primary path crossing the far target edge or stopping before the near edge. The report keeps separate values for:

- Count of overshoots / undershoots.
- Share among off-target endpoints.
- Angular edge depth in degrees.
- Depth relative to original target distance.
- Sample count and Replay frame count.

Moving-target Tracking is not labelled with the same stationary-target rule. It uses lag, jitter, reversal, overrun and reacquisition metrics.

### Hover glossary

Rewind, Coach and Issues use the same RunMetricCatalog definitions. Hovering a technical metric shows its unit, calculation meaning, denominator / sample context and interpretation caveat.

## 7. What is measured versus theoretical

| Value | Current meaning |
|---|---|
| Raw Accel profile parameters | Read-only snapshot of the selected settings.json profile at run start. Active kernel-driver selection is not independently verified. |
| Theoretical multiplier curve | Result of the Jump / Synchronous formulas evaluated at a speed reference. Not an observed driver multiplier. |
| Game-observed Dx/Dy | Values delivered to Godot; may already be Raw Accel transformed. |
| Observed input speed | ScreenRelative delta divided by frame interval. Not physical hand speed. |
| Camera speed / acceleration / jerk | Derivatives of recorded camera yaw / pitch over time. These describe in-game aim response. |
| Actual physical pre-driver counts | Not available until a verified pre-driver capture source is connected. |
| Actual per-frame driver multiplier | Not claimed without matched physical input and driver output streams. |

Profiles with non-zero rotation / angle snapping, unsupported curve modes, or unavailable device-speed configuration must be marked as partially modelled rather than silently approximated. The current profile evaluator reports unsupported curve cases instead of inventing output values.
