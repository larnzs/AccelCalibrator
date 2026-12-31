# Raw Accel Synchronous Sens Finder — Research Notes

> Status: Research / design in progress. This document records the current model and hypotheses; it is not yet an implementation specification.
>
> File name intentionally follows the requested project spelling: `sensfinder-rawaccel-syncronous.md`. The Raw Accel mode itself is named **Synchronous**.

## 1. Goal and boundaries

Design a dedicated **Raw Accel Synchronous Settings Finder** that evaluates and recommends settings for the Synchronous acceleration profile.

The finder must not be confused with the ordinary Sens Finder:

- In this mode, in-game sensitivity is fixed at exactly **3.1818181818**.
- The finder must not vary the game sensitivity during trials.
- The experiment is about the behaviour of the external Raw Accel Synchronous profile and its settings.
- Raw Accel remains an external kernel-mode driver. ValTrainer must not implement, simulate, control, install, or reapply the driver input pipeline. The user changes driver settings externally; ValTrainer records the declared profile snapshot and the user's manual confirmation.
- **XY ratio** and **Rotation** are separate experimental dimensions and are out of scope for the initial Gain experiment. Keep them fixed between compared profiles.
- The initial focus is **Gain ON vs Gain OFF**. Other parameters such as Motivity, Gamma, Sync Speed, Smooth, Domain and Range must remain identical during this comparison.

## 2. Initial Gain recommendation

### 2.1 Working recommendation

The initial default recommendation for a Synchronous profile should be:

**Gain = ON**

This is a provisional product hypothesis informed by the user's practical experience:

- The user reports that Gain ON feels more consistent.
- The user estimates that this preference applies to roughly 90% of users, including themselves.
- With Gain OFF, the user reports a pronounced speed-up after crossing a perceived threshold, describing the mouse as being “shot into the air”.
- Gain ON is therefore the proposed default, while Gain OFF remains available for users whose measured results and preference support it.

The “90%” figure is an experience-based estimate, not a measured population statistic. It must not be presented in the UI or documentation as an established scientific result. The finder should validate the default through controlled comparisons and allow the user's own performance data to override it.

### 2.2 Important mathematical qualification

Gain OFF does **not** make the Synchronous multiplier mathematically infinite. The legacy Synchronous multiplier is bounded by the Motivity-controlled limits (before any additional Range scaling). With the usual positive Motivity parameter (m), the unscaled limits are:

\[
M_{min}=\frac{1}{m}, \qquad M_{max}=m
\]

For a smooth curve, the multiplier approaches these limits rather than becoming infinite.

The user's “mouse gets shot” description should be preserved as a report of perceived behaviour: the effective output can accelerate very sharply over a relatively narrow input-speed interval, which can feel like a sudden launch. This perceptual effect is not the same thing as a mathematically unbounded multiplier.

The distinction matters: **Gain ON changes the curve's interpretation and integrates/averages the legacy gain curve; it is not merely a generic temporal smoothing switch.**

## 3. Synchronous curve model

Let:

- (v) = effective input speed supplied to the Synchronous curve after the relevant input-speed and Domain processing;
- (s) = Sync Speed;
- (m) = Motivity;
- (gamma) = Gamma;
- (S) = Smooth;
- (M_L(v)) = legacy Synchronous sensitivity multiplier.

Define:

\[
q=\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\]

For the hard transition case:

\[
p=
\begin{cases}
16 & S=0\\
0.5/S & S>0
\end{cases}
\]

The legacy multiplier is:

\[
M_L(v)=
\begin{cases}
m^{\operatorname{clamp}(q,-1,1)} & p\geq16\\
m^{\operatorname{sgn}(q)\left(\tanh(|q|^p)\right)^{1/p}} & p<16
\end{cases}
\]

At the reference speed (v=s), (q=0), so:

\[
M_L(s)=1
\]

For the hard-clamped case, the transition boundaries are:

\[
v_{low}=s\,m^{-1/\gamma}, \qquad
v_{high}=s\,m^{1/\gamma}
\]

These expressions are useful for understanding where the multiplier reaches its lower and upper plateaus. They are not a substitute for evaluating the actual smooth curve when Smooth is nonzero.

### Parameter responsibilities

| Parameter | Role in the model | Experimental handling |
|---|---|---|
| Motivity | Sets the low/high multiplier limits, approximately (1/m) and (m) before Range | Hold fixed in Gain A/B |
| Gamma | Controls how quickly the curve transitions across speed | Hold fixed in Gain A/B |
| Sync Speed | Reference speed where the legacy multiplier equals 1 | Hold fixed in Gain A/B |
| Smooth | Controls the shape/tailing of the mathematical curve | Hold fixed in Gain A/B |
| Domain | Scales the speed presented to the curve | Hold fixed in Gain A/B |
| Range | Scales the multiplier's deviation from 1 | Hold fixed in Gain A/B |
| Gain | Selects the legacy sensitivity curve or its integrated gain interpretation | The variable under test |

Smooth is a curve-shape parameter. It must not be conflated with the driver's temporal Input, Scale, or Output Half-life settings, which are history-dependent smoothing controls.

## 4. Gain OFF versus Gain ON

### 4.1 Gain OFF — legacy sensitivity interpretation

When Gain is disabled, the legacy Synchronous function is used directly as the sensitivity multiplier:

\[
M_{off}(v)=M_L(v)
\]

The output velocity is proportional to input velocity multiplied by this speed-dependent multiplier. If the multiplier rises steeply in a particular speed band, the resulting movement can feel like a sudden acceleration jump.

The curve remains bounded by its configured limits; “infinite sensitivity” is not a correct mathematical description.

### 4.2 Gain ON — integrated interpretation

When Gain is enabled, the legacy curve is treated as a gain function. Its integral determines output velocity, and the effective sensitivity is the average of the legacy curve from zero up to the current speed:

\[
M_{on}(v)=\frac{1}{v}\int_0^v M_L(u)\,du, \qquad v>0
\]

At (v=s), this average generally does not equal 1, even though the legacy curve itself equals 1 at (s). This is a key reason Gain ON and Gain OFF should not be described as identical curves with a small smoothing adjustment.

At zero speed, the implementation should use the appropriate limiting value rather than divide by zero. The live driver implementation approximates this through its lookup table; the offline evaluator should be validated against that implementation.

### 4.3 Expected practical effect (hypothesis)

The working hypothesis is that integration makes the effective sensitivity transition less abrupt and therefore more predictable across changes in movement speed. This is consistent with the user's report of better consistency with Gain ON.

This should be tested, not assumed. Gain ON may not be best for every player, task, or parameter combination.

## 5. First experiment: Gain A/B

### 5.1 Controlled variables

Use two externally configured profiles that differ only in Gain:

- Profile A: Gain OFF
- Profile B: Gain ON

Keep all of the following identical:

- In-game sensitivity: **3.1818181818**
- DPI and polling rate
- Synchronous profile type
- Motivity
- Gamma
- Sync Speed
- Smooth
- Domain
- Range
- Output DPI
- Input-speed cap and other filter/half-life settings
- XY ratio and Rotation
- Game, map, task settings, target configuration and test conditions

The user switches the profile in the Raw Accel interface. ValTrainer must not toggle the driver. Each captured session should include a settings snapshot and an explicit manual confirmation from the user.

### 5.2 Trial ordering

Avoid running all OFF trials first and all ON trials second. Use balanced, randomized or counterbalanced blocks (for example, ABBA / BAAB across repeated sessions) to reduce learning, fatigue and order effects.

The experimental unit for uncertainty estimation should be the block/session, not every individual mouse sample treated as independent.

### 5.3 Primary comparison

The primary comparison should be **operational**: compare the two profiles with the same configured settings, including Output DPI. This answers the practical question: “Which profile works better when I switch only Gain?”

A separate normalized curve-shape experiment may later compensate for global output scaling at a shared reference point. It must remain separate from the operational test because normalization changes the question being answered.

## 6. Metrics for consistency and control

No single metric should decide whether Gain is beneficial. Compare task-level outcomes and their stability across blocks.

### Flick / target acquisition

- Hit rate
- Median and distribution of time to hit
- Endpoint error, normalized by target size or distance
- Overshoot and undershoot frequency
- Overshoot/undershoot depth
- Number and magnitude of corrective movements
- Time to settle after the initial movement

### Micro-adjustment

- Hit rate
- Normalized click/endpoint error
- Overshoot and undershoot frequency
- Correction count
- Settle time
- Target exits during fine correction

### Tracking

- On-target time or window ratio
- Angular/positional tracking error
- Lag behind the target
- Jitter while attempting to remain on target
- Reversal/correction frequency
- Reacquisition time after losing the target
- Overrun frequency

### Consistency across blocks

For each task family, examine:

- Mean and median performance
- Within-condition spread
- Block-to-block variability
- Direction of change across repeated sessions
- Whether a gain in one task family is offset by a loss in another

The existing task scoring can provide a starting point, but the Gain experiment must preserve task-specific metrics alongside any combined score. A combined score must not hide a meaningful regression in micro-adjustment or tracking.

## 7. Telemetry and interpretation limits

Current Raw Accel session telemetry captures the movement observed by the game/ValTrainer path (for example, applied screen-relative movement). That movement may already have been transformed by the Raw Accel driver.

Therefore:

- Do not label the current game-side movement stream as raw physical hand velocity.
- Do not infer exact pre-driver physical speed bands from post-driver movement without a verified pre-driver source.
- The A/B experiment can still compare end-to-end player outcomes, because both conditions are observed through the same game-side path.
- Record the imported profile snapshot and manual confirmation separately. Manual confirmation is not proof that the live driver state was independently verified.
- Offline replay diagnostics are not evidence that a pre-driver stream is already available in the live Sens Finder path.

The finder should clearly distinguish measured gameplay outcomes, imported configuration values, user-confirmed state, and any future verified pre-driver telemetry.

## 8. Implementation constraints

The existing Raw Accel Sens Finder path currently resembles the ordinary Sens Finder and varies trial/game sensitivity. That behaviour is incompatible with this design.

The Synchronous Settings Finder must have its own experiment path:

1. Keep game sensitivity fixed at **3.1818181818** throughout every trial.
2. Never set trial sensitivity from the block's candidate value.
3. Treat Gain as an externally changed profile property.
4. Require the user to confirm the active profile before a block/session is accepted.
5. Save the full profile snapshot with each session.
6. Compare the two Gain conditions using matched task conditions and block-level statistics.
7. Do not attempt to control or reapply Raw Accel settings from inside ValTrainer.

### Formula implementation validation

Before relying on the evaluator for recommendations, compare the C# implementation against the official Raw Accel implementation over a deterministic matrix of:

- Motivity, Gamma, Sync Speed and Smooth values
- Gain ON and OFF
- Domain and Range values
- Input speeds below, at and above Sync Speed
- Near-zero speed and high-speed plateau regions
- Whole/Combined and By Component input modes
- Speed-cap behaviour

Known areas requiring explicit validation include the zero-speed limit in Gain evaluation and the low-speed endpoint used by the curve graph. The offline evaluator must not show a discontinuity merely because it returns a placeholder value at zero.

## 9. Open questions / next research steps

- Confirm whether the active profile uses **Whole / Combined** input or **By Component**. The correct vector-speed and axis evaluation path depends on this.
- Confirm which driver-side setting the product should expose as the user's intended “Raw Accel sensitivity” control. Output DPI is a global output scaling stage, but that interpretation must be agreed before it becomes the candidate variable.
- Define the exact minimum number of blocks/sessions and stopping rule for Gain A/B.
- Decide how task-family trade-offs should affect the final recommendation.
- After Gain is understood, investigate Motivity, Sync Speed, Gamma and Smooth as separate dimensions. Keep XY ratio and Rotation as separate later experiments.

## 10. References

- Raw Accel official guide: https://rawaccel.com/guide/
- Official Synchronous implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp
- Official driver processing implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp
- Project formula notes: [RAWACCEL_FORMULAS.md](RAWACCEL_FORMULAS.md)
- Project metrics inventory: [SENSITIVITY_ACCELERATION_METRICS_CATALOG.md](../SENSITIVITY_ACCELERATION_METRICS_CATALOG.md)
- Existing Synchronous finder notes: [RAWACCEL_SYNCHRONOUS_SENS_FINDER.md](RAWACCEL_SYNCHRONOUS_SENS_FINDER.md)
