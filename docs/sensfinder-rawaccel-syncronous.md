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
- The first experiment is **Gain ON vs Gain OFF**. For the next independent calibration stage, Gain is held **ON** while Gamma is varied. Other parameters such as Motivity, Sync Speed, Smooth, Domain and Range must remain fixed during a Gamma comparison.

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

Gain OFF does **not** make the Synchronous multiplier mathematically infinite. The legacy Synchronous multiplier is bounded by the Motivity-controlled limits (before any additional Range scaling). With the usual positive Motivity parameter $m$, the unscaled limits are:

\[
M_{min}=\frac{1}{m}, \qquad M_{max}=m
\]

For a smooth curve, the multiplier approaches these limits rather than becoming infinite.

The user's “mouse gets shot” description should be preserved as a report of perceived behaviour: the effective output can accelerate very sharply over a relatively narrow input-speed interval, which can feel like a sudden launch. This perceptual effect is not the same thing as a mathematically unbounded multiplier.

The distinction matters: **Gain ON changes the curve's interpretation and integrates/averages the legacy gain curve; it is not merely a generic temporal smoothing switch.**

## 3. Synchronous curve model

Let:

- \(v\) = effective input speed supplied to the Synchronous curve after the relevant input-speed and Domain processing;
- \(s\) = Sync Speed;
- \(m\) = Motivity;
- \(\gamma\) = Gamma;
- \(S\) = Smooth;
- \(M_L(v)\) = legacy Synchronous sensitivity multiplier.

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

At the reference speed \(v=s\), \(q=0\), so:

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
| Motivity | Sets the low/high multiplier limits, approximately \(1/m\) and \(m\) before Range | Hold fixed in Gain A/B |
| Gamma | Controls the transition width / rate of change around Sync Speed | The variable in the Gamma experiment; hold fixed in Gain A/B |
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

At \(v=s\), this average generally does not equal 1, even though the legacy curve itself equals 1 at \(s\). This is a key reason Gain ON and Gain OFF should not be described as identical curves with a small smoothing adjustment.

At zero speed, the implementation should use the appropriate limiting value rather than divide by zero. The live driver implementation approximates this through its lookup table; the offline evaluator should be validated against that implementation.

### 4.3 Expected practical effect (hypothesis)

The working hypothesis is that integration makes the effective sensitivity transition less abrupt and therefore more predictable across changes in movement speed. This is consistent with the user's report of better consistency with Gain ON.

This should be tested, not assumed. Gain ON may not be best for every player, task, or parameter combination.


## 5. Gamma calibration — transition sharpness

### 5.1 What Gamma actually controls

Gamma controls **how quickly the Synchronous curve changes as input speed moves away from Sync Speed**. It does not set the final low/high multiplier limits; those are primarily controlled by Motivity.

- **Lower Gamma:** spreads the transition across a wider range of input speeds. The change is more gradual.
- **Higher Gamma:** compresses the transition into a narrower speed interval. The curve changes more rapidly around Sync Speed.
- At the Sync Speed anchor itself, the underlying Synchronous curve remains exactly 1 for every positive Gamma.
- Far below / far above the transition, the underlying curve still approaches the same Motivity limits. Gamma changes how quickly those regions are reached, not the limits themselves.

This matches the official guide's description of Gamma as the parameter expressing how fast the Synchronous change occurs. The guide separately identifies Sync Speed as the most important variable and Motivity as the amount of change. [Raw Accel Guide — Synchronous](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md) and [official implementation](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp).

### 5.2 Mathematical interpretation

The normalized log-speed coordinate is:

\[
q=\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\]

Gamma multiplies the log-speed distance from the anchor. Increasing Gamma therefore makes the same speed ratio produce a larger absolute value of \(q\), pushing the curve more quickly toward its lower or upper Motivity limit.

For the recommended/default Smooth value \(S=0.5\), the implementation uses \(p=1\), so the underlying Synchronous curve simplifies to:

\[
G_\gamma(v)=
\exp\left[
\ln(m)\,
\tanh\left(
\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\right)
\right]
\]

With Gain enabled, this is the **Gain function** (the derivative of output velocity with respect to input velocity), not the final sensitivity multiplier.

At the anchor, for Smooth \(=0.5\), the local log-log slope of the Gain function is exactly Gamma:

\[
\left.
\frac{d\ln G_\gamma(v)}{d\ln v}
\right|_{v=s}
=\gamma
\]

This gives a precise interpretation: doubling Gamma doubles the local steepness of the Gain curve at Sync Speed, under the stated Smooth condition. It does not mean cursor speed or physical hand acceleration doubles.

For the hard-transition limit \(S=0\), the transition boundaries are:

\[
v_{low}=s\,m^{-1/\gamma},
\qquad
v_{high}=s\,m^{1/\gamma}
\]

and the ratio between the upper and lower boundary is:

\[
\frac{v_{high}}{v_{low}}=m^{2/\gamma}
\]

Thus, higher Gamma narrows the transition interval. These boundary equations apply to the hard-clamped form; the Smooth \(=0.5\) curve has rounded tails instead of hard corners.

### 5.3 What changes when Gain is ON

For this phase, Gain remains **ON**. The curve above is the Gain function \(G_\gamma(v)\). The effective sensitivity is its running average:

\[
M_\gamma(v)=\frac{1}{v}\int_0^v G_\gamma(u)\,du,
\qquad v>0
\]

This distinction matters for interpreting the graphs:

- The **Gain graph** shows how rapidly output velocity changes for a small change in input velocity.
- The **effective sensitivity graph** shows output velocity divided by input velocity. It is an average of the Gain curve from zero to the current speed.
- Consequently, the effective sensitivity does not have to equal 1 at Sync Speed, even though the Gain function is exactly 1 there.
- The integrated sensitivity response can lag behind the visible change in the Gain curve. Do not assume that higher Gamma produces higher effective sensitivity at every speed just above Sync Speed.

### 5.4 Gamma comparison graphs

The following graphs are calculated from the official Synchronous formula, not hand-drawn approximations.

Fixed illustrative parameters:

| Parameter | Value |
|---|---:|
| Gain | ON |
| Motivity | 1.5 |
| Sync Speed | 5 counts/ms |
| Smooth | 0.5 |
| Domain | 1 |
| Range | 1 |
| Gamma candidates | 0.5, 1.0, 2.0 |

The horizontal axis is input speed divided by Sync Speed, so it is independent of the absolute example anchor. These are explanatory curves, not a recommendation that every player should use Motivity 1.5 or Sync Speed 5.

**Graph A — the Gain function**

![Synchronous Gain curves for different Gamma values](images/gamma-gain-function.svg)

As Gamma rises, the Gain curve moves away from 1 more quickly on both sides of the Sync Speed anchor. The low-speed side approaches \(1/m\) sooner, and the high-speed side approaches \(m\) sooner.

**Graph B — effective sensitivity with Gain ON**

![Effective sensitivity curves for different Gamma values](images/gamma-effective-sensitivity-gain-on.svg)

This graph is the quantity closer to the familiar output/input sensitivity multiplier. Notice the integration effect: the curves are averages, so they do not simply copy Graph A. In particular, at the anchor speed \(v=s\), effective sensitivity is below 1 for these settings, and the value decreases as Gamma increases.

Selected values from the same calculation:

| Input speed / Sync Speed | Gain curve, Gamma 0.5 | Gain curve, Gamma 1 | Gain curve, Gamma 2 | Effective sens, Gamma 0.5 | Effective sens, Gamma 1 | Effective sens, Gamma 2 |
|---:|---:|---:|---:|---:|---:|---:|
| 0.5× | 0.755 | 0.684 | 0.667 | 0.693 | 0.670 | 0.667 |
| 1.0× | 1.000 | 1.000 | 1.000 | 0.783 | 0.736 | 0.705 |
| 2.0× | 1.325 | 1.462 | 1.499 | 0.987 | 1.026 | 1.059 |
| 4.0× | 1.462 | 1.499 | 1.500 | 1.201 | 1.259 | 1.279 |

Values are rounded to three decimals. The exact driver uses a lookup table for the Gain implementation, so small numerical differences from a continuous integral are expected.

### 5.5 Practical impact on aim

The expected trade-off is not simply “high Gamma is bad” or “low Gamma is good”.

**Higher Gamma may be useful when:**

- The player needs a stronger separation between slow precision movement and fast large swipes.
- Fast target switches are consistently under-reaching or taking too long, while micro-adjustment accuracy remains good.
- The player's movement-speed range is well anchored and the higher-Gamma candidate improves fast acquisition without increasing endpoint error or correction count.

**Higher Gamma may be harmful when:**

- Fast target switches frequently overshoot after crossing into the upper part of the transition.
- Endpoint error and overshoot depth increase, even when the initial movement is faster.
- The player needs extra corrective movements or a longer settling phase after a flick.
- Micro-adjustments below the Sync Speed anchor become too slow or feel disconnected because the low-speed side of the curve has moved closer to the lower Motivity limit.

**Lower Gamma may be useful when:**

- Fast and medium movements need a more gradual transition instead of a pronounced speed-dependent change.
- Overshoot grows specifically on fast target switches, and the A/B data shows the lower-Gamma candidate reduces overshoot without unacceptable losses in acquisition time.
- The player values a narrower difference between precision movement and fast movement.

**Lower Gamma may be harmful when:**

- Large swipes become too slow or need extra movement to reach a distant target.
- Fast acquisition time increases and undershoot becomes more frequent.
- Tracking or target switching requires more effort because the high-speed gain no longer rises quickly enough.

These are hypotheses for the recommendation engine. They must be validated with task outcomes rather than encoded as universal rules.

### 5.6 What must be considered before recommending Gamma

Gamma cannot be selected reliably in isolation. The following factors determine whether a given curve shape makes sense for a player:

1. **Sync Speed placement.** The user's typical movement-speed region must be located relative to Sync Speed. If the anchor is badly placed, Gamma may be blamed for a problem that is actually a Sync Speed problem. The official guide explicitly calls Sync Speed the most important Synchronous variable.
2. **Motivity.** Motivity sets the size of the low/high Gain range. A high Motivity can make the same Gamma feel more aggressive; keep Motivity fixed during Gamma trials.
3. **Smooth.** Smooth changes how the curve tails into and out of the transition. Start with the official default/recommended Smooth \(=0.5\), then hold it fixed while comparing Gamma. Do not use Smooth to compensate for a Gamma result inside the same experiment.
4. **Gain mode.** Gain ON changes the curve into a Gain function and integrates it into effective sensitivity. The recommendation must be calibrated specifically for Gain ON; results from Gain OFF cannot be copied over.
5. **Domain and Range.** Domain changes which input-speed region reaches the curve; Range changes the strength of the curve's deviation from 1. Both must remain fixed.
6. **Input mode and direction.** Whole/Combined versus By Component, Lp norm, horizontal/vertical weighting, and movement direction can change the input speed presented to the curve. Keep these stable; do not mix XY ratio or Rotation experiments into Gamma selection.
7. **Input-speed processing.** Speed caps and Input/Scale Half-life settings can change the effective speed signal or how quickly it responds. Keep them fixed. Output Half-life can add output smoothing and must also remain unchanged.
8. **DPI and polling rate.** Keep hardware configuration and normalization stable because Sync Speed is interpreted against the driver's input-speed scale. Do not compare sessions with different DPI/polling configurations and treat the result as a pure Gamma effect.
9. **Task mix and playstyle.** Flick-heavy players may prioritize fast target-switch overshoot and acquisition time; tracking-heavy players need stable on-target time and low jitter; mixed players need a balanced result. Micro precision must remain a guardrail even for flick-focused profiles.
10. **Mousepad / movement envelope.** Available travel and the player's arm/wrist movement pattern constrain the speeds and movement sizes they can repeatedly produce. These are contextual features, not substitutes for measured task outcomes.

### 5.7 Recommendation strategy for the Finder

Gamma should be recommended as a **measured transition-width adjustment**, not as a fixed universal number.

**Stage A — establish the anchor**

- Use the current Sync Speed as a provisional anchor only if it is already supported by the user's normal movement range.
- Ideally, calibrate Sync Speed before finalizing Gamma. If Sync Speed is later changed materially, re-run at least a short Gamma validation.
- Keep Gain ON, Smooth \(=0.5\), Motivity, Domain, Range, hardware configuration, input mode and the game sensitivity fixed.

**Stage B — screen a small Gamma bracket**

- Use Gamma \(=1.0\) as the neutral starting candidate because it is the value in the official Raw Accel default parameter structure; this is a baseline, not a proven optimum.
- Screen nearby lower and higher candidates (for example 0.5, 0.75, 1.0, 1.5 and 2.0) using the same task seeds and balanced/counterbalanced blocks.
- Treat these as an internal search bracket for the first study, not as official Raw Accel limits or guaranteed best values.
- Change Gamma externally in Raw Accel. ValTrainer records the imported profile and manual confirmation; it must not toggle or reapply the driver.

**Stage C — choose from measured trade-offs**

- If high-speed target-switch overshoot frequency/depth and post-flick correction count rise with higher Gamma, while lower Gamma preserves hit rate and acceptable acquisition time, prefer the lower candidate.
- If lower Gamma causes repeatable under-reaching, slower acquisition, or more corrective movement on large switches, test a higher candidate.
- If higher Gamma improves flick acquisition but harms micro-adjustment or tracking, do not blindly maximize the combined score. Apply task-family guardrails and inspect the trade-off.
- If two candidates are statistically and practically indistinguishable across repeated blocks, retain the simpler baseline/current setting rather than claiming a meaningful winner.
- Select the candidate with the best repeatable balance of hit rate, endpoint error, overshoot/undershoot, acquisition time, corrections, tracking stability and block-to-block consistency.

### 5.8 Metrics that should drive the Gamma decision

**Primary flick / target-switch metrics**

- Overshoot frequency, normalized by the number of valid target switches.
- Overshoot depth, normalized by target radius/diameter or target distance.
- Endpoint error before the first corrective movement.
- Initial movement time and total time to confirmed hit.
- Number and amplitude of corrective movements.
- Settle time after entering the target region.
- Hit rate, to prevent a faster but less accurate configuration from winning.

**Micro-adjustment guardrails**

- Fine-target hit rate and normalized endpoint error.
- Micro overshoot/undershoot rate.
- Correction count and time to settle.
- Target exits during fine correction.

**Tracking guardrails**

- On-target time ratio.
- Tracking error and lag.
- Jitter and reversal frequency.
- Reacquisition time after a miss.

**Consistency and confidence**

- Per-block medians and spread for each task family.
- Between-block variation and whether the candidate wins repeatedly.
- Confidence intervals or standard errors using blocks/sessions as the experimental units.
- Do not count every mouse sample as an independent observation.

### 5.9 Telemetry limitation for Gamma

A physical input-speed histogram would be extremely useful for seeing which part of the curve the player actually uses. However, current ValTrainer session telemetry primarily observes game-side movement after the Raw Accel driver may already have transformed it.

Therefore, the Finder must not label the current stream as physical hand speed or use it to claim that a player's real hand movements cluster at a particular pre-driver speed. Until a verified pre-driver stream is integrated, Gamma recommendations should be outcome-driven (overshoot, endpoint error, time, corrections, micro and tracking), with the imported profile used to identify the tested condition.

## 6. First experiment: Gain A/B

### 6.1 Controlled variables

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

### 6.2 Trial ordering

Avoid running all OFF trials first and all ON trials second. Use balanced, randomized or counterbalanced blocks (for example, ABBA / BAAB across repeated sessions) to reduce learning, fatigue and order effects.

The experimental unit for uncertainty estimation should be the block/session, not every individual mouse sample treated as independent.

### 6.3 Primary comparison

The primary comparison should be **operational**: compare the two profiles with the same configured settings, including Output DPI. This answers the practical question: “Which profile works better when I switch only Gain?”

A separate normalized curve-shape experiment may later compensate for global output scaling at a shared reference point. It must remain separate from the operational test because normalization changes the question being answered.

## 7. Metrics for consistency and control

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

## 8. Telemetry and interpretation limits

Current Raw Accel session telemetry captures the movement observed by the game/ValTrainer path (for example, applied screen-relative movement). That movement may already have been transformed by the Raw Accel driver.

Therefore:

- Do not label the current game-side movement stream as raw physical hand velocity.
- Do not infer exact pre-driver physical speed bands from post-driver movement without a verified pre-driver source.
- The A/B experiment can still compare end-to-end player outcomes, because both conditions are observed through the same game-side path.
- Record the imported profile snapshot and manual confirmation separately. Manual confirmation is not proof that the live driver state was independently verified.
- Offline replay diagnostics are not evidence that a pre-driver stream is already available in the live Sens Finder path.

The finder should clearly distinguish measured gameplay outcomes, imported configuration values, user-confirmed state, and any future verified pre-driver telemetry.

## 9. Implementation constraints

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

## 10. Open questions / next research steps

- Confirm whether the active profile uses **Whole / Combined** input or **By Component**. The correct vector-speed and axis evaluation path depends on this.
- Confirm which driver-side setting the product should expose as the user's intended “Raw Accel sensitivity” control. Output DPI is a global output scaling stage, but that interpretation must be agreed before it becomes the candidate variable.
- Define the exact minimum number of blocks/sessions and stopping rule for Gain A/B.
- Decide how task-family trade-offs should affect the final recommendation.
- After Gain is understood, investigate Motivity, Sync Speed and Smooth as separate dimensions. Gamma calibration is documented in Section 5. Keep XY ratio and Rotation as separate later experiments.

## 11. References

- Raw Accel official guide (Gamma, Sync Speed, Motivity, Smooth, Gain and input-speed model): https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md
- Official Synchronous implementation (Gamma formula and Gain LUT): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp
- Official default parameter structure (Gamma defaults to 1.0): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel-base.hpp
- Official driver processing implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp
- Project formula notes: [RAWACCEL_FORMULAS.md](RAWACCEL_FORMULAS.md)
- Project metrics inventory: [SENSITIVITY_ACCELERATION_METRICS_CATALOG.md](../SENSITIVITY_ACCELERATION_METRICS_CATALOG.md)
- Existing Synchronous finder notes: [RAWACCEL_SYNCHRONOUS_SENS_FINDER.md](RAWACCEL_SYNCHRONOUS_SENS_FINDER.md)
