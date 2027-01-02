# Raw Accel Synchronous Sens Finder — Research Notes

> Status: Research-backed design with a constrained code prototype. This is not a complete production implementation; see Section 14 for what is implemented and what remains deferred.
>
> File name intentionally follows the requested project spelling: `sensfinder-rawaccel-syncronous.md`. The Raw Accel mode itself is named **Synchronous**.

## 1. Goal and boundaries

Design a dedicated **Raw Accel Synchronous Settings Finder** that evaluates and recommends settings for the Synchronous acceleration profile.

The finder must not be confused with the ordinary Sens Finder:

- Choose horizontal and vertical sensitivity, sensitivity units and FOV in Aim settings. Keep those values consistent within each experiment group.
- The finder must not vary the game sensitivity during trials.
- The experiment is about the behaviour of the external Raw Accel Synchronous profile and its settings.
- ValTrainer can prepare one user-approved edit between runs and invoke the player's Raw Accel writer. The game never installs a driver or applies the external curve twice. Manually confirm the active profile before each recording.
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
- Keep the player's game sensitivity constant across the comparison.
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

For a chosen sensitivity S and Motivity 1.5, the asymptotic scales are approximately 0.667 × S and 1.5 × S before separate output scaling. Apply the respective game sensitivity on each axis.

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

- Keep Gain ON and the chosen game sensitivity fixed.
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

When **device DPI normalization is OFF** (the resolved Raw Accel device/default Device DPI field is unset / zero), the same physical hand speed produces approximately proportional counts/ms at different mouse DPI values. The Finder should read the player's configured DPI from the game's Game Settings; the current code path uses Main.I.Settings.Dpi. It should not ask the user to enter the same DPI again. Consequently, to preserve the same physical-speed anchor, Sync Speed should be scaled in the same proportion as the actual mouse DPI:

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

1. **Actual DPI and Device DPI normalization.** This determines the input-speed scale. Record the Game Settings DPI, its source/status, the resolved Raw Accel Device DPI setting, and whether normalization is active. The Game Settings DPI is a configured value in the current code path, not a hardware-probed sensor measurement.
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

- Read the configured Game Settings DPI (the current mode source is Main.I.Settings.Dpi) and resolve the matched Raw Accel device's Device DPI normalization value, falling back to the Raw Accel default-device configuration only when that assignment is unambiguous.
- If normalization is OFF, compute the candidate bracket from the user's 400-DPI reference:
  \[
  [s_{min},s_{max}]=[1,5]\times\frac{DPI}{400}
  \]
- If normalization is ON, use the equivalent **1000-DPI-normalized bracket 2.5–12.5** derived from the 400-DPI reference and do not multiply it by the Game Settings DPI again.
- Verify Domain, input-speed smoothing, Whole/By Component and Lp norm before starting.

**Stage B — coarse search**

- For 400 DPI with normalization OFF, screen Sync Speed candidates **1, 2, 3, 4, 5**.
- For other DPIs, scale that bracket proportionally using the formula above.
- Keep Gain ON, game sensitivity, and Motivity, Gamma, Smooth, Domain, Range, Output DPI, filters, input mode, Lp norm, DPI and polling configuration fixed.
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


## 9. Target-relative crosshair analysis — the primary evidence layer

### 9.1 Why crosshair-to-target geometry must be central

A settings recommendation should not be based only on whether a player hit a target or how quickly they clicked. The most informative evidence is the **entire crosshair trajectory relative to the intended target**:

- Where was the crosshair when the target appeared?
- How far was it from the target centre at every moment?
- Did the crosshair approach the target from the intended direction?
- Did it stop short, enter the target, pass through the centre, overshoot the far edge, or move sideways past it?
- How long did it remain inside the target?
- Did it settle near the centre or repeatedly bounce around the edge?
- During tracking, did the crosshair follow the target smoothly, lag behind it, anticipate it, or oscillate around it?
- Did a corrective movement reduce the error or make it worse?

A hit/miss result collapses all of this into one bit. Two configurations can have the same hit rate but very different control quality: one may acquire the target cleanly and stay centred; the other may cross the target several times, make multiple corrections, and only hit by chance.

The primary analysis signal should therefore be the timestamped target-relative angular error vector, not only the final score.

### 9.2 Target-relative coordinates already captured by the project

The dedicated Raw Accel Sens Finder currently records the following per-frame fields while Flick, Micro and Tracking targets are active:

| Existing field | Current meaning |
|---|---|
| T | Session-relative sample time |
| Task, StageIndex, BlockIndex | Task and experiment context |
| TargetId | Active target identity |
| FocusYaw, FocusPitch | Signed target-centre angular offset relative to the view direction |
| TargetErrorDeg | Angular distance from current view direction to target centre |
| FocusRadiusDeg | Target's angular radius from the player's current position |
| OnTarget | Whether the current view ray intersects the active target in the dedicated finder |
| AppliedDx, AppliedDy | Godot-applied ScreenRelative movement; potentially already transformed by Raw Accel |
| RealFrameDeltaSeconds | Wall-clock frame interval |
| AppliedDeltaMagnitude, AppliedDeltaMagnitudePerSecond | Observed game-side movement magnitude and rate |
| Clicked | Whether a click was recorded on the sample |

The capture path calculates target-relative yaw/pitch, target angular radius and angular error on each active sample. These fields are already written into the Raw Accel .ratt.json sidecar. Generic GameSession telemetry also contains equivalent focus, radius, error and on-target observations.

This means the project already has a useful foundation: **the raw target-relative geometry does not need to be invented or reconstructed from a final hit result**. The remaining work is to derive additional per-trial and per-block metrics from these time series and wire them into the dedicated Settings Finder score.

Relevant implementation: RawAccelSensFinderMode.CaptureAimFrame() and RawAccelTelemetry.RawAccelAppliedSample. See also [Session Analysis Telemetry](SESSION_ANALYSIS_TELEMETRY.md) and the [Metrics Catalog, sections 3, 5 and 9](../SENSITIVITY_ACCELERATION_METRICS_CATALOG.md).

### 9.3 Distance to centre, distance to edge, and normalized error

For each target-relative sample, use:

- \(E(t)\): angular distance from crosshair to target centre, in degrees. Prefer the exact TargetErrorDeg / angular separation for the radial value.
- \(r(t)\): target angular radius, in degrees, from FocusRadiusDeg.
- \(\rho(t)\): normalized centre error, measured in target radii.

\[
\rho(t)=\frac{E(t)}{r(t)}
\]

Interpretation:

| Normalized error | Meaning |
|---:|---|
| \(\rho=0\) | Crosshair exactly at target centre |
| \(0<\rho<1\) | Crosshair inside the target's angular radius |
| \(\rho=1\) | Crosshair at the angular edge |
| \(\rho>1\) | Crosshair outside the target's angular radius |

Also calculate the signed angular edge margin:

\[
M_{edge}(t)=r(t)-E(t)
\]

Positive margin means the crosshair is inside the angular boundary; negative margin means it is outside. Keep the actual OnTarget ray / hitbox result as a separate ground-truth field because a spherical angular approximation and a real collider can differ at edges or with non-circular targets.

For every trial and tracking window, derive:

- minimum, median, mean, RMS and P95 normalized error;
- minimum distance to centre and minimum distance to edge;
- percentage of samples inside the target;
- time spent inside and outside;
- centre-biased versus edge-biased placement;
- normalized error at first entry, first stable acquisition and click;
- final residual error at trial end;
- radial error distribution, not only its average.

The normalized form makes target comparisons fairer when target radius or world distance changes. A 0.5-degree error is not equally serious for a large target and a tiny target.

### 9.4 Signed direction: undershoot, overshoot and side error

Radial distance alone cannot tell whether an endpoint is short, long, high, low or sideways. For each discrete flick / micro trial, construct a local target-space basis:

- \(\mathbf{a}\): the unit approach axis from the initial crosshair direction toward the target centre;
- \(\mathbf{e}(t)\): the target-centre residual vector from the current crosshair in the local angular plane;
- \(e_{\parallel}(t)=\mathbf{e}(t)\cdot\mathbf{a}\): signed along-axis residual;
- \(e_{\perp}(t)\): the perpendicular / cross-track residual.

Use one documented sign convention throughout: positive along-axis residual means the crosshair is still short of the target centre; negative residual means it has passed the centre. The perpendicular component measures how far it missed to the side of the intended movement axis.

From these values, derive:

- undershoot depth before reaching the near edge;
- centre-crossing time;
- far-edge overshoot depth after passing the target;
- perpendicular miss distance;
- direction of the final error;
- whether a correction moved toward or away from the target centre;
- number of repeated crossings through the target centre line.

An overshoot should not be inferred merely because the endpoint is outside the target. A cross-track miss can be outside the target without ever passing beyond its far edge. Classify **along-axis overshoot** and **cross-track miss** separately.

For a click, preserve both the two-dimensional click residual and its along-/cross-axis projections. The current Micro trial already stores normalized click error and basic overshot / undershot / exit information; the continuous trajectory can make those classifications more precise. Flick trials already store per-frame aim samples, but their result currently focuses on movement time, hit and misses rather than a full signed endpoint / overshoot summary.

### 9.5 Acquisition is a sequence, not one timestamp

Do not treat first contact with the target as equivalent to controlled acquisition. Derive separate timestamps:

1. **Stimulus time:** target becomes available.
2. **Movement onset:** first validated intentional camera movement, using a stable threshold / hysteresis rather than a single noisy frame.
3. **First target entry:** crosshair first intersects the target.
4. **First centre crossing:** trajectory passes the target-centre plane along the approach axis.
5. **Stable acquisition:** first entry followed by continuous in-target dwell for a task-defined duration without leaving.
6. **Click / confirmation:** the shot or selection is registered.
7. **Final / timeout state:** end of the trial.

Useful measures:

- onset latency, separately from movement time;
- time from onset to first entry;
- time from onset to stable acquisition;
- time from first entry to click;
- time from first entry to stable acquisition;
- total on-target dwell before click;
- longest uninterrupted dwell;
- number of exits and re-entries;
- time spent outside after the first entry;
- click error and edge margin at the actual click.

Use a task-configured stable-dwell threshold. Do not impose one universal duration on Flick, Micro and Tracking. This prevents a fast but unstable pass-through from being scored the same as a controlled acquisition.

### 9.6 Path quality and correction efficiency

For every discrete movement, derive the crosshair path from the initial view direction to the target:

- **Path length:** sum of consecutive angular displacements.
- **Direct displacement:** angular distance from the initial crosshair position to the target centre.
- **Path efficiency:** net angular displacement of the crosshair from the start to the measured endpoint divided by the cumulative path length over that same interval; it is bounded to 0–1.
- **Cross-track deviation:** accumulated perpendicular distance from the ideal start-to-target axis.
- **Curvature:** how much the path bends relative to the direct route.
- **Direction reversals:** meaningful reversals of movement direction, excluding tiny sample noise.
- **Correction count:** distinct post-onset movement corrections after the initial ballistic movement.
- **Target-progress efficiency:** reduction in normalized target error divided by movement path length. Keep this separate from geometric path efficiency.
- **Braking point:** when angular speed begins a sustained decline before target entry.
- **Peak angular speed and time-to-peak.**
- **Post-peak deceleration time and stopping distance.**

A useful correction is one that reduces target-relative error. A movement that increases error or crosses the target centre and leaves through the far side should be counted as an ineffective / overcorrecting action, not simply as additional movement.

Use robust filtering and minimum movement thresholds for path segmentation. Tiny sign changes caused by frame quantization or noise must not inflate correction counts.

Add the established pointer-path event measures described by MacKenzie, Kauppinen and Silfverberg (CHI 2001), adapted to angular target space:

- **Target Re-entry (TRE):** target entries after the first, where the crosshair enters, leaves and later re-enters the target region.
- **Task-Axis Crossing (TAC):** meaningful crossings of the ideal start-to-target axis during a discrete acquisition.
- **Movement Direction Changes (MDC):** changes in the along-axis direction of the crosshair path.
- **Orthogonal Direction Changes (ODC):** changes in the cross-track direction, which can reveal side-to-side correction instability.
- **Movement Variability (MV):** spread of path samples around their mean cross-track offset.
- **Movement Error (ME):** mean absolute cross-track deviation from the task axis.
- **Movement Offset (MO):** signed mean cross-track deviation, revealing a consistent directional bias.

These complement the existing overshoot, correction and path-efficiency metrics. They must be computed in the local angular target plane, normalized where appropriate, and aggregated per trial / sequence. Do not count tiny quantization-driven sign changes as meaningful events. The original pointing-device study found that path measures can expose differences that gross movement-time and error-rate measures miss; the exact thresholds and interpretation still require validation for this camera-control task. [MacKenzie et al., CHI 2001](https://www.yorku.ca/mack/CHI01.htm).


### 9.7 Tracking quality: position, lag, response to reversals and stability

For moving-target tracking, analyze the crosshair relative to the target at every sample. At minimum, report:

- on-target time percentage;
- normalized radial error median / RMS / P95;
- edge-margin distribution;
- continuous in-target dwell and exit/reacquisition counts;
- lag behind the target;
- lead / anticipation relative to target direction;
- error immediately before and after each target direction reversal;
- time to reverse the crosshair response after the target changes direction;
- overshoot / overrun after a target reversal;
- correction frequency and correction amplitude.

Do not rely on a single temporal RMSE as the entire tracking score. Research on pursuit tracking has shown that the interpretation of simultaneous cursor-target RMSE can be ambiguous in some task designs; spatial/event-aligned tracking error can add useful information when target and cursor direction changes are not matched. The study introducing TRACK compares temporal and spatial tracking error and reports improved precision for its spatial metric in its tested paradigm. Our two-dimensional camera-control task differs, so retain simultaneous target-relative error as a primary measure but add direction-change-aligned analysis rather than blindly replacing one with the other. See [Böttcher et al., TRACK (2023/2024)](https://link.springer.com/article/10.3758/s13428-023-02065-w).

### 9.8 Jitter analysis — distinguish aim wobble from input noise

“Jitter” must be separated into three different signals:

1. **Target-relative aim jitter:** rapid fluctuations of the crosshair-to-target error vector during tracking or stable acquisition. This is directly relevant to whether the player can hold the target.
2. **Game-observed output jitter:** rapid fluctuations in camera / crosshair movement observed by ValTrainer. This includes the combined effects of player corrections, driver transformation, game sampling and frame timing.
3. **Raw device / pre-driver input jitter:** physical device counts before Raw Accel. This is not currently guaranteed by the live Raw Accel Sens Finder telemetry and must never be inferred from AppliedDx / AppliedDy.

For the first two, calculate a low-frequency trend and a high-frequency residual from timestamped samples. Report:

- high-frequency residual RMS in degrees;
- high-frequency residual RMS normalized by target radius;
- P95 residual amplitude;
- frequency-domain power by validated bands;
- dominant oscillation frequency when sample quality supports it;
- direction reversal / correction rate;
- jitter while inside the target versus outside the target;
- jitter during steady tracking versus after target direction changes.

Do not use raw frame-to-frame differences as the only jitter measure. Frame timing varies, and differentiation amplifies quantization and noise. For spectral metrics, resample to a uniform time grid or use a method designed for irregular samples; verify Nyquist limits, timestamp gaps and dropped-sample counts. The analysis band must be chosen from the actual valid sample rate and validated on captured sessions, not hard-coded from a guessed mouse polling frequency.

The most important tracking jitter value for settings selection should be **target-relative error jitter**: the high-frequency variation of e(t), not merely the absolute camera motion. This measures whether the crosshair is wobbling around the target or holding a stable offset.

A reduction in game-observed jitter does not prove that the sensor or physical hand jitter was reduced. It may mean the curve produces a steadier output for the same movement, or that the player's corrections changed.

### 9.9 Target size, angular size, world distance and task difficulty

Keep these dimensions separate:

- **World distance:** physical game-space distance from the player/camera to the target, if available.
- **Angular target radius:** apparent target radius from the player's viewpoint.
- **Target amplitude:** angular distance from starting crosshair to target centre.
- **Target size / collider dimensions:** actual target geometry.
- **Movement speed:** the measured camera/crosshair response during the task; not physical hand speed.

Create near / medium / far target-range strata, but preserve angular target radius and amplitude as separate variables. A far target often appears smaller, but distance and angular size are not interchangeable. A small nearby target can be harder than a large distant one.

For each parameter candidate, report results by:

- near / medium / far world-distance group;
- small / medium / large angular target radius;
- short / medium / long target amplitude;
- horizontal, vertical and diagonal approach direction;
- flick, micro and tracking task family.

The existing generic Run Analysis catalog already describes short / medium / long target-range breakdowns and separate crosshair-placement, flick and tracking metrics. The dedicated Raw Accel Settings Finder needs equivalent stratification in its own per-candidate report. Do not allow an aggregate score to hide a profile that works only on one target distance or one direction.

### 9.10 Fitts throughput and effective target width

The current finder already has a Fitts-style difficulty term based on nominal target amplitude and radius, and its Micro score also penalizes click error. Keep these metrics, but add a sequence-level effective-throughput analysis for repeated, comparable target conditions:

\[
ID_e=\log_2\left(\frac{A_e}{W_e}+1\right),
\qquad
TP=\frac{ID_e}{MT}
\]

where \(A_e\) is effective movement amplitude, \(W_e\) is effective target width derived from the distribution of actual selection coordinates projected onto the task axis, and \(MT\) is movement time.

This is more informative than calculating throughput from the nominal target width alone because it accounts for the user's real endpoint spread. The established GoFitts / MacKenzie implementation describes calculating \(W_e=4.133\,SD_x\), \(ID_e\), \(A_e\) and throughput over a sequence of trials, not from a single trial. See [York University — Throughput calculation](https://www.yorku.ca/mack/FittsLawSoftware/doc/Throughput.html).

Do not replace raw hit rate or overshoot metrics with throughput. Report throughput alongside error distribution and completion rate so a candidate cannot appear better merely by trading accuracy for speed.

### 9.11 Which target-relative metrics exist today, and what is still missing?

| Analysis | Implemented evidence in the Synchronous Settings Finder | Remaining limitation / next validation |
|---|---|---|
| Crosshair-to-centre distance | Per-trial normalized error distribution, RMS / median / P95 and time-resolved target-relative trajectory | Validate repeatability across later sessions and unseen layouts |
| Distance to target edge | Signed edge-margin distribution, centre crossing, on-target state and edge occupancy | Human validation of edge behaviour across target geometry |
| Inside / outside target | Gap-safe dwell, exits / re-entries, Flick 80 ms stability, registered Micro / Tracking stable acquisition and post-exit reacquisition (15.5) | Player-selected Micro / Tracking dwell values still need repeatability validation |
| Flick timing / hit | Onset, first entry, centre crossing, stable acquisition, click residual, overshoot / underreach and correction path | Confirm the protocol on new-day and unseen-target sessions |
| Micro precision | Click error in target radii, along-axis / cross-track path, correction count / efficiency and registered stable dwell | Empirical validation of the selected Micro dwell and its repeatability |
| Tracking | Normalized error, on-target dwell, reversals, lag / lead, stable acquisition / reacquisition and gated target-relative jitter spectrum | Validate player-selected dwell and the spectrum under real Windows play |
| Jitter | Target-relative tracking residual RMS / P95 and frequency-domain summary when sample quality passes the gate | These are game-observed metrics, not sensor-level or physical-hand jitter |
| Near / medium / far | OA72 for Flick and Micro, 27 continuous distance × speed × reversal conditions for Tracking | Run each Tracking condition on both axes in one session. Distance changes preserve angular size in Tracking. |
| Movement path | Angular path length, net displacement, path efficiency, cross-track error, corrections, braking onset and stopping distance | TRE / TAC / MDC / ODC are not claimed as implemented named metrics; post-driver caveats remain |
| Physical input speed | Consent-gated Raw Accel Original Input (setExtraInfo) with device resolution, speed quantiles and curve exposure (15.4) | Not independent USB/HID capture; active kernel profile and callback batch timing remain unverified |
| Statistics | Six primary endpoints, fixed N, task priority, interaction registration for 30 or 45 endpoints, optional holdout NI planning | Verify pilot assumptions, repeatability and new-day robustness with real users. |

The Base Sens Finder varies G.TrialSens. Synchronous comparisons leave game sensitivity unchanged and vary the external profile between runs using the editor in 15.9 or Raw Accel itself.

### 9.12 Recommended decision model — do not let one score hide a failure

Use a layered decision process:

**Layer 1 — data-quality gates**

Reject or mark inconclusive any block with:

- wrong or unconfirmed Raw Accel profile;
- missing / mismatched target IDs;
- invalid timestamps or excessive frame gaps;
- dropped samples that compromise the metric;
- insufficient trials for a target-distance / size stratum;
- changed DPI, Device DPI normalization, game sensitivity, input mode or other supposedly fixed variables.

**Layer 2 — task-specific guardrails**

Before comparing total scores, verify that the candidate does not introduce an unacceptable regression in:

- hit rate;
- normalized endpoint error;
- overshoot / undershoot depth;
- stable-acquisition time;
- micro correction count;
- tracking on-target time;
- target-relative jitter;
- tracking lag and reversal response;
- physical movement distance / fatigue.

The acceptable loss is a **pre-registered, metric-specific non-inferiority margin** (δ), expressed in the metric's own units. It represents the largest practically tolerable loss, not the width of the confidence interval and not a power-analysis target. It must be chosen from the player's baseline context and practical meaning before any holdout result is observed; do not invent a universal percentage or derive δ after seeing the holdout.

For candidate-minus-baseline difference Δ, use the adjusted confidence interval [L, U]. For a higher-is-better metric, non-inferiority is established only when L > −δ; a resolved unacceptable regression requires U < −δ. For a lower-is-better metric, non-inferiority is established only when U < +δ; a resolved unacceptable regression requires L > +δ. If the interval touches or overlaps the harmful boundary, the result is inconclusive. A statistically worse point estimate may still pass non-inferiority when the full interval remains inside the pre-registered tolerance; this is not equivalence.

**Layer 3 — multi-objective comparison**

Keep separate outcome dimensions for Flick, Micro and Tracking. Show the candidate's trade-off profile instead of hiding everything in one scalar. Identify the Pareto-efficient candidates: a candidate is dominated when another candidate is at least as good on every important objective and strictly better on at least one.

Then use the user's selected task priorities (balanced / flick priority / tracking priority) only to choose among candidates that pass guardrails. Always show the individual metrics and the reason for the recommendation.

**Layer 4 — repeatability**

- Compare repeated blocks, not every frame as an independent experiment.
- Balance candidate order (ABBA / BAAB or a comparable randomized design).
- Reuse matched target seeds, amplitudes, radii and target trajectories between conditions.
- Repeat the best candidate against the current baseline in a later confirmation session.
- Prefer a stable candidate whose performance repeats over a one-block outlier.
- If two candidates are practically indistinguishable within uncertainty, retain the simpler / more conservative candidate rather than claiming a false optimum.

### 9.13 Additional recommendations for a stronger Settings Finder

1. **Use the target-relative error vector as the common measurement layer.** Flick, Micro and Tracking should all feed the same geometry, normalization, dwell and correction-analysis utilities. This avoids three task implementations using subtly different definitions of overshoot or error.
2. **Separate first-pass movement from correction phase.** Report ballistic movement time, first-entry time, correction time, total acquisition time and final click accuracy independently. This reveals whether a setting is fast initially but costly to stabilize.
3. **Use speed–accuracy curves, not just a single condition.** For every candidate, compare performance at multiple target amplitudes and target sizes. A profile that performs well only on large targets is not a universally good profile.
4. **Add a small factorial interaction check after the one-parameter sweeps.** The parameters are coupled. After finding provisional values, run a limited \(2\times2\) local comparison for the most important pairs:
   - Sync Speed × Motivity (anchor placement × dynamic range);
   - Gamma × Smooth (transition rate × tail shape);
   - optionally Motivity × Gamma if the earlier results show strong coupling.
   Do not run a huge exhaustive grid. The purpose is to discover interactions that a one-factor-at-a-time search can miss.
5. **Use coarse-to-fine adaptive search.** Screen a wide but small candidate bracket, discard clearly dominated regions, then refine around the best stable region. Stop when differences are smaller than practical significance or measurement uncertainty.
6. **Track user experience as a secondary signal — implemented.** After each scored Flick, Micro and Tracking block, ask for five independent 1–7 ratings: perceived control quality, smoothness, confidence, effort and fatigue. The scale direction is explicit: higher control / smoothness / confidence is favorable, while lower effort / fatigue is favorable. The player can mark an interruption and optionally take a rest break; elapsed rest seconds are stored for that task block. Captures remain per-task and per-session, are shown as descriptive averages only after screening outcomes are unblinded, and are never inferred from hit rate or movement geometry. They do not alter objective metrics, fixed-N, power, CIs or task-priority utility; automated subjective tie-breaking is deliberately deferred until its reliability is validated.
7. **Measure endpoint distribution, not just its mean.** Record bias, spread, skew and tails. A configuration may have a good mean error but a wide or asymmetric endpoint distribution. Effective target width / throughput provides a principled way to incorporate this variability.
8. **Keep a baseline anchor session.** Every recommended profile should be compared with the user's current confirmed profile under the same task protocol. Store all candidates and confidence, not only the final number.
9. **Do not overfit to one target layout.** Reserve a different target seed / layout or a later session as a holdout validation set. A candidate should generalize beyond the exact target sequence used to choose it.
10. **Keep physical-input claims separate from gameplay outcomes.** Use trusted pre-driver telemetry only when the existing replay-validation trust conditions are satisfied. Otherwise report what the player/camera did, not what the physical mouse supposedly did.

### 9.14 Proposed end-to-end analysis output for each candidate

Each candidate should produce a compact, inspectable report containing:

**Profile identity and capture quality**
- Imported profile snapshot, Gain state, Synchronous parameters and input mode.
- Actual configured DPI, Device DPI normalization, polling configuration and game sensitivity.
- Manual profile confirmation, sample counts, dropped-sample counts and timestamp quality.

**Crosshair control**
- Median / P95 / RMS normalized centre error.
- Median / P95 edge margin.
- On-target percentage, stable dwell and exits / re-entries.
- First-entry and stable-acquisition time.
- Click / endpoint error and along-axis / cross-track bias.
- Overshoot / undershoot frequency and normalized depth.
- Correction count, correction efficiency, path efficiency and settle time.

**Tracking**
- Normalized tracking error, on-target time, jitter residual RMS / spectral power.
- Lag / lead, direction-reversal response and reacquisition time.
- Results stratified by target movement speed and reversal events.

**Performance and effort**
- Effective Fitts throughput per comparable target sequence.
- Flick / Micro / Tracking results separately.
- Physical mouse travel when it is measured from a trustworthy source; otherwise label game-observed camera displacement.
- Subjective smoothness, control confidence and fatigue as secondary user feedback.

**Recommendation**
- Suggested parameter value and tested interval.
- Comparison with current baseline.
- Task-specific improvements and regressions.
- Confidence / uncertainty and repeatability.
- Any data-quality limitation or interaction that still needs confirmation.


## 10. Model-driven diagnosis and personalized recommendation engine

### 10.1 The Finder must explain causes, not react to isolated symptoms

The same visible failure can be produced by different parameter combinations. For example, an overshoot can result from an anchor that is too low, an excessive dynamic range, a steep transition, a global output scale, a directional mismatch, or an unstable correction strategy.

Therefore, the Finder must not use rules such as “overshoot means lower Gamma” or “jitter means raise Smooth” as direct automatic actions. It should:

1. Detect the exact task and target-relative failure pattern.
2. Check whether the failure is repeatable and tied to a particular movement-speed / target-difficulty condition.
3. Compare the observed response with the imported theoretical curve.
4. List the plausible parameter causes and the evidence that supports or weakens each one.
5. Run a controlled test changing only the parameter that can distinguish those causes.
6. State the recommendation, confidence, trade-offs and unresolved alternatives.

Every recommendation is a hypothesis supported by data, not an inference from a single miss.

### 10.2 Three linked evidence layers

The recommendation engine should combine three evidence layers, but never merge their meanings:

**Layer A — theoretical driver model**

- Imported Synchronous profile and device assignment snapshot.
- Gain mode, Motivity, Gamma, Sync Speed, Smooth, Domain, Range, speed cap and half-lives.
- Device DPI normalization and time / polling configuration.
- Theoretical input-speed → output-velocity curve.
- Effective sensitivity, actual Gain and local transition shape.

**Layer B — measured gameplay response**

- Crosshair-to-target error trajectory.
- Target entry, dwell, edge exits, re-entry and stable acquisition.
- Along-axis / cross-track endpoint error.
- Overshoot / undershoot depth, corrections and path quality.
- Tracking error, lag / lead, direction-reversal response and jitter.
- Camera angular velocity / deceleration and target hit outcomes.

**Layer C — experimental context and data trust**

- Game Settings DPI and its source.
- Resolved Raw Accel Device DPI normalization and matched device assignment.
- Player-selected sensitivity, fixed within the group.
- Input mode, Lp norm, Domain / Range, Output DPI and filter configuration.
- Profile snapshot, manual confirmation, timing quality, sample gaps and dropped data.
- Test order, task seed, block / session, warm-up state and user comfort / fatigue feedback.

The theory explains what a profile should do; gameplay explains what the player achieved; experimental context tells us whether the comparison is valid.

### 10.3 Model the full input-to-output response, not only sensitivity

Raw Accel's guide distinguishes output velocity, sensitivity and Gain:

\[
F(v)=\text{output velocity},\qquad
S(v)=\frac{F(v)}{v},\qquad
G(v)=F'(v)
\]

The output-velocity curve is the direct mapping from input speed to output speed. Sensitivity is the output/input ratio, while Gain is the local slope of output velocity versus input velocity. These are related, but are not interchangeable. [Raw Accel guide — Measurements from Input Speed](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#measurements-from-input-speed).

For the two Synchronous Gain modes, the evaluator must calculate them correctly:

- **Gain ON:** the selected Synchronous function is the Gain function \(G(v)\). Output velocity is its integral (with the driver's reference / zero-speed handling), and effective sensitivity is the running average \(F(v)/v\).
- **Gain OFF:** the selected Synchronous function is the legacy sensitivity function \(S(v)\). Output velocity is \(F(v)=vS(v)\), and the actual Gain is:
  \[
  G(v)=S(v)+v\frac{dS(v)}{dv}
  \]
  The legacy sensitivity curve must not be mislabeled as the actual Gain curve.

The Finder should generate three aligned graphs for every candidate:

1. Input speed versus output velocity.
2. Input speed versus effective sensitivity.
3. Input speed versus actual Gain / local response slope.

This allows the recommendation engine to tell the difference between “the cursor output is globally too fast”, “small speed changes produce a large output change”, and “the curve reaches its upper response region too early”.

A useful additional diagnostic is the dimensionless **response elasticity**:

\[
E(v)=\frac{d\ln F(v)}{d\ln v}
=\frac{vF'(v)}{F(v)}
=\frac{G(v)}{S(v)}
\]

It describes the percentage change in output velocity for a percentage change in input velocity. It helps compare response aggressiveness at different absolute scales. It is a theoretical curve descriptor, not a direct measure of the player's physical acceleration.

Also derive local slope / curvature descriptors around the transition:

- Maximum and median response elasticity over the player's relevant speed interval.
- Speed location of the steepest change.
- Width of the transition between chosen normalized response levels.
- How early the curve approaches its lower / upper plateau.
- Whether a speed cap truncates the region that the user would otherwise reach.

Use these as candidate-explanation metrics, not as standalone optimization targets. A mathematically smoother or more gradual curve is not automatically better if it causes slow acquisition or under-reaching.

### 10.4 Use the game's DPI value automatically, but preserve provenance

The Finder should use the DPI value already stored by the game rather than asking the player to enter it again. In the current Raw Accel Sens Finder code path this value is read from Main.I.Settings.Dpi.

There are two different DPI values in the experiment:

| Value | Source | Meaning |
|---|---|---|
| Game Settings DPI | Game settings / current Main.I.Settings.Dpi path | Configured mouse DPI used for the initial candidate scale and report context |
| Raw Accel Device DPI | Matched device entry in settings.json, or the applicable default-device configuration | If nonzero, Raw Accel normalizes input speed to its 1000-DPI reference domain |

Important implementation detail: the current game's DPI setting is documented in telemetry as configured by the user and not independently hardware-probed. Use it automatically, but label its provenance accurately. Do not claim that the program queried the sensor's live CPI/DPI.

The Raw Accel profile parser already reads both the default-device DPI field and each device's DPI field. The next implementation must resolve the applicable device entry consistently with the device-to-profile assignment. If the mapping is ambiguous, mark the normalization state unknown and do not silently apply a conversion.

DPI handling rules:

- If the matched Raw Accel Device DPI is zero / unset and the default configuration also resolves to no normalization, use the unnormalized counts/ms scale and scale the user's 400-DPI Sync Speed bracket in proportion to the Game Settings DPI.
- If the matched device's normalization is active, convert the empirical 400-DPI reference bracket to the 1000-DPI-normalized domain once. Do not multiply it by Game Settings DPI a second time.
- If the two DPI sources conflict or the device assignment is ambiguous, stop the automatic Sync Speed conversion and explain what is unknown.
- If Game Settings DPI is zero / invalid, do not silently assume 800 DPI in the new Settings Finder. Mark the candidate bracket unavailable until the configured value is restored or explicitly confirmed.
- Store GameDpi, GameDpiSource, RawAccelDeviceDpi, RawAccelDefaultDpi, DpiNormalizationState and ResolvedDeviceIdentity separately in the experiment header.

This rule preserves the user's existing empirical mapping while preventing a double-normalization bug.

### 10.5 Learn the player's movement-speed envelope when trustworthy input data exists

Sync Speed is only meaningfully anchored when the Finder knows the speed range the player actually produces. The recommended future analysis is a per-task input-speed distribution:

- P10 / P25 / P50 / P75 / P90 / P95 / P99 speed quantiles.
- Separate distributions for Micro, steady Tracking, tracking reversals, initial Flick, braking and post-flick corrections.
- Percentage of samples below, within and above the Synchronous transition region.
- Percentage of movement time spent near the low plateau, central transition and high plateau.
- Distribution of speed ratios \(v/s\), not only absolute speed.
- Separate horizontal, vertical and diagonal distributions if the input model is By Component or anisotropic.

A key feature is **curve exposure**: what percentage of a player's intentional movements falls into each part of the selected curve? This helps distinguish:

- Sync Speed too low: ordinary tracking / medium movements are already exposed to the high side.
- Sync Speed too high: most intentional movements remain on the low side and large sweeps must work harder to reach the desired output.
- A poor Gamma / Smooth combination: the player's normal movement distribution is concentrated inside a transition that changes too sharply or too gradually.
- Motivity too high: the same speed distribution traverses a very wide low/high response envelope.

However, current game-side AppliedDx / AppliedDy values are post-driver or potentially post-driver. Their frame-rate-normalized magnitude is not a trusted physical input-speed distribution. Do not use it to claim a raw hand-speed percentile.

The existing Raw Accel replay-validation path can conditionally compare a trusted original count pair from the driver's ExtraInformation channel with post-driver Raw Input. That is promising for offline physical-count reconstruction when its device matching, per-recording confirmation and timing assumptions pass. It is not yet a live pre-driver stream, and it does not prove exact USB report timing. Use the reconstructed distribution as a separately labelled, confidence-scored diagnostic only after validation; otherwise mark curve exposure unavailable.

### 10.6 Parameter identifiability — prevent one setting from impersonating another

Some settings can produce similar visible effects. The Finder must hold confounding variables constant and identify when a symptom cannot distinguish them.

| Interaction / confounder | Why it matters | Required handling |
|---|---|---|
| Sync Speed × Domain | The curve sees Domain-weighted speed. With scalar Domain \(D\), the effective raw-speed anchor is approximately \(s/D\). | Keep Domain = 1 for the initial Sync Speed search, or normalize the candidate anchor through the exact configured Domain. |
| Motivity × Gamma | Motivity changes both the low/high envelope and the \(\ln(m)\) denominator in the log-speed coordinate. | Do not interpret a Motivity change as only raising the ceiling; re-evaluate transition width. |
| Gamma × Smooth | Gamma scales log-speed displacement; Smooth bends the activation / tail shape. | Compare them separately first, then run a small interaction check. |
| Motivity × Range | Range scales the curve's deviation from unity: \(M_R=1+(M-1)R\). | Hold Range at 1 for the core Motivity experiment. Do not use high Range to imitate high Motivity. |
| Gain × every curve parameter | Gain changes whether the Synchronous shape defines sensitivity or Gain, and therefore changes output velocity. | Calibrate under the chosen Gain mode; do not transfer parameter winners from the other mode without a new validation. |
| Output DPI × curve scale | Output DPI is a global post-curve scale and can make the whole profile feel too fast / slow without changing its relative shape. | Keep Output DPI fixed during shape calibration. Diagnose global scale separately from transition shape. |
| Game sensitivity × Output DPI | Both affect final camera response, but the project requires game sensitivity to stay fixed. | Keep Game Sens unchanged within each group; if global scale is later tested, do so via a separate driver-side experiment. |
| Whole / Combined × By Component × Lp norm | Changes how two-dimensional counts become the speed supplied to the curve. | Freeze the mode and norm during all one-variable tests. |
| X/Y and directional ratios | Can imitate a curve problem that occurs only in vertical, horizontal or one travel direction. | Run horizontal, vertical, diagonal and mirrored-direction checks; flag axis mismatch instead of changing Sync Speed. |
| Half-life smoothing × Smooth | One changes time history; the other changes static curve shape. | Hold all half-lives fixed during Smooth tests; test them later as a distinct temporal-filter family. |
| Polling / time model × Sync Speed | Alters the speed estimate's time base and sample quality. | Record constant-time setting and configured polling; never scale Sync Speed by polling rate without a verified driver-model reason. |

A useful rule is to test global scale first, curve placement second, curve envelope third, and transition shape fourth. If the wrong layer is changed, the Finder may compensate one setting for another and produce a fragile profile.

### 10.7 Symptom-to-cause diagnosis matrix

These are diagnostic hypotheses. Each row requires a controlled follow-up before changing the recommended parameter.

| Observed pattern | Plausible causes | Evidence that helps distinguish them |
|---|---|---|
| Overshoot mostly on fast, large Flicks; Micro remains accurate | Sync Speed too low; Motivity too high; Gamma too sharp; global output scale too high | Compare overshoot by validated input-speed band, peak output velocity, along-axis depth and correction count. |
| Overshoot appears at many target amplitudes and movement speeds | Global output scale / Output DPI; game camera scale; motor-control issue | Compare normalized output response across tasks and directions; do not assume Sync Speed is responsible. |
| Fast flick begins well but crosses far edge and needs several corrections | Excessive high-speed response; braking / correction issue; steep transition | Separate ballistic phase, first entry, far-edge crossing, braking onset and post-entry correction. |
| Large targets are reached quickly but small targets become unstable | Dynamic range too wide; low-speed floor too low; excessive Motivity | Compare Micro normalized error, target-relative jitter, correction efficiency and the modeled low-speed response. |
| Large / distant target switches consistently under-reach while Micro is strong | Sync Speed too high; Motivity too low; global scale too low | Compare first-entry time, along-axis undershoot and required camera travel across large amplitudes. |
| Tracking is stable on straight segments but poor after target reversals | Output / scale half-life, response lag, or excessive movement inertia / correction | Measure direction-reversal response, lag / lead, overrun and recovery time. |
| Tracking error oscillates around the target with repeated edge exits | Curve transition sensitivity, player correction loop, or time-smoothing mismatch | Compare jitter spectrum, target-relative error, correction rate and whether oscillation is speed-band dependent. |
| Jitter rises only when hand speed crosses the transition | Gamma / Smooth / Sync Speed interaction | Compare modelled response elasticity over that movement-speed band and perform local controlled sweeps. |
| Jitter is similar in Micro and Tracking and unrelated to transition speed | Player motor variation, sample timing, sensor / OS / game capture noise | Do not change Gamma by default; validate timestamps and capture quality, then compare the same player's baseline. |
| Horizontal performance is good but vertical / diagonal is poor | By Component, Domain X/Y, X/Y curve, Y/X output ratio, camera pitch scale | Compare per-axis response and diagonal paths before changing global Synchronous parameters. |
| Target hit rate is unchanged but re-entry, dwell and correction count worsen | Unstable acquisition hidden by hit/miss scoring | Use full target-relative trajectory and stable-acquisition metrics; do not treat hit rate as sufficient. |

### 10.8 Recommended optimization sequence

The Finder should use a coarse-to-fine, dependency-aware sequence:

**Phase 0 — Validate the setup**

- Resolve the game DPI and Raw Accel normalization fields.
- Confirm the Synchronous profile snapshot and manual profile confirmation.
- Confirm the chosen X/Y sensitivities and FOV, input mode, DPI, time / polling configuration and fixed profile fields.
- Verify no hidden mismatch in profile assignment, Device DPI, Domain, Range, Output DPI, rotation, angle snapping or half-lives.
- Capture a baseline session using the player's current profile before changing any candidate.

**Phase 1 — Establish a safe reference profile**

- Keep Gain ON as the current project default hypothesis.
- Use conservative starting values for the initial sweep (the user's Motivity 1.25–1.5 bracket, Gamma 1.0 as baseline, Smooth 0.5 as the official baseline or Smooth 1.0 as the user's tracking-oriented comparison).
- Keep Domain = 1 and Range = 1 for the first core experiments where compatible with the user's intended profile.
- Do not assume these starting values are final recommendations; retain the user's current profile as the baseline comparator.

**Phase 2 — Find the input-speed anchor**

- Sweep Sync Speed using the game DPI and resolved Raw Accel normalization state.
- Use the empirical 400-DPI bracket as the coarse search prior.
- If trusted pre-driver / reconstructed input-speed distributions are available, refine candidate anchors around task-specific speed quantiles and curve-exposure bands.
- Otherwise, choose through end-to-end task outcomes and explicitly lower the confidence of any physical-speed explanation.

**Phase 3 — Tune dynamic range**

- Compare Motivity 1.25 and 1.5 first.
- Only test higher Motivity if the data shows repeatable large-sweep under-reaching with healthy Micro / Tracking guardrails.
- Evaluate the lower and upper response limits and how much of the player's actual movement distribution traverses the envelope.

**Phase 4 — Tune transition shape**

- Compare Gamma candidates at fixed Motivity / Sync Speed / Smooth.
- Compare Smooth candidates at fixed Gamma / Motivity / Sync Speed.
- Treat Smooth = 1 as a serious tracking-oriented candidate based on the user's reported experience, but test acquisition speed and lag.
- Revisit Gamma after Smooth and Smooth after Gamma because the response shape is coupled.

**Phase 5 — Re-anchor and local interaction tests**

- Run a short Sync Speed confirmation after Motivity, Gamma or Smooth changes.
- Run small local factorial tests for Sync Speed × Motivity and Gamma × Smooth.
- Add Motivity × Gamma only when earlier results show a meaningful interaction.
- Keep XY ratio and Rotation outside this first calibration family.

**Phase 6 — Independent confirmation**

- Compare the full recommended profile with the original baseline in a later session.
- Use unseen target seeds, target amplitudes and movement trajectories as a holdout set.
- Ensure the gains generalize to horizontal, vertical, diagonal, near, medium and far conditions.
- If the profile only wins on the calibration seed or one target-size stratum, do not call it an optimum.

### 10.9 Candidate selection — performance, robustness and comfort

Do not select the candidate with the highest single composite score automatically.

Use the following stages:

1. **Data-quality gate:** reject or mark inconclusive invalid profile, DPI mismatch, missing target frames, timestamp gaps, dropped samples or insufficient repetitions.
2. **Safety / performance guardrails:** require acceptable hit rate, endpoint error, overshoot, Micro precision, Tracking stability and response lag.
3. **Pareto comparison:** remove candidates dominated across all important objectives; preserve the trade-offs among remaining candidates.
4. **Task-priority preference:** use the player's immutable, pre-registered Balanced / Flick-priority / Tracking-priority policy only within the objective Pareto frontier. Normalize each endpoint improvement by its registered MDE, average the endpoints within each task, then combine Flick, Micro and Tracking using positive user-entered weights totaling 100%. Balanced is exactly one third per task; Flick / Tracking priority requires that task's weight to be strictly largest. This utility selects only a provisional candidate; it is not a probability or inferential endpoint. The existing six holdout non-inferiority guardrails remain mandatory and cannot be overridden by weights.
5. **Robustness:** prefer a candidate that performs consistently across blocks, sessions, directions and target sizes over a fragile single-condition winner.
6. **Comfort:** use perceived smoothness, control confidence, effort and fatigue as secondary evidence, never as a replacement for objective results.
7. **No-change outcome:** if candidates are practically indistinguishable within uncertainty, recommend retaining the current baseline rather than inventing a winner.

The Finder should report separate Flick, Micro and Tracking results even when it also presents an overall comparison.

**Implemented task-priority utility (Sections 15 item 8 / 11):** for each candidate on the Pareto frontier, calculate task-level practical improvement in MDE units:

- Flick: mean of \(\Delta\) hit rate in percentage points / Flick-hit MDE, reduction in overshoot percentage points / overshoot MDE, and reduction in underreach percentage points / underreach MDE.
- Micro: mean of \(\Delta\) hit rate in percentage points / Micro-hit MDE and reduction in median endpoint error / Micro-error MDE.
- Tracking: reduction in normalized-error RMS / Tracking MDE.

The overall utility is the weighted sum of those three task scores using the pre-registered task percentages. The same six endpoint MDEs that were registered for power planning are used; no new hidden scale or default is introduced. The score is reported in MDE units and is not a p-value, confidence interval, effect-size guarantee or replacement for the original family of endpoint results. Only Pareto candidates are ranked; a missing endpoint produces “score unavailable”, a utility tie within numerical tolerance produces “no unique winner”, and the baseline remains eligible for a legitimate retain-baseline / no-change result. The utility chooses a provisional holdout candidate. That candidate must still pass all six registered holdout non-inferiority guardrails before adoption; a weighted score cannot waive an inconclusive or inferior holdout result. Subjective feedback is displayed separately and is not folded into this utility.

### 10.10 Statistical design and human adaptation

A player learns the task and adapts to a new sensitivity profile. The measured difference can therefore include both profile effect and adaptation / order effect.

- Use a short, consistent familiarization period for every candidate before scoring.
- Balance candidate order across blocks and sessions.
- Reuse matched target seeds and target trajectories between conditions.
- Preserve rest breaks and avoid comparing a fresh candidate to a fatigued baseline.
- Separate practice / warm-up samples from scored samples.
- Use repeated blocks as the independent experimental units; do not treat every frame as an independent sample.
- Report confidence intervals / standard errors, sample counts and practical effect size.
- For a multi-candidate search, reserve an unseen holdout layout to reduce winner's-curse / selection bias.
- Use a confirmation session on a different day when the apparent improvement is small or close to the measurement uncertainty.
- Track interruptions, task timeouts, missed clicks and incomplete blocks rather than silently dropping them.

The existing Sens Finder core uses randomized / counterbalanced blocks and block-level comparison. The new parameter Settings Finder should retain this principle while adapting the test protocol to externally changed Raw Accel profiles.

### 10.11 Explain the recommendation in the player's language

The final recommendation should describe the pattern, not merely show a number. Example explanation templates:

- “Your large Flicks are faster at this setting, but far-edge overshoot and post-entry corrections also increase. The next test should raise Sync Speed slightly before reducing the whole acceleration range.”
- “Your Micro error is stable, but Tracking loses the target after direction reversals. The data points to response lag / smoothing rather than a low-speed sensitivity problem.”
- “Your current curve reaches the upper response region during ordinary Tracking. A higher Sync Speed is worth testing; the goal is to reserve the stronger response for deliberate fast movements.”
- “The lower Motivity candidate improves endpoint consistency but increases large-sweep travel. These two candidates are a genuine speed–control trade-off, not one clearly winning everywhere.”
- “The current session cannot identify a physical input-speed distribution because only game-observed post-driver movement is available. The recommendation is based on gameplay outcomes and has reduced confidence for the curve-exposure explanation.”

Always include:

- tested value and tested interval;
- comparison with the current profile;
- which task metrics improved / worsened;
- explanation grounded in the target-relative data;
- confidence and sample count;
- what parameter was deliberately held fixed;
- what interaction still needs confirmation.

### 10.12 Additional ideas for later versions

These are valuable extensions, but they should not block the first valid Settings Finder:

1. **Player-specific speed envelope model:** build a per-task distribution of verified input speeds and estimate where the player's precision-to-fast-movement transition naturally occurs.
2. **Bayesian / hierarchical candidate model:** pool evidence across repeated sessions while retaining player-specific effects and uncertainty. Do not pool users as if their mouse hardware, skill or movement technique were identical.
3. **Change-point detection:** detect the movement-speed region where overshoot, correction rate or target-relative jitter begins to rise sharply. Use this as a clue for Sync Speed / Gamma / Smooth interactions, not as a direct causal proof.
4. **Braking and stopping model:** estimate peak angular speed, time-to-peak, deceleration, stopping distance and overshoot as a function of target amplitude. This helps distinguish too much speed from poor braking control.
5. **Directional consistency map:** compare left/right/up/down/diagonal responses to reveal a profile that is stable only in one direction.
6. **Sensitivity adaptation / learning curve:** compare first and later blocks to estimate how quickly the player adapts to a candidate. A setting that initially feels unusual but stabilizes may differ from one that remains inconsistent.
7. **Profile robustness score:** measure the worst meaningful task-stratum regression, not just the average improvement. A useful setting should not collapse on one essential aim task.
8. **Counterfactual curve explorer:** for a measured or validated input-speed sample, show the theoretical output response each candidate would produce without applying it to live input. Clearly mark it as modelled / offline.
9. **User preference memory:** retain the player's preferred balance between precision, smoothness, large-sweep speed and fatigue, but never allow preference to override severe objective regressions silently.
10. **Automatic stopping rule:** stop refining when adjacent candidates' differences remain below practical significance across repeated blocks, or when data quality cannot support another conclusion.


## 11. First experiment: Gain A/B

### 11.1 Controlled variables

Use two externally configured profiles that differ only in Gain:

- Profile A: Gain OFF
- Profile B: Gain ON

Keep all of the following identical:

- In-game sensitivity follows the player's X and Y settings.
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

### 11.2 Trial ordering

Avoid running all A trials first and all B trials second. The current Synchronous Settings Finder implements a persisted eight-session comparison order for each baseline/candidate pair. A is the unchanged baseline and B is the one-parameter candidate. Schedules alternate between **ABBA-BAAB** and **BAAB-ABBA** as they are created. Each pattern contains four A and four B sessions, and the sum of their sequence positions is equal for both conditions, balancing a linear practice/fatigue trend.

Before every scheduled session, the player must manually load and confirm the expected profile, complete the configured unscored familiarization period, and acknowledge the configured minimum rest interval. Warm-up and rest durations are entered by the user when the schedule is created; the system does not invent defaults. The app checks that the imported settings snapshot matches the expected profile signature, but it cannot verify the live kernel driver's active state.

A valid scheduled run advances exactly one persisted slot. Invalid or mismatched runs do not advance the schedule and are excluded from the scheduled comparison. Only completed scheduled sessions feed screening estimates and recommendations; the initial baseline/candidate runs are exploratory previews used to define the pair. Holdout uses its own eight-session order after screening is complete and the six non-inferiority margins are registered.

The eight-session structure is an order-balancing design, **not** a power calculation or a guarantee of adequate precision. The experimental unit for uncertainty estimation remains the independent session, not every individual mouse sample treated as independent.

### 11.3 Primary comparison

The primary comparison should be **operational**: compare the two profiles with the same configured settings, including Output DPI. This answers the practical question: “Which profile works better when I switch only Gain?”

A separate normalized curve-shape experiment may later compensate for global output scaling at a shared reference point. It must remain separate from the operational test because normalization changes the question being answered.

## 12. Metrics for consistency and control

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

## 13. Telemetry and interpretation limits

Current Raw Accel session telemetry captures the movement observed by the game/ValTrainer path (for example, applied screen-relative movement). That movement may already have been transformed by the Raw Accel driver.

Therefore:

- Do not label the current game-side movement stream as raw physical hand velocity.
- Do not infer exact pre-driver physical speed bands from post-driver movement without a verified pre-driver source.
- The A/B experiment can still compare end-to-end player outcomes, because both conditions are observed through the same game-side path.
- Record the imported profile snapshot and manual confirmation separately. Manual confirmation is not proof that the live driver state was independently verified.
- Offline replay diagnostics are not evidence that a pre-driver stream is already available in the live Sens Finder path.

The finder should clearly distinguish measured gameplay outcomes, imported configuration values, user-confirmed state, and any future verified pre-driver telemetry.

## 14. Current implementation status and constraints (2027-01-02)

The Synchronous Settings Finder is a constrained prototype of this design, not yet the full research-grade optimizer described in Sections 8–13. The implementation deliberately blocks profiles whose input or output semantics are not yet modelled with sufficient fidelity.

### 14.1 Implemented in the current prototype

1. **Independent experiment path.** The Synchronous Finder reads immutable snapshots during play. The optional editor operates between sessions. It never modifies G.TrialSens.
2. **Game sensitivity and DPI provenance.** Preflight accepts positive finite sensitivity. Mouse Sensor DPI comes from Game Settings; the user must explicitly confirm the currently configured value before Finder preflight can pass. The legacy display default of 800 is not accepted as proof of hardware DPI. Raw Accel Device DPI is resolved separately; a matched device with no explicit Device DPI does not inherit Default Device DPI. An ambiguous assignment blocks conversion.
3. **Unified directional model.** Both Whole and By Component support directional calibration in the same Finder. Keep the input mode fixed per group. See 15.9.
4. **Formula fidelity.** Gain ON uses the official two-partition integration procedure and float-stored LUT samples. Effective Sensitivity is the integrated LUT divided by speed; Actual Gain is the derivative of the driver's piecewise-linear LUT output-velocity function. Gain OFF uses the legacy sensitivity curve and derives (G(v)=S(v)+vS'(v)). Output velocity, effective sensitivity and actual Gain remain separate.
5. **Exploratory setup and persisted profile-order schedules.** Press **B** to create a new baseline group and complete one exploratory baseline run. Complete one exploratory preview run for each one-parameter candidate; these previews define the compared profile snapshots but are not pooled into scheduled estimates. In Synchronous History, create an immutable order of complete eight-session blocks for each baseline/candidate pair. The stored pattern alternates between **ABBA-BAAB** and **BAAB-ABBA** across schedule creation. Every block has four A (baseline) and four B (candidate) sessions, an equal sum of sequence positions for both conditions, user-entered positive warm-up and minimum-rest durations, and a persisted next-slot index. Each session requires explicit manual profile confirmation, an unscored familiarization phase and a rest acknowledgement before scoring. The imported profile signature is checked against the scheduled condition; the live kernel driver's active state is not independently verified. Only valid sessions committed to the schedule enter screening analysis. A separate fixed-N holdout order is available only for the provisional winner after all screening orders are complete and the six non-inferiority margins are registered. Legacy groups without an order schedule retain their previous B/R/H workflow.
6. **Versioned pairwise-balanced target design (15.7 / OA72).** Every new baseline group uses target design oa72-pb-v1: 72 unique rows per discrete task, generated from the complete 3×3×8 distance × angular-size × direction grid with one preselected order-3 Latin square assigning the three amplitude levels for each direction. Flick distance spans 18–32 m; Micro spans 10–18 m. Angular radius uses 0.75×, 1.0× and 1.25× the radius of a 0.14-unit target at 18 m. Flick amplitude bands are direction-feasible terciles (horizontal 8–34°, vertical 8–14°, diagonal 8–20°); Micro uses 1.2–5.5° across directions. The eight approach directions are horizontal left/right, vertical up/down and four diagonals. Actual measured distance, angular radius, amplitude and direction are stored separately from the planned row.
7. **Pairwise coverage and scope.** OA72 contains 72 rows rather than all 216 combinations. Each 3×3 factor pair has eight rows per cell; each 3×8 factor pair has three rows per cell. The design matrix for the intercept, all four main effects and all six two-factor interactions has 68 columns and is checked for rank 68 before use. It therefore supports an identifiable first-stage pairwise model, but does not estimate three-way or four-way interactions. Each new Synchronous session contains 72 Flick + 72 Micro rows; the existing continuous Tracking task remains separate. Screening sessions for a group share a seeded target sequence; holdout uses a separate seed. Legacy groups with no target-design ID retain the prior 18 Flick / 24 Micro marginal protocol and are never retroactively relabelled.
8. **Timestamped discrete trajectory capture.** Every Flick/Micro trial stores the ordered game-observed crosshair-to-target yaw/pitch error, target angular radius, timestamp, click state, collider-hit state, world distance, target amplitude, actual strata, and (for OA72) the immutable design ID, row index, planned factor levels and planned amplitude band. Initial and final samples are included. The current payload cap is 4,096 samples per discrete trial; hitting the cap increments a dropped-capture counter and invalidates the session. New OA72 runs use schema 9 for continuous Tracking, with horizontal as the default for records missing direction; older history records remain readable without a target-design ID.
9. **Target-relative geometry and event timing.** The shared analyzer derives radial normalized error (ρ), angular edge margin, target-entry / exit / re-entry transitions, centre crossing, click-time residuals, signed along-axis overshoot and endpoint underreach, orthogonal cross-track miss, path length, net displacement, path efficiency, cross-track deviation, direction changes, correction count, movement variability/error/offset, peak angular speed, braking onset and stopping distance. Collider hit and angular on-target state remain separate.
10. **Acquisition event definitions (Section 15.5).** Movement onset is an operational threshold from the observed angular-speed trace (20th-percentile noise reference, peak-relative floor, clamped threshold and two consecutive samples); it is not a physiological onset measurement. First entry, centre crossing, onset-to-entry, entry-to-click, first-entry-to-stable, on-target dwell and time outside are separate. Flick retains its existing 80 ms continuous in-radius rule. Micro stable dwell, Tracking stable dwell and post-exit Tracking stable re-acquisition dwell are explicit immutable values registered by the player for the experiment group before scheduled sessions. A tracking re-acquisition requires an actual target exit after a reversal followed by the complete registered dwell; an already-on-target reversal is not a zero-ms reacquisition. Missing-sample gaps break continuous dwell.
11. **Tracking timeline, reversal and jitter analysis.** Tracking stores timestamped yaw/pitch target-relative error, angular target radius, target yaw/pitch velocity and view yaw/pitch, up to 50,000 samples in the legacy protocol and 216,000 in the 108 scored seconds of continuous cross-factor Tracking. The analyzer reports normalized mean/RMS/P95 error, a 0.25-second moving-trend residual RMS/P95 in degrees and target radii, target reversal error before/after, yaw/pitch reversal count, crosshair response lag/lead and reacquisition after reversal. These are game-observed temporal/geometry measures, not verified physical-hand or pre-driver jitter.
12. **Frequency-domain validity gate.** The tracking spectrum is withheld if the sample count, sample rate, timestamp gaps or interval regularity are inadequate. The current calculation requires at least 120 samples, at least 10 Hz median sample rate, a maximum gap no greater than max(50 ms, 3× median interval), interval coefficient of variation no greater than 0.25, and at least 128 uniformized samples for the FFT. The reported spectrum is a one-sided spectrum of the scalar magnitude of the target-relative high-frequency residual; it does not label frequency bands as physiological or hardware sources.
13. **Sequence-level Fitts throughput.** Fitts throughput is not computed per trial. Current sequences group successful Flick or Micro selections by task and angular-size condition while varying amplitudes. At least five successful comparable selections are required. Effective width uses \(W_e=4.133\,SD(x_{selection})\), where \(x_{selection}\) is the signed terminal crosshair error projected onto the approach axis relative to target centre; the initial target amplitude is not added to this coordinate. Effective amplitude is the mean measured initial angular amplitude, \(ID_e=\log_2(A_e/W_e+1)\), and throughput is \(ID_e/MT\), where \(MT\) is movement-onset-to-click time. Insufficient sequences remain unavailable.
14. **Session-level uncertainty and effect size.** Independent session values, not frames or individual trials, are used for uncertainty. The current reporting floor is three valid independent sessions per profile. Legacy unscheduled histories retain nominal Student-t 95% mean intervals and Welch 95% candidate-minus-baseline intervals. New fixed-N groups use Bonferroni-adjusted Student-t intervals for the six outcomes of each candidate at the registered family-wise alpha; the unchanged baseline is a shared reference and is not counted as an additional candidate family. Matched holdout uses a Welch interval with the registered alpha across the six guardrails. Independent-sample Cohen's (d) remains a descriptive effect-size measure. The three-session floor is only a reporting minimum; it is not a power calculation or proof of adequate precision.
15. **Matched holdout comparison.** A candidate is not reviewed from a lone holdout record. The current review requires at least three valid, independently captured holdout sessions for both baseline and winner, with the same group context and holdout seed. The six predeclared guardrails use Bonferroni-adjusted difference intervals at the study's registered family-wise alpha (default values are not supplied). Each experiment group must store six metric-specific non-inferiority margins before its first holdout; the values are user-entered in Synchronous History, validated, and locked after registration. Rate margins use absolute percentage points; endpoint and tracking-error margins use target radii. No project-wide numerical defaults are supplied. For higher-is-better outcomes the adjusted lower bound must exceed −δ; for lower-is-better outcomes the adjusted upper bound must be below +δ. A resolved unacceptable regression requires the entire interval to lie beyond the corresponding harmful boundary. Any interval touching or crossing that boundary remains **inconclusive**. The Finder blocks H until the policy is registered and refuses retroactive registration. A statistically worse point estimate can pass NI when it remains within the declared practical tolerance; this is not equivalence and not proof of population-level improvement.
16. **Three-layer explanation.** Each diagnostic reports (A) theoretical profile/curve descriptors, (B) measured target-relative Flick/Micro/Tracking outcomes, and (C) DPI/device/profile/time context and telemetry limits. Diagnoses are hypotheses with one discriminating next test; they never modify the external profile or game sensitivity.
17. **Quality gate and data integrity.** Each complete valid run contributes at most one independent session. Legacy groups retain the 18 Flick / 24 Micro gate. New OA72 groups require exactly 72 unique, planned-and-observed-valid Flick rows and 72 Micro rows, at least three valid samples per discrete capture, no more than three >50 ms timestamp gaps per trial / tracking stream, at least 120 Tracking samples, and no capture overflow. An unknown design ID, missing/duplicate row, wrong factor level, target-radius mismatch, distance-band mismatch or amplitude-band mismatch invalidates the run. Failed sessions remain inspectable but are excluded from candidate optimization.
18. **Counterbalanced profile-order workflow.** Comparison pairs use immutable locally persisted ABBA-BAAB / BAAB-ABBA blocks, four sessions per profile and equal summed order positions. The pattern alternates as schedules are created. Users enter positive warm-up and minimum-rest durations; values are locked. Each slot checks the expected imported profile signature, records manual confirmation, runs unscored familiarization and enforces the minimum wall-clock rest interval. Only a valid run matching the next slot is committed. Screening recommendations use only committed sessions from completed fixed-N schedules. The same 8-session order block repeats until the pre-registered N per condition has been reached. Holdout uses the same fixed N and cannot begin until every screening schedule is complete and margins are registered. This design mitigates a linear order trend; it does not remove all carryover, adaptation, fatigue or day effects.
19. **Power and fixed-N preregistration.** Before the first counterbalanced schedule, History requires one exploratory baseline and a valid preview for every candidate in the comparison family. The user enters pilot SD and smallest practically meaningful difference (MDE) separately for six primary outcomes: Flick hit rate, Micro hit rate, Flick overshoot rate, Flick underreach rate, Micro endpoint error and Tracking normalized-error RMS. Rate inputs use percentage points; normalized errors use target radii. Family-wise alpha, target power, the pilot-data source and an MDE rationale are also required. The candidate family and its multiplicity are frozen when the plan is saved. For each endpoint the current planning aid calculates a balanced two-sample normal-approximation requirement:
    \[
    n=\left\lceil \frac{2\left(z_{1-\alpha/(2m)}+z_{1-\beta}\right)^2\sigma^2}{\Delta^2}\right\rceil,
    \]
    where \(m=6\times\text{candidate comparisons}\), \(\sigma\) is the user-entered pilot SD, and \(\Delta\) is the user-entered MDE. The largest endpoint requirement is rounded up to a multiple of four sessions per condition so every comparison consists of complete eight-session ABBA/BAAB blocks. Screening and holdout schedules use that same fixed N. The rule is no interim efficacy look and no early stopping; invalid attempts do not count, and an inconclusive result is not extended retrospectively. No numerical MDE, SD, alpha or target-power default is supplied. After all screening schedules reach fixed N, the six endpoint intervals for each candidate use the registered family-wise alpha with Bonferroni adjustment across the full candidate × endpoint family; the shared unchanged-baseline reference is not counted as a separate candidate hypothesis, and these intervals are not presented during collection. The same alpha and six-comparison adjustment are used for the separate holdout guardrail intervals. The screening intervals describe endpoint means; they do not replace the candidate-versus-baseline holdout non-inferiority contrasts. This normal approximation is a planning aid, not a final design review or proof of achieved power. It treats session values as independent per-condition observations rather than fitting a within-person repeated-measures / serial-correlation model; that assumption needs study-design review. It is calculated for MDE detection and does not by itself guarantee adequate power for the separately pre-registered holdout non-inferiority margins; holdout decisions still use their own adjusted confidence intervals.
20. **Player-reported experience capture (Section 15.3).** Every completed schema-v5 session requires five independently reported 1–7 ratings after each scored Flick, Micro and Tracking block: perceived control quality, smoothness, confidence, effort and fatigue. The player may also mark an interruption and record an optional rest interval; task-specific summaries include descriptive means, independent session counts, interruption counts and mean rest duration. Summaries are exposed only after fixed-N screening outcomes are unblinded. Older schema-v1–v4 histories remain readable and are not retroactively populated. These reports remain secondary session data: they are not inferred from gameplay telemetry, added to the six objective endpoints, used in power calculations or confidence intervals, or used to change Pareto ranking or task-priority utility. Automatic comfort-based tie-breaking remains deferred pending reliability validation.
21. **Pre-registered player task-priority policy (Section 15 item 8).** After the six-endpoint power plan and before the first screening order, the player must register an immutable Balanced, Flick-priority or Tracking-priority policy, the applicable weights and a rationale. Balanced assigns exactly one third to each task; priority policies require three finite positive weights totaling 100%, with the selected task strictly highest. The utility is evaluated only among candidates on the objective Pareto frontier: each task score is the mean of its registered endpoint improvements normalized by the corresponding MDE, and the task scores are combined using the registered weights. These transparent MDE-unit scores are a provisional selection utility, not an inferential endpoint. Missing scores or ties within numerical tolerance produce no unique winner, leaving the baseline eligible for a retain-baseline / no-change outcome. The policy cannot be added after screening starts or applied retrospectively to existing studies. A provisional selection must still pass every registered holdout non-inferiority guardrail; task weights cannot override those guardrails.

### 14.2 Explicitly not implemented yet

- **Independent USB/HID capture.** A consent-gated Raw Accel `setExtraInfo` Original X/Y channel is now integrated into Synchronous sessions and reports. It preserves the signed count pair before Raw Accel's own transform, but reaches ValTrainer through post-filter `WM_INPUT`; it is not an independent USB/HID report capture, does not prove the active kernel profile, and does not recover kernel callback batch timing. Physical sensor-level jitter and independently verified USB report timing remain unavailable.
- **Empirical threshold calibration and reliability.** Section 15.5 now implements task-specific, immutable stable-acquisition rules, but the Micro / Tracking durations are player-registered operational criteria, not population-calibrated or automatically optimized thresholds. Their repeatability and suitability across different target layouts / sessions still require human validation.
- **Higher-order effects.** OA72 estimates main effects and all six two-factor blocks. It has four residual degrees of freedom per session. The 27-cell Tracking model omits three-way effects. Interaction power and MDE registration are covered in Sections 15.7.1 and 15.8.
- **Live directional validation.** Section 15.9 provides isolated profile comparisons and static response probes. Independent driver validation with signed input counts, timing, quantization and temporal smoothing remains outstanding.
- **Global optimization.** All six local parameter pairs and nearest-neighbor follow-ups are supported. Multi-factor response surfaces, hierarchical models and autonomous multi-study optimization still require separate study designs.
- **Different-day human confirmation and broader session robustness.** The persisted ABBA/BAAB schedule balances a linear session-position trend, but does not remove all practice, carryover, fatigue, interruption or day effects. Human playtesting and later-session confirmation remain required.

### 14.3 Validation required before production recommendations

The headless regression checker now exercises the official Gain LUT golden values and derivative, DPI/profile preflight, controlled-variable isolation, baseline-group rules, target-relative trial geometry, task-specific stable acquisition and post-reversal re-acquisition, sample-gap dwell invalidation, immutable acquisition-policy persistence and schedule gating, path metrics, Fitts sequence minimums, tracking reversals and response lag, spectrum validity / suppression, independent-session confidence intervals and effect sizes, holdout non-inferiority boundary / regression guards, counterbalanced profile-order sequence and session progression, power-plan endpoint validation, multiplicity, fixed-N rounding, immutable profile-family registration, pilot-context consistency, schedule-to-plan integrity, family-wise adjusted screening interval coverage, player-feedback validation and persistence, task-priority policy validation, Pareto-scoped weighting, priority-dependent selection outcomes, utility-tie handling, OA72 row generation, pairwise balance, full-rank 68-column model validation, planned-versus-observed target checks, duplicate/missing-row rejection and session-level interaction summaries. The Godot CI workflow runs this checker after building the Godot C# assembly.

Passing deterministic tests validates the specified implementation and data-integrity guards; it does **not** establish a population-level performance improvement, eliminate all practice/order effects, or prove the pilot inputs and MDE values are appropriate. The fixed-N calculation is a normal-approximation planning aid. Human playtesting on later sessions/different days, independent confirmation, and a review of whether the holdout NI margins need a separate power calculation remain required before making general recommendations.
## 15. Open questions / next research steps

The following list tracks the next research steps after the current Section 14 prototype. Completed items are marked explicitly; unresolved items must not be inferred from game-side trajectories or assigned arbitrary defaults.

1. **Counterbalanced profile order (Sections 11.2 / 9.12) — implemented in the current prototype.** Every baseline/candidate pair can now receive a persisted eight-session ABBA-BAAB or BAAB-ABBA order, with four sessions per profile, equal summed sequence positions, alternating schedule patterns, user-entered immutable warm-up/rest durations, manual profile confirmation, an unscored familiarization phase, rest enforcement, and exact next-slot validation. Screening and holdout results are restricted to valid completed schedule records. The remaining limitation is that the app checks the imported settings snapshot and user confirmation, not the active kernel driver; different-day human confirmation and broader robustness validation remain separate research requirements.
2. **Meaningful-effect threshold, power and stopping rule (Sections 9.12 / 10.10) — implemented in the current prototype.** Synchronous History now registers pilot SD and MDE for six primary endpoints, family-wise alpha, target power, pilot source and MDE rationale before any order schedule is created. It freezes the exact candidate family and candidate × endpoint multiplicity, calculates N per endpoint using the existing balanced two-sample normal approximation with Bonferroni correction, takes the largest N, then rounds upward to a complete four-per-condition ABBA/BAAB block. Every screening and holdout order uses the fixed N. The stopping rule is no interim efficacy look or early stop; invalid runs do not count, and inconclusive results are not extended retrospectively. No scientific default values are supplied. Remaining limitations: the calculation depends on the quality and appropriateness of the user's pilot SD/MDE inputs, uses a normal approximation, is not a final design review, and does not guarantee adequate power for the separately registered holdout NI margins. Different-day human confirmation and robustness remain separate requirements.
3. **Comfort, effort, confidence and fatigue (Sections 9.13 / 10.9) — implemented for capture and descriptive review.** Every completed schema-v5 session now requires one independently reported five-item 1–7 rating after each Flick, Micro and Tracking block. The UI records and displays task-specific means, independent session counts, interruption counts and mean rest duration. Keyboard capture uses number keys 1–7, `I` to mark an interruption, `R` to start a rest and `P` to continue after the rest or skip it. Older schema-v1–v4 history remains readable and is not retroactively populated. Subjective scores remain secondary and separate from the six primary endpoints, fixed-N plan, confidence intervals, Pareto objectives and automated task-priority utility. They are not synthesized from gameplay telemetry; automatic comfort-based tie-breaking remains deferred pending reliability validation.
4. **Independent USB/HID capture (Sections 10.4–10.5 / 13) — partially implemented through Raw Accel Original Input.** Section 15.4 now reads `setExtraInfo` from the read-only Raw Accel settings snapshot, matches the full Windows Raw Input interface path to the stored BusQueryDeviceID prefix, and accepts signed Original X/Y only for a uniquely resolved device/configuration and an explicitly consented recording. F9 grants or revokes consent for the current Synchronous Finder recording; revocation scrubs previously buffered original pairs while preserving post-driver deltas. Timing follows Raw Accel's driver rule: Poll Time Lock with a configured polling rate uses the fixed interval `1000 / PollingRateHz`; Auto uses a labelled WM_INPUT inter-arrival estimate, with the minimum clamp set to `1000 / PollingRateHz` when a rate is configured and otherwise the saved `minimumTime`, plus the saved maximum clamp. Per-device P10/P25/P50/P75/P90/P95/P99 speed distributions and task-specific curve exposure are connected to Synchronous History, the Raw Accel telemetry sidecar/Replay header and Native Session diagnostics. This is the driver's original count pair before its own transform, not an independent raw USB/HID report or proof of physical hand velocity. It does not expose sensor-level jitter or the driver's hidden callback batch boundaries. Independent USB/HID capture and cross-clock validation remain future work.
5. **Task-general stable acquisition (Section 9.5) — implemented in 15.5.** Flick retains the existing 80 ms continuous in-radius rule. Before a scheduled comparison or factorial study, the player registers immutable Micro stable dwell, Tracking stable dwell and post-exit Tracking stable re-acquisition dwell values plus a rationale. The same policy snapshot is persisted with each run and factorial plan. First entry, first stable acquisition, click, exits/re-entries and reversal reacquisition remain distinct. Stable Tracking re-acquisition is reported only after an actual post-reversal target exit and a full continuous in-target dwell. A sample gap greater than three local median intervals breaks the dwell; unobserved time is not counted. Existing exploratory / legacy records without a registered policy keep missing Micro/Tracking stable-acquisition fields unavailable rather than receiving guessed retroactive values. Remaining research is empirical validation of the player-chosen thresholds and their repeatability across sessions / target layouts.
6. **Factorial interaction studies.** Section 15.6 supports all six pairs across Sync Speed, Motivity, Gamma and Smooth. Each 2×2 experiment uses its own immutable study, pilot assumptions, family-wise intervals and fresh sessions. A narrower follow-up requires a new baseline.
7. **Target design.** Sections 15.7–15.8 cover OA72 and 27 continuous Tracking conditions per axis. See 15.7.1 for the 30-outcome plan and the optional joint 45-outcome family.
8. **Task-priority policy and composite decision (Sections 10.9 / 11) — implemented in the current prototype.** After the six-endpoint power plan and before the first screening order, the user must pre-register Balanced, Flick-priority or Tracking-priority, the applicable weights and a rationale. Balanced is exactly 100/3% per task. Priority modes require three finite, positive weights totaling 100%, with the selected task strictly greater than both others. For candidates on the objective Pareto frontier only, task scores are means of registered endpoint improvements divided by the corresponding MDE; the overall utility is the weighted sum of Flick, Micro and Tracking scores. Scores are transparent MDE units, not inference. An unavailable score or tie within numerical tolerance yields no unique winner; the baseline remains eligible for a retain-baseline / no-change outcome. The policy is immutable and cannot be registered after screening starts. The selected profile remains provisional until it passes all six existing holdout non-inferiority guardrails; task weights cannot override them. Existing fixed-N groups created before this policy remain Pareto-only and cannot be reweighted retrospectively.
9. **By Component and directional profiles.** Use Synchronous for either input mode. See 15.9.
10. **Session robustness.** Section 15.10 adds an optional 24-hour holdout delay, fresh-layout and interruption checks, plus separate NI planning. Real cross-day validation, practice effects and fatigue still need playtesting.
11. **Raw Accel original-count / replay data (Section 10.5 / 13) — live integration implemented with explicit provenance limits.** The consent-gated `setExtraInfo` Original X/Y path is now exposed in the Synchronous experiment record and replay-associated telemetry; the exact profile snapshot, device mapping source, DPI normalization state, time source, integrity counters, consent transitions and limitations are stored with the result. It remains a separate evidence channel from post-driver game movement and does not claim USB/HID capture or live kernel-driver verification. Offline deterministic driver replay and independently captured USB/HID reports remain separate validation paths.

The implementation deliberately reports only evidence it can support. A missing telemetry source or an unapproved experimental threshold remains unavailable / unresolved; it is never replaced with a guessed number. The persisted ABBA/BAAB order balances a linear session-position trend, but does not remove every practice, carryover, fatigue, interruption or day effect.


### 15.4 — Consent-gated Raw Accel Original Input (implemented)

The live Synchronous Finder integration uses Raw Accel's optional `setExtraInfo` field. The driver writes the two signed 16-bit original count values into `MOUSE_INPUT_DATA.ExtraInformation` before applying its own transform. ValTrainer reads that field only while the player has granted F9 consent for the current recording. This makes it a Raw Accel-preserved pre-transform count channel, not a USB/HID report stream: the packet is still observed through the Windows Raw Input path after the filter stack.

- **15.4.1 Device Configuration:** `setExtraInfo`, Device DPI, polling/time-lock and min/max timing are parsed from `defaultDeviceConfig` and per-device `config`. The full Raw Input interface path is matched against the Raw Accel BusQueryDeviceID prefix. A unique per-device entry takes precedence; an unmatched path may use the explicit default configuration; missing paths and ambiguous matches fail closed.
- **15.4.2 Recording Consent:** F9 enables the channel only for the current Synchronous Finder session. Consent action, monotonic timestamp, UTC timestamp and source are persisted. Turning it off immediately clears buffered Original X/Y and `ExtraInformation`; post-driver `LastX/LastY` remains unchanged. Consent is off by default.
- **15.4.3 Trusted Original Input:** The 32-bit ExtraInformation union is decoded as signed X in the low 16 bits and signed Y in the high 16 bits, matching the Raw Accel driver assignment. The pair is trusted only when the current recording has consent, the settings snapshot is valid, the device maps uniquely and `setExtraInfo` is enabled for that device/default configuration. This does not independently verify the active kernel state.
- **15.4.4 Timing and Integrity:** Poll Time Lock with a configured polling rate uses the fixed interval `1000 / PollingRateHz`. Auto timing estimates per-device intervals from consecutive WM_INPUT timestamps; Raw Accel sets the effective minimum clamp to `1000 / PollingRateHz` when a rate is configured, otherwise it uses the saved `minimumTime`, and it applies the saved `maximumTime` clamp. Non-monotonic timestamps, non-positive intervals, long gaps, clamped intervals, dropped packets, callback errors and read errors are counted. Auto intervals remain estimates because WM_INPUT does not expose Raw Accel's kernel callback packet-batch boundaries.
- **15.4.5 Speed Distribution:** Quantiles are computed separately per resolved device and task. Device DPI of zero keeps counts/ms; a non-zero Device DPI converts to Raw Accel normalized inches/second. Missing or invalid DPI withholds speed quantiles and curve exposure rather than assuming the counts/ms domain. Synchronous Curve Exposure uses the existing Gain/Legacy evaluator with the imported profile's cap, Domain, Lp norm and Range. Low/transition/high percentages are weighted by each valid sample interval (Auto timing remains estimated). It is withheld for unresolved Device DPI, active stateful half-life filters, non-neutral rotation/snapping/directional output ratios or unsupported curve modes.
- **15.4.6 Integration and Tests:** The summary is saved in the Synchronous History record, the `.ratt.json` Raw Accel sidecar / Replay metadata and the Native Session analysis report. Deterministic tests cover device path matching, per-device/default precedence, ambiguous mappings, consent/revocation, signed pair decoding, timing, DPI normalization, quantiles and curve exposure. A live Windows mouse test is still needed to confirm that the target Raw Accel installation is actually emitting the field throughout a recording.

The implementation deliberately names this channel **Raw Accel Original Input**, not raw HID or physical-hand telemetry. It can support the driver's own input-speed distribution when its device/time configuration is resolved, but cannot establish a sensor's USB report timing, physical hand motion in space, or active kernel-driver profile state.

### 15.5 — Task-general stable acquisition (implemented)

Section 9.5 defines acquisition as a sequence of distinct events. The Finder now implements the same task-aware lifecycle instead of treating first target entry as control acquisition or applying one universal dwell duration to Flick, Micro and Tracking.

- **Immutable acquisition policy:** Synchronous History stores one policy per experiment group. Flick is fixed at the existing 80 ms threshold. The player must enter positive finite Micro stable dwell, Tracking stable dwell and Tracking stable re-acquisition dwell values (each no greater than the 20,000 ms Tracking task window) and a rationale. No Micro / Tracking threshold is silently assumed. The policy must be registered after exploratory baseline / preview sessions and before any counterbalanced screening / holdout order or factorial plan. New profile-order schedules use schema 3 and embed the policy snapshot; new factorial plans use schema 2 and embed the same source-group policy. Legacy profile-order schema 1/2 and factorial schema 1 studies may finish under their original protocol without Micro / Tracking stable-acquisition fields. They are never assigned a threshold retrospectively; a new baseline group is required for a 15.5-controlled comparison.
- **Flick and Micro discrete tasks:** Both use the same geometry engine, but their stable-dwell values are task-specific. First entry and first centre crossing stay separate. Stable acquisition is the first in-target segment whose uninterrupted duration reaches the configured threshold; leaving the target resets the dwell. The analyzer still reports entry-to-click, click state, total on-target dwell, longest uninterrupted dwell, exits, re-entries and time outside separately. A session without a registered acquisition policy may still be used as an exploratory preview; Flick's existing 80 ms field remains available, while Micro stable fields remain unavailable.
- **Tracking acquisition:** The continuous Tracking stream reports first entry and stable acquisition under the separately registered Tracking dwell. Reversal entry-reacquisition remains a distinct backward-compatible measure; the first re-entry must be observed within the existing two-second reversal-event window. Stable re-acquisition is recorded only after a target reversal is followed by a real exit from the angular target and a later in-target segment that completes the registered re-acquisition dwell; that dwell may finish after the two-second first-entry window when the full segment is present in the same Tracking capture. A reversal while continuously on target cannot produce a zero-ms reacquisition. If the first re-entry is too brief, it remains an entry event; a later qualifying segment may establish stable re-acquisition.
- **Sampling continuity:** A gap greater than three times the local median sample interval splits an in-target segment. The missing interval contributes no dwell time and cannot bridge two otherwise separate entries. This is a data-continuity guard, not another task-performance threshold. Existing session integrity checks remain in force.
- **History, metrics and decision boundaries:** Run records embed the immutable policy snapshot; factorial plans also bind to the source baseline's policy. History reports Micro stable-acquisition median / success rate, Tracking first-entry / stable-acquisition time and rate, Tracking stable re-acquisition, and target exits / re-entries / reversal counts. These are secondary descriptive / Pareto measures; they do not change the six primary fixed-N power endpoints, MDEs, confidence intervals or holdout guardrails. Aggregation withholds rates when the applicable task criterion was not registered; it does not misreport missing criteria as a 0% success rate.
- **Regression coverage and remaining validation:** Deterministic checks cover threshold validation, Micro dwell reset on exit, gap-separated dwell, Tracking first-entry-to-stable, post-reversal stable re-acquisition and the no-exit case, policy persistence and its binding to factorial runs. Passing these tests verifies implementation only. The numerical Micro / Tracking dwell choices remain player-defined and need empirical repeatability / human confirmation; no automatic optimizer currently chooses them.

### 15.6 — Factorial interaction experiments and coarse-to-fine refinement (implemented first stage)

This stage follows the single-parameter comparisons. It estimates whether changing two Synchronous parameters together produces an effect that cannot be explained by their individual main effects. It is a separate experiment type; factorial sessions are excluded from the legacy 15.1/15.2 candidate aggregation, screening uncertainty and holdout recommendation pipeline.

- **Supported pairs.** Sync Speed × Motivity, Sync Speed × Gamma, Sync Speed × Smooth, Motivity × Gamma, Motivity × Smooth and Gamma × Smooth. Whole/Combined uses X. By Component tests one selected axis at a time.
- **Four fixed cells:** 00 is the exact unchanged source baseline; 10 changes only factor A; 01 changes only factor B; 11 changes both. The source profile signature and candidate identity anchor cell 00. Every cell has its own stable candidate ID and exact imported-profile signature. All non-selected profile settings and experiment context remain unchanged. For every pair involving Sync Speed, Domain and Range must both be 1 on the tested curve (and on both axes for Whole/Combined), so the Sync Speed reference and output envelope are not confounded. Gamma × Smooth may use a non-neutral but fixed Domain/Range context.
- **Pre-registration:** The user supplies both alternative parameter levels, family-wise alpha, target power, warm-up, minimum rest, pilot SD source, MDE rationale, and a pilot SD/MDE pair for each of the six primary endpoints. No parameter, SD, MDE, alpha, power or timing default is silently supplied. The plan is persisted as an immutable fixed-N schedule before the first session. One source-baseline run can anchor one factorial study; a later refinement requires a fresh baseline.
- **Interaction-specific sample size:** The family includes six primary endpoints × three contrasts (A main effect, B main effect and A×B interaction), so m = 18. For balanced independent per-cell sessions, the difference-in-differences contrast has variance 4σ²/n. The existing two-group normal-approximation planner is therefore called with an effective pilot SD of √2 × σ, family-wise alpha and 18 comparisons. The largest endpoint requirement is rounded upward to a multiple of four sessions per cell, allowing complete eight-session mirrored blocks. This is a conservative planning approximation, not a repeated-measures model or a guarantee that the user-entered pilot SD/MDE assumptions are correct.
- **Order and session integrity:** Every eight-session block contains each cell exactly twice in mirrored positions (each pair of positions sums to 9); a seeded permutation changes the block order while preserving balance. The next expected cell is fixed before collection. Each run requires the exact candidate/profile signature, unchanged experiment context, manual Raw Accel profile confirmation, unscored warm-up, rest acknowledgement and the minimum wall-clock rest since the previous valid run. Invalid attempts are retained for inspection but do not advance fixed N. The active kernel-driver state is not independently verified, and file edits are performed between runs only.
- **Inference:** Each of the six endpoints is analyzed from independent session values within the four cells; frames, clicks and trials are not treated as independent sessions. Welch–Satterthwaite linear-contrast intervals use Bonferroni adjustment across all 18 registered hypotheses. Main effects are marginal mean differences; the interaction is the difference-in-differences μ11 − μ10 − μ01 + μ00. A contrast is marked practically resolved only when its entire adjusted interval lies beyond the registered MDE in one direction; an interval that merely excludes zero, or a point estimate larger than MDE while the interval overlaps the MDE boundary, is not enough. The analysis reports per-cell means, all three contrasts for each endpoint, and the multi-endpoint Pareto cells. No single cell is imposed as a winner when trade-offs remain.
- **Coarse-to-fine follow-up:** If adjusted evidence resolves a main effect or interaction and there is a unique Pareto cell, History proposes that cell as the next baseline and the midpoint between the registered low/high levels for each factor as narrower alternatives. If several Pareto cells remain, no automatic refinement center is selected. In either case the user must manually choose/apply a profile, capture a new independently confirmed baseline in a new group and register a new fixed-N study. The suggestion is a local search aid, not a claim of global optimality. Unsupported, inconclusive or non-unique results do not trigger refinement.
- **Regression coverage:** The headless checker now exercises cell generation and baseline identity, factor isolation, neutral Domain/Range gating, non-neutral-but-fixed Gamma/Smooth context, mirrored-order balance, 18-hypothesis power planning, validation against altered identities/sample targets, Welch–Satterthwaite difference-in-differences, Pareto/contrast analysis and exclusion from the legacy single-factor recommendation path.

Factorial contrasts stay separate from ordinary profile-selection and holdout data. No study edits a driver profile automatically.

### 15.7 — Pairwise-balanced cross-factor target design (OA72; first stage implemented)

The previous 18-Flick / 24-Micro target list balanced each factor marginally, but did not support a joint estimate of the factors' two-way interactions. New baseline groups now register the immutable design ID oa72-pb-v1. The old target protocol remains available to existing history groups and is never relabelled retroactively.

- **Factors and levels:** D = world distance (Near / Medium / Far); S = angular target radius (0.75× / 1.0× / 1.25× the radius of a 0.14-unit target at 18 m); A = target amplitude (Short / Medium / Long); R = eight mirrored approach directions (horizontal left/right, vertical up/down, and four diagonals). Flick distance spans 18–32 m; Micro spans 10–18 m.
- **72-row construction:** Rather than running the complete 3×3×3×8 = 216-cell cross-product, the generator includes every D×S×R combination once (3×3×8 = 72). For each direction it assigns A using one of eight preselected order-3 Latin squares over the D×S grid. The selected square set keeps all six pairwise cross-products balanced and is validated in code. Each 3×3 pair cell appears eight times; each 3×8 pair cell appears three times. Each 3-level factor has 24 rows per level and each direction has nine rows.
- **Run order:** Each task's 72 rows are shuffled in seeded pairs of opposite approach directions at the same amplitude level. Pair order and direction order within each pair are randomized by the run seed. This keeps the exact OA72 row set and pairwise balance while reducing cumulative yaw/pitch drift from long sequences of targets on the same side. Baseline/candidate screening repeats use the same seed; holdout uses a separate seed.
- **Direction-feasible amplitudes:** Short / Medium / Long are three equal-width *within-direction* amplitude bands, because a 34° vertical or diagonal offset may be infeasible under the game camera's pitch limits. Flick uses horizontal 8–34°, vertical 8–14°, and diagonal 8–20° feasible ranges; Micro uses 1.2–5.5° in all eight directions. The model therefore treats amplitude level as a relative level within the direction's feasible range, and the Amplitude × Direction term tests whether that relative progression behaves differently across directions. The exact planned band and actual measured initial angular amplitude are both saved. Pitch clipping or any measured amplitude outside its planned band invalidates the capture rather than silently reclassifying it.
- **Model identifiability:** The joint design matrix contains 68 columns: one intercept, 13 main-effect degrees of freedom and 54 degrees of freedom across the six two-factor interaction blocks. The generator performs an explicit rank check and refuses to run unless the matrix has rank 68. The 72-row design therefore makes all six two-factor terms jointly identifiable under the registered model; it does not estimate three-way or four-way interactions.
- **Run protocol and compatibility:** Every new OA72 Synchronous run contains 72 Flick rows, 72 Micro rows and 27 continuous Tracking conditions per axis. Baseline and candidate screening runs share the same deterministic target sequence; holdout uses a separate target seed. Scheduled candidates, holdout and factorial sessions inherit the source baseline's target-design identity. A baseline/candidate mismatch blocks the session. A legacy group with an empty design ID keeps the original 18-Flick / 24-Micro protocol and original randomization seed.
- **Session integrity and persistence:** Each capture stores the target-design ID, unique row index, planned factor levels / strata and planned amplitude bounds next to the measured geometry. A new run is valid only when both tasks contain all 72 unique rows and every planned factor matches the observed distance, angular radius, amplitude and direction within the documented tolerances. New OA72 runs use schema 9 for continuous Tracking, with horizontal as the default for records missing direction; old records remain readable.
- **Interaction analysis:** For each independent session and each of the five supported outcome families (Flick hit / overshoot / underreach; Micro hit / endpoint error), the analyzer fits the full joint 68-column model, extracts each of the six two-factor interaction blocks and reports the zero-sum interaction RMS and maximum absolute cell effect. History reports 30 task/metric/pair summaries. Where at least three independent valid sessions and non-zero session-level variance exist, it shows a mean interaction-RMS interval with Bonferroni adjustment over the six factor pairs for that task/metric. The interval describes the session-level RMS summary, not a confidence interval for every model coefficient.
- **Interpretation boundary:** The six primary candidate-level fixed-N endpoints and the 15.2 power plan remain unchanged. They do not power the target-interaction outcomes. A 72-row model has only four residual degrees of freedom per session; session-level interaction summaries without the separate plan remain exploratory and cannot select a profile or establish practical resolution. The interaction-specific registration and fixed-N extension are described in 15.7.1. Three- and four-factor interactions are not estimated. The continuous Tracking task is not part of OA72 and has its own first-stage trajectory design in 15.8.
- **Regression coverage:** Headless checks verify row counts, exact pairwise cell balance, 68-column full rank, planned-versus-observed condition identity, missing / duplicate row rejection, joint model solving and session-level interaction aggregation.

### 15.7.1 — Interaction-specific Power / MDE registration (implemented)

The OA72 per-session model produces 30 interaction-RMS outcomes: five task/metric combinations (Flick hit rate, overshoot rate, underreach rate; Micro hit rate and endpoint error) × six factor pairs. These are planned separately from the six primary endpoints in 15.2.

- **Estimand:** For each of the 30 outcomes, the inferential target is the candidate-minus-baseline difference in the mean *per-session interaction RMS*. The MDE is the smallest practically meaningful absolute change in that difference, expressed in the outcome's native unit. It is not a test of whether one profile's inherently non-negative RMS differs from zero.
- **Pilot inputs:** The user must register one independent-session pilot standard deviation and one positive MDE for every one of the 30 outcomes. The SD must describe variation between independent session-level interaction-RMS estimates; within-session residual error, trial counts and frames are not substitutes. Pilot source and the practical MDE rationale are persisted.
- **Multiplicity:** Family-wise alpha and target power are explicit user inputs. Schema 1 uses candidate count × 30 outcomes. Selecting Tracking before registration creates schema 2 with a joint family of candidate count × 45, including the 15 additional outcomes in 15.8. All 45 require their own SD and MDE. The two-sided Bonferroni adjusted alpha is applied to a balanced, independent two-sample normal-approximation calculation. The calculation intentionally does not use matched-session covariance; it is a planning approximation, not an exact guarantee under arbitrary outcome distributions. Because the covariance is omitted, the calculation is not guaranteed to be conservative when repeated-session covariance is unknown.
- **Fixed N:** The largest endpoint requirement is rounded up to a complete four-sessions-per-condition ABBA/BAAB block. The scheduled N per profile condition is the larger of the original six-primary-endpoint plan and this separate OA72 interaction plan. No interim efficacy looks or opportunistic early stopping are allowed; invalid sessions do not fill a slot. A plan must be registered after all required OA72 preview profiles and before any order schedule is created. Existing scheduled/holdout data cannot be retroactively assigned this plan.
- **Decision labels:** Scheduled baseline and candidate sessions are compared using a Bonferroni-adjusted Welch interval over the complete registered family of 30 or 45 outcomes per candidate. “Practically resolved” requires the full interval to lie beyond the positive or negative MDE boundary. “Within MDE” requires the entire interval to lie inside the ±MDE band. Any interval overlapping an MDE boundary is inconclusive. These interaction outcomes are reported for interpretation; they are not silently added to the six-endpoint recommendation score and do not automatically select a Raw Accel profile.
- **Pilot SD helper.** Use separate B baselines under the same settings, design, direction and acquisition policy. The optional helper takes one unscheduled, valid baseline per group up to the current preview time and computes the sample SD with denominator n−1. It fills only blank SDs with complete positive estimates and lists the run IDs. Primary rates use percentage points. Interaction rates use proportions. Missing observations and zero variation need additional evidence. Review independence, sample quality and source attribution before registration. No MDE, alpha, power or timing value is inferred.

### 15.8 — Continuous Tracking cross-factor target design (first stage implemented)

New Synchronous groups run all 27 Tracking conditions horizontally and vertically. Older groups retain their recorded direction or their original 20-second sinusoidal path. The Finder controls its own completion so the generic drill timer cannot end the session early.

- **Factors:** World distance = 12 / 18 / 24 m; angular speed along the selected yaw/pitch axis = 4 / 8 / 12 degrees/s; time between target-velocity sign reversals = 0.50 / 0.75 / 1.00 s. All 27 combinations are included once per axis (3×3×3 full factorial).
- **Controlled target size:** The apparent angular target radius is held at the radius of a 0.14-world-unit target at 18 m. The world-space target radius is rescaled as `tan(reference angular radius) × world distance`; distance therefore changes without also changing apparent target size.
- **Trajectory and amplitude.** Press B for a new baseline and P to confirm the active profile. Both axes run automatically. Each triangular sweep has peak-to-peak amplitude equal to speed × reversal interval. Rows 0–26 identify horizontal sweeps and 27–53 identify the corresponding vertical sweeps.
- **Order and duration.** Each shuffled condition runs on both axes, with the first axis alternating between pairs. Screening repeats use the same order within a group. Holdout uses a separate seed. Each of the 54 rows has a 0.5-second unscored transition and four seconds of scored capture. Tracking takes 243 seconds (4:03) in total.
- **Session integrity:** Every scored sample stores the Tracking design ID, canonical row ID, planned factor levels and planned distance/speed/reversal values. A valid Tracking design session must contain all 27 rows on each registered axis, at least 120 scored samples (30 Hz minimum over the four-second scored interval) and at least two observed target reversals per row, monotonic timestamps without an excessive within-row gap, and matching planned versus observed distance, angular radius, angular speed, reversal timing and projected sweep amplitude and perpendicular drift. Samples must also fall inside the registered randomized sequence slot. Any missing/mismatched row invalidates the Tracking design capture and therefore the Synchronous run's valid-session gate.
- **Model and summaries:** The 27-row design supports a 19-column model (intercept + 6 main-effect degrees of freedom + 12 two-factor degrees of freedom), leaving eight residual degrees of freedom per axis. Each session contributes one observation. Combine the two axis interaction RMS values by root mean square and keep the larger absolute maximum. It reports marginal two-factor interaction RMS and maximum absolute effects for normalized-error RMS, normalized-error P95, high-frequency jitter residual RMS, reversal overrun and crosshair response lag. The primary Tracking jitter RMS used by the existing six-endpoint plan is preserved by a sample-count-weighted RMS aggregation across all scored segments. Per-cell jitter P95, reversal before/after error, overrun, response lag/lead and reacquisition summaries are rolled up at session level; spectral estimates remain unavailable because the complete trace contains deliberate transition gaps. Pair effects are averaged over the third factor; three-way interaction is not estimated. Replication and uncertainty are based on independent scheduled sessions, never frames.
- **Interpretation.** Descriptive results remain separate from selection. When Tracking is registered, five session-level outcomes times three factor pairs join the OA72 family. Interval estimates require complete independent sessions for both profiles. Transitions break the time series, so the full segmented trace has no stationary spectrum.
- **Regression coverage.** Headless checks cover the 27-row design, 19-column full rank, paired order, missing or mislabeled axes, observed geometry, speed, reversals and the 15 session-level metric × factor-pair summaries.

### 15.9 — Unified directional calibration and profile editing

Open **Settings → Aim → Game** and pick **VALORANT** or **CS2 / SOURCE**. Each has its own saved FOV slider (60° to 120°). VALORANT uses 0.07° per count at sensitivity 1 and defaults to 103° horizontal FOV. Source uses 0.022° per count and a 4:3 horizontal reference of 90° by default. At 16:9 this gives 106.26°. Switching units preserves physical sensitivity. The game stores VALORANT-equivalent values for existing history and Base Sens calculations. Set vertical sensitivity to 0 to link it to horizontal. A nonzero value sets independent Y. Temporary sensitivity trials scale both axes proportionally. A driver Y/X ratio multiplies this game ratio.

Start **Synchronous** with a confirmed mouse DPI and any positive finite Output DPI. There is no fixed game sensitivity. Record B → P before editing. New comparisons bind game sensitivity, vertical ratio, effective horizontal FOV and units to their experiment context. Use the same controls throughout a group.

From **Profile** or **Synchronous**, open **Raw Accel · Edit / Test / Restore**. Select the installed Raw Accel writer.exe on Windows. Close the Raw Accel GUI to prevent competing writes. Check the displayed settings path and profile. Choose Sync Speed, Motivity, Gamma or another active parameter for Whole, X or Y. Enter a value or pick a DPI-scaled Sync Speed candidate. The driver sensitivity multiplier is global and stored as Output DPI (e.g. 0.8× writes 800). It leaves the in-game sensitivity unchanged. Review the system-wide change. Apply and start a preview with P, or apply only and return to History for a scheduled slot. A writer success is not proof of hardware assignment.

The first edit creates a settings.json.valtrainer-backup journal beside settings.json. It retains the original bytes across additional trials and restarts. Changes persist beyond game exit. Use **Restore original settings** to reapply the original. The editor refuses stale previews. If another tool changes the file, preserve both files and resolve the conflict manually. After a writer failure check the driver separately, even when the file rolled back.

- Choose Whole or By Component. Keep that choice for the comparison. Whole uses one Synchronous curve. By Component supports two Synchronous curves or Synchronous on one axis and NoAccel on the other. Lp applies only to Whole. Change one active parameter between runs so its effect can be measured.
- History reports pre-cap X and Y reference brackets. The eight response probes use baseline X Sync Speed divided by Domain X, or Y Sync Speed divided by Domain Y when X has no acceleration. A hypothetical heading is rotated and snapped before the speed cap limits its vector magnitude. Combined mode uses weighted Lp input and pre-Domain angular Range interpolation. By Component uses separate weighted absolute components. The response includes Y/X and signed L/R and U/D ratios relative to neutral output. This is a static estimate without packet rounding or smoothing. It never feeds the game input path.
- Keep the exact profile fixed for each ordered slot. Check the X/Y error in target radii for Flick and Micro endpoints and Tracking samples in the results and History. Verify physical behavior with the actual driver before adopting a change. Original Input coverage is reported separately and may be unavailable.

### 15.10 — Holdout, integrity and follow-up

History checks committed run ID, group, profile, order, condition and slot. All scheduled pairs must reach the locked target before screening results appear. A missing or invalid saved record prevents review even if the schedule file reports completion. Review retains complete histories, including studies longer than 500 sessions. Full discrete trajectories stay in the saved run files.

The optional NI planner uses the registered SDs, family-wise alpha and target power from the primary plan. Under the explicit scenario of equal true means, the distance to each harmful boundary is its positive margin. For each of the six outcomes it uses the two-sample normal approximation with a two-sided alpha of α/6 and target power 1−(1−power)/6. The latter allocates the tolerated probability of missing any guardrail across six tests. It rounds the largest requirement up to a multiple of four sessions per arm. Holdout uses the larger of this result and the locked screening N. The plan is approximate and cannot guarantee achieved power or remove session dependence. Zero margins are allowed only without this optional planning scenario. Preview N before saving. Existing policies keep their targets.

The optional later-day policy requires at least 24 hours after the last valid screening session, a distinct holdout seed shared by A and B, and uninterrupted holdout sessions. Marking an interruption leaves the slot due. The six adjusted holdout intervals must all establish non-inferiority for the exact screening winner selected using the registered task priorities. This supports only the specified margins and context. After a successful review, History can propose an untested midpoint to the nearest measured level on either side of a numeric winner. It skips extrapolation, categorical switches, rotation and interpolation through a disabled cap. Every follow-up needs a fresh baseline and registration.

### 15.11 — Windows playtest checklist

1. Close older instances. Run `Run-Synchronous.cmd` from the repository root with the .NET 8 SDK and Godot 4.7.2 .NET. Verify the **SYNC V3** build row. Confirm Mouse Sensor DPI, check both game unit presets and the FOV sliders, then select your actual settings.json and mouse profile. Try an Output DPI such as 800.
2. Start Synchronous Settings Finder. Select B, then P. Complete 72 Flick, 72 Micro and 54 Tracking segments (27 per axis). Enter the five ratings with 1–7 after each task. Use I for an interruption, R to rest and P to continue.
3. Check the capture status and counts in History. For a separate consent test use F9 to opt in and again to revoke. Confirm that revocation clears the original pairs and that post-driver movement remains available. Check device identity, timing, missing counts and replay agreement on the real machine.
4. Change one parameter through the editor or externally and launch the same Finder entry point. Confirm with P without selecting B. Review the candidate preview, register primary and interaction plans, task priority and acquisition criteria, then launch the next ordered session from History. Verify a wrong profile leaves the slot unchanged. No pilot assumptions are needed for the first exploratory baseline.
5. After screening, register six holdout margins and optional safeguards. Review on the new layout. A valid capture, a powered comparison and real-world repeatability are distinct checks.

## 16. References

- Raw Accel official guide (Sync Speed anchor, input-speed calculation, DPI normalization, Motivity, Gamma, Smooth and Gain): https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md
- Official Synchronous implementation (Gamma, Smooth formula and Gain LUT): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp
- Official coalescing / packet-smoothing explanation: https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#coalescion
- Official default parameter structure (Gamma defaults to 1.0): https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel-base.hpp
- Official driver processing implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp
- Project formula notes: [RAWACCEL_FORMULAS.md](RAWACCEL_FORMULAS.md)
- Project metrics inventory: [SENSITIVITY_ACCELERATION_METRICS_CATALOG.md](../SENSITIVITY_ACCELERATION_METRICS_CATALOG.md)
- Raw Accel Base Sens Finder notes (separate from this Synchronous Settings Finder): [RAWACCEL_SYNCHRONOUS_SENS_FINDER.md](RAWACCEL_SYNCHRONOUS_SENS_FINDER.md)
- Pursuit-tracking temporal versus spatial error analysis: [Böttcher et al., TRACK (2023/2024)](https://link.springer.com/article/10.3758/s13428-023-02065-w)
- Fitts effective target width and throughput: [York University / GoFitts throughput method](https://www.yorku.ca/mack/FittsLawSoftware/doc/Throughput.html)
- Pointing-path accuracy measures (target re-entry, task-axis crossing, direction changes, movement variability / error / offset): [MacKenzie, Kauppinen & Silfverberg, CHI 2001](https://www.yorku.ca/mack/CHI01.htm)
