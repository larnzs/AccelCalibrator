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

## 6. Smooth calibration — transition tails and perceived control

### 6.1 What Smooth controls in Synchronous

Smooth controls **the mathematical shape of the transition tails** as the Synchronous curve moves away from its anchor and approaches its low/high plateaus.

It is not a time-based mouse filter. It does not average consecutive mouse packets, and Smooth = 1 does not mean that 100% of physical movement is damped.

The official guide describes Smooth as controlling how quickly changes tail in and out. It recommends the default value 0.5 because this corresponds to the \(\tanh()\) function; Smooth = 0 produces immediate tailing and turns the S-like curve into a Z-like shape. [Official Raw Accel guide](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md).

Practical reading:

- **Smooth = 0:** the curve has a hard, abrupt transition into and out of the low/high plateaus. The response can feel more direct or “raw” because the curve does not ease into the plateaus. It is still accelerated input; it is not Raw Input / acceleration-off.
- **Smooth = 0.5:** the transition uses the \(\tanh\) shape. This is the official recommended default and a strong neutral baseline.
- **Smooth = 1:** the tails are more extended. The curve approaches its plateaus more gradually over a wider speed interval. This can be perceived as a softer, less abrupt acceleration response, especially when movement speed changes around the transition.

The user's practical finding for this project is stronger: **Smooth = 1 produces a softer and more stable-feeling aim response, particularly during tracking, with less visible output jitter; values closer to 0 feel more immediate/raw and expose more movement variation.** Treat this as an important empirical preference and a strong candidate for tracking-oriented profiles, not as a universal population result.

The mathematical qualification remains important: Smooth changes the speed-to-Gain curve shape, not the packet history. A smoother curve can reduce the amount by which the output response changes as movement speed fluctuates through the transition, which can reduce *curve-induced / game-observed* jitter. It does not, by itself, average irregular mouse packets or prove that physical sensor jitter has been removed. Raw Accel's separate coalescing / half-life processing handles packet averaging, particularly output smoothing.

### 6.2 Exact formula and relationship with Gamma

The Synchronous curve first maps input speed to normalized logarithmic space:

\[
q(v)=\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\]

Smooth determines the sharpness exponent:

\[
p=
\begin{cases}
16 & S=0\\
0.5/S & S>0
\end{cases}
\]

The activation shape applied to \(q\) is:

\[
A(q,S)=
\begin{cases}
\operatorname{clamp}(q,-1,1) & S=0\\
\operatorname{sgn}(q)\left(\tanh(|q|^p)\right)^{1/p} & S>0
\end{cases}
\]

The legacy Synchronous multiplier / Gain function is then:

\[
G(v)=\exp\left(\ln(m)\,A(q(v),S)\right)
\]

This formula makes the parameter relationship explicit:

- **Gamma** scales how quickly the normalized log-speed coordinate \(q\) moves away from zero as speed moves away from Sync Speed.
- **Smooth** determines how that normalized coordinate is bent into the transition shape and how it tails toward the plateaus.
- **Motivity** still determines the asymptotic limits \(1/m\) and \(m\).
- **Sync Speed** still determines the anchor at which the underlying Synchronous curve equals 1.

Therefore Smooth and Gamma are coupled: changing either changes the observed transition, but in different mathematical ways. Gamma scales the log-speed distance; Smooth changes the nonlinear tail profile applied to that distance. A Gamma recommendation must be validated with the chosen Smooth, and a Smooth recommendation must be revalidated after a material Gamma change.

For Smooth = 0.5, \(p=1\), giving the recommended \(\tanh(q)\) activation shape. For Smooth = 0, the code uses the hard linear clamp of \(q\). For Smooth = 1, \(p=0.5\), producing a different extended-tail profile:

\[
A(q,1)=\operatorname{sgn}(q)\left(\tanh(\sqrt{|q|})\right)^2
\]

The official implementation uses exactly \(p=16\) for Smooth = 0 and \(p=0.5/S\) otherwise. [Official implementation](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp).

### 6.3 Gain ON changes what the player ultimately feels

For this research phase, Gain remains **ON**. The curve \(G(v)\) above is the Gain function (the derivative of output velocity with respect to input velocity). The effective sensitivity is its running average:

\[
M(v)=\frac{1}{v}\int_0^v G(u)\,du,\qquad v>0
\]

So Smooth changes the Gain curve first, and the effective sensitivity seen in the output/input relationship is the integrated average of that curve.

This matters because:

- The Gain curve graph shows the instantaneous slope of output velocity versus input velocity.
- The effective sensitivity graph shows output velocity divided by input velocity.
- The two graphs are not interchangeable.
- With Gain ON, the integrated sensitivity can soften or delay the apparent effect of changes visible in the Gain graph.
- A curve that looks dramatically different in the Gain graph may produce a smaller difference in effective sensitivity over the speed region a player actually uses.

### 6.4 Comparison graphs

Illustrative fixed parameters:

| Parameter | Value |
|---|---:|
| Gain | ON |
| Motivity | 1.5 |
| Gamma | 1.0 |
| Sync Speed | 5 counts/ms |
| Domain | 1 |
| Range | 1 |
| Smooth candidates | 0, 0.25, 0.5, 1 |

The horizontal axis is input speed divided by Sync Speed on a logarithmic scale. These are mathematical comparisons, not an assertion that this Motivity, Gamma or Sync Speed is optimal for every player.

**Graph A — Gain function**

![Synchronous Gain function for different Smooth values](images/synchronous-smooth-gain-function.svg)

The hard-transition Smooth = 0 curve reaches its plateaus first. As Smooth increases, the tails extend: for the same input-speed ratio near the transition, the curve stays closer to the central region for longer before approaching its asymptotes.

**Graph B — effective sensitivity with Gain ON**

![Effective sensitivity with Gain ON for different Smooth values](images/synchronous-smooth-effective-sensitivity.svg)

This is the running-average sensitivity, not the raw Gain curve. Notice that Smooth = 1 has a more gradual rise in the high-speed region in this example. That may feel less abrupt on fast movements, but it may also reduce the high-speed output available at a given input speed.

Selected values from the same numerical calculation:

| Input speed / Sync Speed | Gain Smooth 0 | Gain Smooth 0.25 | Gain Smooth 0.5 | Gain Smooth 1 | Effective sens Smooth 0 | Effective sens Smooth 0.25 | Effective sens Smooth 0.5 | Effective sens Smooth 1 |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0.5× | 0.667 | 0.667 | 0.684 | 0.739 | 0.667 | 0.667 | 0.670 | 0.696 |
| 1.0× | 1.000 | 1.000 | 1.000 | 1.000 | 0.722 | 0.726 | 0.736 | 0.768 |
| 1.5× | 1.500 | 1.425 | 1.362 | 1.265 | 0.898 | 0.896 | 0.894 | 0.899 |
| 2.0× | 1.500 | 1.498 | 1.462 | 1.353 | 1.049 | 1.041 | 1.026 | 1.003 |
| 4.0× | 1.500 | 1.500 | 1.499 | 1.444 | 1.274 | 1.271 | 1.259 | 1.208 |

Values are rounded to three decimals and use a numerical continuous integral for the Gain ON average. The live driver uses a finite lookup table, so small implementation-level differences are expected.

### 6.5 What Smooth can change in aim

The expected effects below are hypotheses to test, not universal outcomes.

**Higher Smooth may help when:**

- The player reports that acceleration feels abrupt as they transition from slow tracking to faster corrections.
- Tracking becomes unstable specifically when hand speed crosses the active acceleration transition.
- Fast target switches feel like they “kick” or change pace too suddenly, and a longer tail makes the acceleration change easier to anticipate.
- The player prefers a more gradual speed-dependent response and accepts a slower approach to the high-speed plateau.

**Higher Smooth may hurt when:**

- Fast flicks become underpowered or take longer to reach the target.
- The player needs the high-speed acceleration plateau but Smooth = 1 keeps the Gain function below that plateau for a larger speed interval.
- Target-switch time increases or corrective movements increase because the output is no longer fast enough at the player's typical swipe speed.
- The player perceives the response as too soft, vague, or less direct.

**Lower Smooth may help when:**

- The player values directness and wants the curve to reach its low/high plateaus quickly.
- Fast movements need the configured high-speed Gain earlier.
- A gradual tail feels too soft and produces repeated under-reaching.

**Lower Smooth may hurt when:**

- A hard transition feels abrupt as movement speed changes around the transition boundaries.
- Small speed fluctuations close to a hard transition produce a noticeable change in acceleration response.
- Fast target switches become harder to stop accurately, increasing overshoot depth, corrections or settling time.

Important: Smooth = 0 is not equivalent to disabling acceleration or bypassing Raw Accel. It still applies the Synchronous multiplier and still uses the Motivity/Gamma/Sync Speed settings; it simply uses the hard-clamped activation shape.

### 6.6 Distinguish curve Smooth from real temporal smoothing

Raw Accel has separate packet coalescing / speed-processing controls. The official guide distinguishes three places where packets can be averaged:

1. **Input-speed smoothing:** affects the speed estimate used to calculate acceleration. It changes the acceleration calculation but does not directly average final cursor output.
2. **Sensitivity/scale smoothing:** smooths the scale or accelerated-sensitivity value used for acceleration. It affects how the acceleration amount changes, rather than directly filtering the final movement.
3. **Output smoothing:** averages output movement itself. The guide identifies this as the setting that behaves like classic mouse smoothing; it can make the movement feel smoother but introduces a less direct connection and additional response delay.

The driver's profile structure stores these separately as input-speed, scale, and output-speed smoothing half-life parameters. A half-life of zero disables the corresponding smoother in the current implementation.

This gives the Finder two different questions:

- **Curve-shape question:** does a different Smooth value make the speed-dependent acceleration profile easier to control?
- **Temporal-filter question:** does packet averaging reduce unevenness or jitter, and what lag / loss of directness does it add?

They must not be evaluated in the same experiment. To test the Synchronous Smooth curve, hold all three half-life settings unchanged. If they are zero, keep them zero. If the user's actual profile uses nonzero half-lives, preserve those values and record them. Later, test temporal smoothing as its own parameter family.

The official guide explicitly states that only output smoothing feels like classic mouse smoothing; input and sensitivity smoothing affect only the acceleration calculation. [Raw Accel guide — Coalescion](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#coalescion). The current driver source separately initializes the three smoothers according to their half-life values. [Driver source](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp).

### 6.7 Factors that must be considered before recommending Smooth

Smooth is not an isolated “tracking smoothness” slider. Its result depends on the rest of the profile and the user's task mix:

1. **Gamma:** changes how rapidly the curve moves through the activation function. Smooth and Gamma jointly determine transition shape.
2. **Motivity:** determines the size of the available Gain range. A large range can make the same tail shape more consequential.
3. **Sync Speed:** places the transition relative to the player's movement-speed distribution. If the anchor is wrong, Smooth may be tuned to compensate for a Sync Speed problem.
4. **Gain:** Gain ON integrates the Gain curve into effective sensitivity; Smooth results under Gain ON cannot simply be copied to Gain OFF.
5. **Domain and Range:** determine which input speeds are presented to the curve and how strongly the curve's deviation from 1 is applied.
6. **Input mode / Lp norm / direction weights:** affect how two-dimensional movement becomes the speed value used by the curve.
7. **Speed cap and half-life filters:** can truncate or smooth the signal before/after the curve. Keep these fixed in a Smooth experiment.
8. **DPI and polling rate:** change the relationship between physical movement, counts, time and the curve's speed domain. Do not compare conditions with changed hardware normalization.
9. **Playstyle and task distribution:** flick-heavy users may prioritize acquisition time and overshoot; tracking-heavy users may prioritize on-target time, error, jitter and lag; hybrid users need a balance.
10. **Mousepad size and movement style:** available travel and arm/wrist movement patterns constrain the speeds and movement lengths the player can repeatedly produce.
11. **Game-side telemetry quality:** current ValTrainer measurements are based on game-observed movement, potentially after driver transformation. They cannot certify the amount of physical hand jitter or the pre-driver packet noise.

### 6.8 Recommendation strategy for the Finder

The official baseline is **Smooth = 0.5**. The Finder should use it as the neutral starting point, not assume that 1 is best for tracking or that 0 is best for precision.

**Stage A — isolate curve shape**

- Keep Gain ON.
- Fix game sensitivity at **3.1818181818**.
- Fix Motivity, Gamma, Sync Speed, Domain, Range, Output DPI, input mode, Lp norm, XY ratios, Rotation, speed caps, DPI and polling rate.
- Hold Input Speed, Scale and Output Half-life values unchanged across every candidate.
- Compare a small Smooth bracket such as 0, 0.25, 0.5, 0.75 and 1, provided those values are accepted by the user's Raw Accel version/configuration.
- Apply each candidate externally in Raw Accel; ValTrainer only records the profile snapshot and user confirmation.

**Stage B — task-specific evaluation**

- Tracking: on-target ratio, normalized tracking error, RMS deviation, jitter amplitude, lag, reversal frequency and reacquisition time.
- Flick / target switch: overshoot frequency and depth, undershoot frequency and depth, initial movement time, confirmed hit time, correction count and settling time.
- Micro-adjustment: hit rate, normalized endpoint error, micro overshoot/undershoot, target exits and fine-correction time.
- Consistency: block-to-block spread and whether the result repeats across sessions.

**Stage C — decide without conflating smoothing**

- Prefer a higher Smooth candidate only when it improves tracking stability or reduces abrupt transition-related overshoot without unacceptable lag, under-reaching or slower acquisition.
- Prefer a lower Smooth candidate only when its greater directness improves task outcomes without causing abrupt control changes, overshoot or additional corrections.
- Do not use reduced screen jitter alone as proof that Smooth is filtering physical input noise.
- If output jitter is the issue, run a separate temporal-smoothing experiment on the relevant half-life setting and explicitly measure the responsiveness / lag cost.
- If two Smooth candidates are practically indistinguishable, retain 0.5 as the official baseline rather than claiming a false winner.

### 6.9 Smooth-specific decision metrics

**Tracking — primary for the user's stated Smooth use case**

- On-target time ratio.
- RMS and median tracking error, normalized by target size or target speed.
- Jitter amplitude while the target is being followed.
- Tracking lag / phase delay.
- Reversal response and reacquisition time.
- Unplanned target exits.

**Flick and switching guardrails**

- Overshoot / undershoot frequency and depth.
- Initial movement time and confirmed acquisition time.
- Post-flick correction count and settle time.
- Hit rate, to prevent a visually smooth but inaccurate profile from winning.

**Micro guardrails**

- Fine-target hit rate.
- Normalized endpoint error.
- Micro-correction count and settle time.
- Target exits during small corrections.

**Interpretation note:** if the telemetry is post-driver, jitter metrics describe game-observed output jitter, not raw sensor jitter or exact physical hand tremor. Do not claim a raw-input jitter reduction without verified pre-driver telemetry.

### 6.10 Interaction with the overall calibration chain

The Synchronous parameters should be calibrated as a dependency chain, not as independent sliders:

- **Gain:** first decide which output-velocity interpretation is being tested. This document's current working default is Gain ON.
- **Sync Speed:** place the anchor in the useful movement-speed region.
- **Motivity:** choose the low/high Gain envelope.
- **Gamma:** choose how quickly the profile moves away from the anchor in log-speed space.
- **Smooth:** choose how the curve tails into and out of that transition.
- **Domain / Range and speed processing:** determine which movement signal reaches the curve and how strongly its deviation is applied.
- **Temporal half-lives:** separately control packet/speed/scale/output averaging.

This is a provisional order for research, not a claim that each parameter can be permanently finalized before the next. After changing Sync Speed, Motivity or Gamma, revalidate Smooth with a shorter confirmation test because its perceived effect depends on the transition region the player actually uses.


## 7. Motivity calibration — dynamic range and control cost

### 7.1 What Motivity controls

Motivity \(m\) sets the lower and upper limits of the underlying Synchronous curve. The curve is proportionally symmetric around 1:

\[
G_{min}=\frac{1}{m},\qquad G_{max}=m
\]

For a normalized baseline sensitivity of 1:

- The lower side divides the baseline by Motivity.
- The upper side multiplies the baseline by Motivity.
- Increasing Motivity expands both sides simultaneously; it does not simply raise the upper ceiling.

The official Raw Accel guide describes Motivity as the amount of change, with the curve starting at \(1/m\) and ending at \(m\). The current official default profile structure also initializes Motivity to 1.5. [Synchronous guide](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md) · [default parameters](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel-base.hpp).

### 7.2 The range grows quickly

The useful way to understand Motivity is to look at both endpoints and the total ratio between them:

\[
\text{Dynamic ratio}=\frac{G_{max}}{G_{min}}=m^2
\]

| Motivity | Lower limit \(1/m\) | Upper limit \(m\) | Upper / lower ratio |
|---:|---:|---:|---:|
| 1.00 | 1.000 | 1.000 | 1.00× |
| 1.25 | 0.800 | 1.250 | 1.5625× |
| 1.50 | 0.667 | 1.500 | 2.25× |
| 1.75 | 0.571 | 1.750 | 3.0625× |
| 2.00 | 0.500 | 2.000 | 4.00× |
| 2.50 | 0.400 | 2.500 | 6.25× |

This is why a seemingly small increase in Motivity can substantially widen the range the player has to control. Going from 1.5 to 2.0 does not merely add a little more top-end acceleration: the low side also falls from about 0.667 to 0.5, and the total upper-to-lower ratio increases from 2.25× to 4×.

If the normalized baseline is the project's fixed game sensitivity convention (Source-equivalent 1, represented by in-game sensitivity **3.1818181818**), these are multipliers around that baseline. For example, Motivity 1.5 has asymptotic output scales of approximately \(3.181818\times0.667=2.1212\) and \(3.181818\times1.5=4.7727\), before any separate output scaling. The in-game sensitivity itself remains fixed; these are effective output scales, not changes to the game setting.

### 7.3 Critical distinction: Gain ON versus the sensitivity curve

The project currently treats **Gain = ON** as the working Synchronous default. In this mode, the legacy Synchronous curve \(G(v)\) is used as the Gain function, and Raw Accel integrates it to produce output velocity. The effective sensitivity is:

\[
M(v)=\frac{1}{v}\int_0^v G(u)\,du,\qquad v>0
\]

This has an important consequence:

- Motivity still determines the low and high asymptotic limits of the Gain function: \(1/m\) and \(m\).
- The effective sensitivity also approaches those same limits at sufficiently low and high speeds.
- But at an intermediate speed — including Sync Speed itself — effective sensitivity is generally **not** equal to the Gain value at that speed.
- Therefore, with Gain ON, do not tell the player that the instantaneous effective sensitivity at Sync Speed is automatically 1. The Gain curve equals 1 at the anchor; its running average generally does not.

For the illustrative profile Gamma = 1, Smooth = 0.5, Domain = 1, Range = 1, the following effective sensitivities are calculated from a numerical integral of the official Synchronous function:

| Motivity | Effective sensitivity at 0.5× Sync Speed | At Sync Speed | At 2× Sync Speed | At 4× Sync Speed |
|---:|---:|---:|---:|---:|
| 1.25 | 0.800 | 0.826 | 1.015 | 1.132 |
| 1.50 | 0.670 | 0.736 | 1.026 | 1.259 |
| 2.00 | 0.524 | 0.648 | 1.028 | 1.449 |
| 2.50 | 0.450 | 0.607 | 1.024 | 1.569 |

These values are not a universal player profile. They show why the Gain graph and the effective-sensitivity graph must both be considered. At 2× Sync Speed, these example profiles have similar effective sensitivity even though their instantaneous Gain values differ considerably; at lower and higher speed regions the differences are much larger.

### 7.4 Gamma and Smooth also change the Motivity transition

Motivity is not an isolated amplitude slider. It also appears inside the normalized logarithmic coordinate:

\[
q=\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\]

So changing \(m\) changes the curve's horizontal placement/width in speed space as well as its asymptotic limits.

For the hard-transition case \(Smooth=0\), the speeds where the curve reaches its two limits are:

\[
v_{low}=s\,m^{-1/\gamma},
\qquad
v_{high}=s\,m^{1/\gamma}
\]

and the multiplicative width between them is:

\[
\frac{v_{high}}{v_{low}}=m^{2/\gamma}
\]

Thus, for a fixed Gamma, increasing Motivity also expands the speed-ratio interval between the lower and upper plateaus. For Smooth \(>0\), including the recommended Smooth \(=0.5\), the transitions are rounded and approach their asymptotes rather than reaching them at these exact finite boundaries.

The interaction is therefore:

- Motivity controls how far the curve can move from unity.
- Gamma controls how strongly log-speed displacement drives the curve.
- Smooth controls the mathematical tail shape of that transition.
- Sync Speed decides where the transition is centered.

Any Motivity recommendation must be tested with the current Gamma, Smooth and Sync Speed, then revisited if one of those settings changes materially.

### 7.5 Motivity comparison graphs

Fixed illustrative parameters:

| Parameter | Value |
|---|---:|
| Gain | ON |
| Gamma | 1.0 |
| Smooth | 0.5 |
| Sync Speed | 5 counts/ms |
| Domain | 1 |
| Range | 1 |
| Motivity candidates | 1.25, 1.5, 2.0, 2.5 |

The x-axis is input speed divided by Sync Speed on a logarithmic scale. The plotted curves use the official Synchronous formula and a numerical integration for Gain ON.

**Graph A — Gain function**

![Synchronous Gain function for different Motivity values](images/synchronous-motivity-gain-function.svg)

This graph exposes the full Motivity envelope: higher values push the low-speed floor down and the high-speed ceiling up.

**Graph B — effective sensitivity with Gain ON**

![Effective sensitivity for different Motivity values with Gain ON](images/synchronous-motivity-effective-sensitivity.svg)

This is closer to the output/input sensitivity ratio the player experiences. Its shape is the integrated average, not a direct copy of Graph A.

### 7.6 Practical aim impact and the user's experience

The user's practical starting range is **Motivity 1.25–1.5**. They report that this gives enough acceleration depth without making the low/high range too difficult to control. They also report that much higher Motivity can make distant target control substantially harder because the lower sensitivity becomes very low, while the upper side becomes very high.

Their reported close-target / rapid-adjustment problems at high Motivity include:

- sudden, jumpy movement;
- stronger visible jitter during small, fast corrections;
- difficulty maintaining precise control;
- a sense that the mouse has to keep adapting to a much wider sensitivity range;
- a stronger acceleration response through the middle of the curve, especially when movement speed changes quickly.

This is valuable user-experience evidence and should guide the initial search bracket. It is not a population-wide proof that high Motivity is bad for every user.

A mathematical qualification: high Motivity does not necessarily make the local slope at the exact Sync Speed anchor steeper. For Smooth = 0.5, the local log-log slope of the Gain function at that anchor is Gamma. Motivity expands the asymptotic range and changes how the transition is distributed in log-speed space. The perceived jumpiness can arise from the larger difference between low- and high-speed response, the player's movement crossing more of that range, and the interaction with Gamma, Smooth, Domain and filters.

Also, **screen-space target distance is not the same thing as mouse input speed**. A target close to the crosshair can still require a very fast hand movement; a far target can be reached with a slow movement. A Finder must measure the player's actual task outcome and movement-speed conditions rather than infer which part of the curve was used from target distance alone.

### 7.7 When to prefer lower or higher Motivity

**Lower Motivity may be preferable when:**

- overshoot depth or frequency increases on fast target switches;
- flicks become fast but less repeatable;
- close-range micro-adjustment produces excessive corrections or unstable endpoints;
- tracking jitter / target exits increase when the player's hand speed varies around the transition;
- low-speed sensitivity becomes too low to make predictable fine movements;
- block-to-block variation grows, indicating that the wider speed-dependent range is difficult to reproduce consistently.

**Higher Motivity may be worth testing when:**

- large target switches repeatedly under-reach or require excessive physical travel;
- high-speed acquisition is slow while endpoint accuracy and micro-control remain stable;
- the player's results show that the existing upper range is insufficient;
- the player can control the added low-speed reduction without losing micro-adjustment precision.

Do not raise Motivity just because a faster maximum movement is possible. It must improve target acquisition without causing an unacceptable cost in lower-speed control.

### 7.8 Factors the Finder must consider before recommending Motivity

1. **The baseline sensitivity and Output DPI.** Motivity multiplies the curve response. With the game sensitivity fixed, compare the normalized multiplier and the actual output scale; do not accidentally change the in-game sensitivity to compensate during this experiment.
2. **Gain mode.** Gain ON changes the meaning of the plotted function. Compare Gain function and effective sensitivity separately. Do not reuse a Motivity result from Gain OFF without validation.
3. **Sync Speed.** It determines where the response is centered. If typical movements are mostly above or below the anchor, the user may experience mostly one side of the range.
4. **Gamma.** Motivity appears in the denominator of the log-speed coordinate, so changing it changes the speed region over which the transition occurs.
5. **Smooth.** The tail shape changes how progressively the larger low/high range is reached. Smooth = 1 is the user's current preferred candidate for a softer tracking response; preserve it during the Motivity comparison.
6. **Domain.** It scales the speed presented to the curve. If Domain changes, the same physical movement can be evaluated at a different curve speed.
7. **Range.** Range scales the curve's deviation from 1. In the official Whole-mode formula, a directional range weight \(R\) modifies a curve multiplier \(M\) as \(1+(M-1)R\). Range = 1 preserves the curve; Range = 0.5 halves the deviation from 1. Keep Range fixed while testing Motivity.
8. **Whole / Combined versus By Component and Lp norm.** These determine how two-dimensional movement is converted to the speed signal. A change here can alter which part of the curve is engaged.
9. **Speed cap and temporal half-lives.** Caps can prevent parts of the curve from being reached; Input/Scale/Output smoothing can change the response. Hold them fixed.
10. **DPI and polling rate.** Keep hardware and normalization stable because input speed is measured in counts per unit time.
11. **Playstyle, task mix and movement technique.** Arm, wrist and hybrid styles may produce different speed distributions and available travel. Treat these as context, then let task results decide.
12. **Mousepad size and movement envelope.** Ensure the test's large sweeps and fine adjustments are physically repeatable within the user's available pad area.
13. **Task difficulty and target geometry.** Preserve the same target size, distance, direction and timing across candidates. Analyze flick, micro and tracking separately so one task family cannot conceal a serious regression in another.
14. **Telemetry provenance.** Current game-observed movement may already be driver-transformed. Do not claim exact physical hand-speed distributions or raw hand jitter unless verified pre-driver telemetry is available.

### 7.9 Recommendation strategy

The current working starting bracket is:

- **1.25:** conservative candidate for keeping the dynamic range smaller and protecting fine control.
- **1.5:** moderate candidate and the official default Motivity value.
- Higher values should be explored only when the measured results show a genuine need for more high-speed output and the lower-speed control metrics remain healthy.

Recommended staged process:

**Stage A — baseline comparison**

- Keep Gain ON and in-game sensitivity fixed at **3.1818181818**.
- Keep Gamma, Smooth, Sync Speed, Domain, Range, Output DPI, input mode, Lp norm, XY ratio, Rotation, speed caps, half-lives, DPI and polling rate fixed.
- Compare Motivity 1.25 and 1.5 using the same task seeds and balanced/counterbalanced blocks.
- Record the complete imported profile snapshot and require manual user confirmation for each externally changed profile.

**Stage B — decide whether more or less range is needed**

- If 1.5 increases overshoot, correction count, micro error or tracking instability relative to 1.25, prefer the smaller range unless it causes unacceptable under-reaching.
- If 1.25 repeatedly under-reaches on large, fast target switches while micro and tracking remain strong, 1.5 is justified. Only then consider a higher candidate.
- If both candidates are difficult to control, do not jump to changing multiple parameters. Check whether Sync Speed, Gamma, Domain or Range places too much of the user's movement in the wrong region; then run a separate controlled test.
- If both are statistically and practically similar, prefer 1.25 as the more conservative dynamic range only if it does not harm acquisition time; otherwise retain the current/user baseline.

**Stage C — iterative validation**

Motivity is not finalized once. Re-test it briefly after meaningful changes to Sync Speed, Gamma, Smooth, Domain or Range. The parameters form a dependency system, not a one-way sequence.

### 7.10 Motivity-specific outcome metrics

**Flick / target switch**

- Hit rate and confirmed acquisition time.
- First endpoint error, before correction.
- Overshoot and undershoot frequency and normalized depth.
- Number, size and duration of corrective movements.
- Settle time.

**Micro-adjustment / close-target control**

- Fine-target hit rate.
- Normalized endpoint error.
- Micro overshoot/undershoot frequency.
- Correction count and movement variance.
- Target exits and settle time.
- Performance under both slow fine movements and fast small corrections.

**Tracking**

- On-target time ratio.
- RMS / median tracking error.
- Game-observed output jitter amplitude.
- Reversal and correction frequency.
- Lag and reacquisition time.

**Consistency**

- Per-block medians and spreads.
- Between-block variance.
- Repeatability across sessions.
- Whether improvements in fast acquisition create a measurable loss in micro or tracking.


## 8. Sync Speed calibration — the input-speed anchor

### 8.1 Why Sync Speed is the central calibration variable

Sync Speed \(s\) is the **input-speed anchor** of the Synchronous curve. It is the speed at which the underlying Synchronous Gain function equals 1. The official Raw Accel guide calls it the most important Synchronous variable: when this anchor is placed correctly, the curve becomes easier to estimate and use with reasonable values of the other parameters. [Official Synchronous guide](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md).

In practical terms, Sync Speed decides **which part of the curve a player's normal mouse movements encounter**:

- If Sync Speed is too low, ordinary tracking and flick movements may sit well above the anchor and enter the high-speed side of the curve too early.
- If Sync Speed is too high, many movements may remain on the low-speed side, so the player has to move the mouse farther or faster before receiving the desired output speed.
- The useful value is the one that gives the player controllable low-speed precision, dependable medium-speed tracking, and enough output for large / fast target switches without making those actions jumpy or tiring.

The user's experience-based estimate is that Sync Speed may account for roughly **80% of whether the overall Synchronous curve feels right**. Record this as a high-priority calibration hypothesis from the user's testing, not as a measured universal percentage or a literal 80% score weight.

### 8.2 What speed does Raw Accel actually compare with Sync Speed?

The curve does not compare Sync Speed with screen pixels, target distance, cursor distance, or the mouse's advertised DPI number directly. It compares Sync Speed with the driver's **input-speed estimate**, expressed in counts per millisecond unless device DPI normalization is enabled.

In Whole / Combined mode with the ordinary Euclidean norm, the raw speed estimate is based on the magnitude of the mouse count delta divided by elapsed time:

\[
v_{raw}=\frac{\sqrt{\Delta x^2+\Delta y^2}}{\Delta t_{ms}}
\quad\text{counts/ms}
\]

The driver then applies configured input-speed processing, including Domain weights and any enabled input-speed smoothing, before evaluating the curve. For Domain = 1, no speed cap, and no input-speed smoothing, the curve's input speed corresponds directly to the raw counts/ms estimate. The official driver computes speed from the input vector and elapsed time, applies Domain weighting, and then evaluates the acceleration function. [Official driver source](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp).

For By Component mode, horizontal and vertical input speeds are evaluated separately rather than using one combined vector magnitude. Therefore the exact speed distribution depends on the selected input mode and must be kept fixed during Sync Speed calibration. [Official guide — Whole vs By Component](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#horizontal-and-vertical).

### 8.3 DPI relationship — the user's proportional scaling rule

When **device DPI normalization is OFF** (the Raw Accel Advanced > Device DPI field is unset / zero), the same physical hand speed produces approximately proportional counts/ms at different mouse DPI values. Consequently, to preserve the same physical-speed anchor, Sync Speed should be scaled in the same proportion as the actual mouse DPI:

\[
s_{target}=s_{reference}\times
\frac{DPI_{target}}{DPI_{reference}}
\]

The user's empirical reference bracket is **Sync Speed 1–5 at 400 DPI**:

| Actual mouse DPI | Proportional Sync Speed search bracket | Scale from 400 DPI |
|---:|---:|---:|
| 400 | 1–5 | 1× |
| 800 | 2–10 | 2× |
| 1000 | 2.5–12.5 | 2.5× |
| 1600 | 4–20 | 4× |
| 3200 | 8–40 | 8× |

Examples of equivalent starting points:

- 400 DPI / Sync Speed 5 ↔ 800 DPI / Sync Speed 10
- 400 DPI / Sync Speed 2 ↔ 1600 DPI / Sync Speed 8
- 400 DPI / Sync Speed 1 ↔ 800 DPI / Sync Speed 2

This is the same proportional relationship the user reports testing. It is the correct starting conversion for an unnormalized input-speed scale, assuming the reported DPI is the mouse's actual effective DPI and the other input-speed settings remain unchanged.

**Important: DPI normalization changes this rule.** If the Raw Accel device DPI field is set to the mouse's actual DPI, the driver normalizes input so the acceleration behaves as though the device were operating at 1000 DPI. To preserve the same physical-speed anchors represented by the 400-DPI bracket above, the equivalent normalized bracket is **2.5–12.5** (the 400-DPI values multiplied by 1000/400). In that case, use this common 1000-DPI-normalized scale; do **not** multiply it by the physical DPI again. [Official guide — DPI normalization](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#dpi-normalization).

Do not confuse this Device DPI normalization setting with **Charts > Scale by DPI and Poll Rate**. The chart option only changes the displayed input-speed window; it does not rescale the actual acceleration curve. [Official guide — chart scaling](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#menu-options).

### 8.4 How Sync Speed moves the curve

The normalized log-speed coordinate is:

\[
q(v)=\frac{\gamma}{\ln(m)}\ln\left(\frac{v}{s}\right)
\]

Changing Sync Speed changes the ratio \(v/s\). If Sync Speed is multiplied by a factor \(k\), the entire curve shifts horizontally by that same factor on the raw input-speed axis. Its shape as a function of the normalized ratio \(v/s\) remains the same, assuming Motivity, Gamma, Smooth, Gain, Domain and Range are unchanged.

This gives the clearest interpretation:

- Lower Sync Speed shifts the transition left: a given physical movement speed lands farther to the high-speed side.
- Higher Sync Speed shifts the transition right: the same physical movement speed lands farther to the low-speed side.
- Sync Speed does not, by itself, change Motivity's theoretical low/high limits or Gamma's normalized curve shape.
- It changes how often the player's actual movements occupy each region of that curve.

With Gain ON, remember that the plotted Synchronous function is the Gain function. The effective sensitivity is the running average of that Gain curve. The Gain value equals 1 at \(v=s\), but effective sensitivity at the anchor is generally not 1.

### 8.5 Sync Speed comparison graphs

The following graphs use the user's **400 DPI, no-DPI-normalization** reference scale.

Fixed illustrative profile:

| Parameter | Value |
|---|---:|
| Gain | ON |
| Motivity | 1.5 |
| Gamma | 1.0 |
| Smooth | 1.0 |
| Sync Speed candidates | 1, 2, 3, 4, 5 |
| Domain | 1 |
| Range | 1 |
| Input mode | Whole / Combined, Euclidean norm 2 |
| Input-speed smoothing | 0 |
| Device DPI normalization | OFF |

The horizontal axis is raw input speed in counts/ms. These examples isolate Sync Speed only; they do not state that the fixed Motivity, Gamma or Smooth values are final recommendations.

**Graph A — Gain function**

![Synchronous Gain function for Sync Speed 1 to 5](images/synchronous-sync-speed-gain-function.svg)

**Graph B — effective sensitivity with Gain ON**

![Effective sensitivity for Sync Speed 1 to 5 with Gain ON](images/synchronous-sync-speed-effective-sensitivity.svg)

The curves show that at one fixed raw input speed, a lower Sync Speed places the player farther into the high-speed side of the curve. A higher Sync Speed places the same input speed farther into the low-speed side.

Selected example values at a fixed raw input speed of 5 counts/ms:

| Sync Speed | Gain function at 5 counts/ms | Effective sensitivity at 5 counts/ms |
|---:|---:|---:|
| 1 | 1.457 | 1.256 |
| 2 | 1.395 | 1.078 |
| 3 | 1.303 | 0.938 |
| 4 | 1.175 | 0.834 |
| 5 | 1.000 | 0.768 |

These values come from the continuous Synchronous formula with a numerical integral for Gain ON. The production driver uses a finite lookup table, so small numerical differences are expected.

### 8.6 Too-low Sync Speed — expected symptoms

If Sync Speed is too low for the player's actual movement-speed distribution:

- A large share of regular tracking movements may already sit on the upper side of the curve.
- Medium flicks and fast target switches may reach the upper Gain region too early.
- The player may have less time / movement-speed headroom to transition into the high-output region deliberately.
- The response can feel jumpy or over-responsive, especially when the player is trying to make controlled near- and medium-range adjustments.
- Overshoot frequency/depth, post-flick corrections, and output variation can increase.
- Tracking can become harder to stabilize if small hand-speed fluctuations occur while the cursor is already in a high-response region.

This is not a claim that the formula itself has a discontinuous jump. The Synchronous curve remains shaped by Gamma and Smooth; “jumpy” describes the player's perceived response and the fact that ordinary movements are operating too far above the chosen anchor.

### 8.7 Too-high Sync Speed — expected symptoms

If Sync Speed is too high for the player's actual movement-speed distribution:

- Many movements stay on the lower side of the curve.
- The effective output for a given hand movement may be too low for comfortable large target switches.
- The player may need more physical travel or a faster hand movement to get the desired screen displacement.
- Large / distant target switches may take longer or under-reach.
- The player may feel that the mouse is too slow or that the arm has to work harder, increasing fatigue over long sessions.
- Tracking and micro-control can remain stable, but the player pays for that stability with excessive movement distance or acquisition time.

A high Sync Speed is not automatically more accurate. It can simply place the curve too far to the right for the player's natural movement range.

### 8.8 The target-control balance: the useful Sync Speed

The goal is not to maximize or minimize speed. It is to find a setting where the player's real movement range can use the whole profile deliberately:

- **Near-target / micro work:** enough low-speed control to make small adjustments without a sudden output response.
- **Medium-distance tracking:** enough stability to stay on target while hand speed changes naturally.
- **Large / distant target switches:** enough upper-side output to acquire the target without excessive physical travel or fatigue.
- **Flick stopping:** enough control margin to stop on target instead of repeatedly overshooting and correcting.

The user describes Sync Speed around 5 at 400 DPI as more patient / extended and gradual than 1, but requiring more mouse travel. This is recorded as a user-tested example, not a universal ranking. The correct choice is the value that balances tracking, flicking and sustained movement comfort for that player.

Do not infer required Sync Speed from target screen distance alone. A nearby target can be reached with a very fast hand flick; a distant target can be tracked slowly. Use target geometry and movement speed together, and judge candidates by measured outcomes.

### 8.9 What else can change the apparent Sync Speed?

Sync Speed must be tuned while the following factors remain controlled:

1. **Actual DPI and Device DPI normalization.** This determines the input-speed scale. Record the actual sensor DPI and whether the Raw Accel device DPI field is zero or set to the actual DPI.
2. **Polling and time measurement.** Speed is counts divided by elapsed milliseconds. Keep polling configuration, constant-time setting, time clamps and driver timing stable. Do not scale Sync Speed directly by polling rate without evidence.
3. **Domain weights.** Domain multiplies / stretches the speed presented to the curve. Domain = 2 makes the same input reach a given curve speed at half the raw count rate; Domain = 0.5 requires twice the raw count rate. Hold Domain fixed, preferably at 1 for the baseline experiment.
4. **Whole / Combined versus By Component.** Whole typically uses the vector magnitude; By Component evaluates axes separately. The candidate Sync Speed has different practical meaning across these modes.
5. **Lp norm and diagonal movement.** In Whole mode the norm determines how diagonal count deltas combine into speed. Keep it fixed; Raw Accel recommends the Euclidean norm \(p=2\) for most users.
6. **Input-speed half-life.** This changes the speed estimate presented to the curve. Keep it fixed during Sync Speed testing.
7. **Speed caps.** A cap can prevent the input from reaching some parts of the curve. Keep it unchanged and verify it does not clip the movement range being tested.
8. **Motivity, Gamma and Smooth.** These do not change the input count stream, but they change the output associated with the same normalized input speed. A Sync Speed winner must be revalidated after material changes to the curve envelope or shape.
9. **Gain.** Gain ON changes the effective sensitivity relationship. Calibrate Sync Speed under the chosen Gain mode; do not reuse the same candidate without validation under Gain OFF.
10. **Output DPI and directional settings.** These do not define the input-speed anchor, but they can change the final screen-space response and therefore must remain fixed during gameplay A/B trials.
11. **Movement technique and playstyle.** Arm, wrist and hybrid use can produce different natural speed distributions and physical travel limits. Use these as contextual priors, then let task performance decide.
12. **Mousepad dimensions and fatigue.** The player must be able to perform repeated large movements without running out of pad space or changing technique. A setting that wins one short flick block may be unsustainable over a longer session.
13. **Telemetry provenance.** Current ValTrainer game-side movement is potentially post-driver. It cannot be treated as an authoritative physical input-speed histogram. Until verified pre-driver counts/time telemetry is integrated, recommend Sync Speed from controlled end-to-end performance tests, not from an invented physical-speed distribution.

### 8.10 Finder strategy — search for the player's anchor

The Finder should search for a Sync Speed that balances flick, tracking and movement effort, rather than presenting one default number for every DPI.

**Stage A — normalize the search scale**

- Read actual configured DPI and the Raw Accel per-device DPI normalization value.
- If normalization is OFF, compute the candidate bracket from the user's 400-DPI reference:
  \[
  [s_{min},s_{max}]=[1,5]\times\frac{DPI}{400}
  \]
- If normalization is ON, use the equivalent **1000-DPI-normalized bracket 2.5–12.5** derived from the 400-DPI reference and do not multiply it by physical DPI again.
- Verify Domain, input-speed smoothing, Whole/By Component and Lp norm before starting.

**Stage B — coarse search**

- For 400 DPI with normalization OFF, screen Sync Speed candidates **1, 2, 3, 4, 5**.
- For other DPIs, scale that bracket proportionally using the formula above.
- Keep Gain ON, game sensitivity at **3.1818181818**, and Motivity, Gamma, Smooth, Domain, Range, Output DPI, filters, input mode, Lp norm, DPI and polling configuration fixed.
- Use matched task seeds and balanced / counterbalanced blocks. The user changes Sync Speed externally in Raw Accel; ValTrainer records the profile snapshot and manual confirmation only.

**Stage C — refine near the best region**

- After coarse screening, test smaller increments around the best-performing candidate (for example, ±0.5 steps on the 400-DPI reference scale, then finer if the result is sensitive).
- Do not assume the highest combined score is correct when one candidate causes a serious tracking or micro-control regression.
- If low Sync Speed wins on acquisition time but loses on overshoot and corrections, move upward. If high Sync Speed wins tracking but produces excessive travel / slower acquisition / fatigue, move downward.
- Prefer a candidate that repeats across several blocks and balances all three task families.

**Stage D — confirm the interaction chain**

After selecting a provisional Sync Speed, perform a shorter confirmation sweep after material changes to Motivity, Gamma or Smooth. These parameters change the effective response around the anchor, so the optimal anchor may shift. Revisit Sync Speed at the end of the linked parameter-calibration cycle rather than permanently freezing it.

### 8.11 Sync Speed decision metrics

**Flick / target switch**

- Hit rate.
- Initial movement time and total confirmed acquisition time.
- First endpoint error, before any correction.
- Overshoot frequency and normalized depth.
- Undershoot frequency and normalized depth.
- Post-flick correction count, correction amplitude and settle time.

**Tracking**

- On-target time ratio.
- RMS / median tracking error normalized by target size or target speed.
- Output jitter amplitude / variance while tracking.
- Lag, reversal frequency and reacquisition time.
- Unplanned target exits.

**Micro and close-target control**

- Fine-target hit rate and endpoint error.
- Micro overshoot / undershoot.
- Correction count and time to settle.
- Target exits during fine correction.

**Physical effort and repeatability**

- Mouse travel required for a standardized target switch.
- Whether the player has to change from normal wrist/arm technique to an exaggerated movement.
- Repeated-session fatigue rating (as a subjective secondary measure).
- Block-to-block performance spread.

A candidate must not be selected merely because it reaches the target fastest. The objective is a repeatable balance of fast acquisition, controllable stopping, stable tracking, micro precision and sustainable physical movement.


## 9. First experiment: Gain A/B

### 9.1 Controlled variables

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

### 9.2 Trial ordering

Avoid running all OFF trials first and all ON trials second. Use balanced, randomized or counterbalanced blocks (for example, ABBA / BAAB across repeated sessions) to reduce learning, fatigue and order effects.

The experimental unit for uncertainty estimation should be the block/session, not every individual mouse sample treated as independent.

### 9.3 Primary comparison

The primary comparison should be **operational**: compare the two profiles with the same configured settings, including Output DPI. This answers the practical question: “Which profile works better when I switch only Gain?”

A separate normalized curve-shape experiment may later compensate for global output scaling at a shared reference point. It must remain separate from the operational test because normalization changes the question being answered.

## 10. Metrics for consistency and control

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

## 11. Telemetry and interpretation limits

Current Raw Accel session telemetry captures the movement observed by the game/ValTrainer path (for example, applied screen-relative movement). That movement may already have been transformed by the Raw Accel driver.

Therefore:

- Do not label the current game-side movement stream as raw physical hand velocity.
- Do not infer exact pre-driver physical speed bands from post-driver movement without a verified pre-driver source.
- The A/B experiment can still compare end-to-end player outcomes, because both conditions are observed through the same game-side path.
- Record the imported profile snapshot and manual confirmation separately. Manual confirmation is not proof that the live driver state was independently verified.
- Offline replay diagnostics are not evidence that a pre-driver stream is already available in the live Sens Finder path.

The finder should clearly distinguish measured gameplay outcomes, imported configuration values, user-confirmed state, and any future verified pre-driver telemetry.

## 12. Implementation constraints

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

## 13. Open questions / next research steps

- Confirm whether the active profile uses **Whole / Combined** input or **By Component**. The Sync Speed chapter's graphs and example bracket assume Whole / Combined, Euclidean norm 2, Domain 1, and no input-speed smoothing.
- Confirm which driver-side setting the product should expose as the user's intended “Raw Accel sensitivity” control. Output DPI is a global output scaling stage, but that interpretation must be agreed before it becomes the candidate variable.
- Define the exact minimum number of blocks/sessions and stopping rule for Gain A/B.
- Decide how task-family trade-offs should affect the final recommendation.
- The initial 400-DPI / no-normalization Sync Speed bracket is 1–5 from the user's empirical tests; validate the proportional mapping on each device before treating it as a starting bracket. Gamma is documented in Section 5 and Smooth in Section 6. Their recommendations must be revisited together after any major change to the anchor or gain envelope. Keep XY ratio and Rotation as separate later experiments.

## 14. References

- Raw Accel official guide (Sync Speed anchor, input-speed calculation, DPI normalization, Motivity, Gamma, Smooth and Gain): https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md
- Official Synchronous implementation (Gamma, Smooth formula and Gain LUT): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp
- Official coalescing / packet-smoothing explanation: https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#coalescion
- Official default parameter structure (Gamma defaults to 1.0): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel-base.hpp
- Official driver processing implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp
- Project formula notes: [RAWACCEL_FORMULAS.md](RAWACCEL_FORMULAS.md)
- Project metrics inventory: [SENSITIVITY_ACCELERATION_METRICS_CATALOG.md](../SENSITIVITY_ACCELERATION_METRICS_CATALOG.md)
- Existing Synchronous finder notes: [RAWACCEL_SYNCHRONOUS_SENS_FINDER.md](RAWACCEL_SYNCHRONOUS_SENS_FINDER.md)
