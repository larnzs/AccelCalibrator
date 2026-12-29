# Mouse Pointer Calibration Plan

## Scope of the first calibration phase

The first calibration phase evaluates the user's existing Raw Accel **Jump** profile for general mouse-pointer control. It does not create a new acceleration model, edit Raw Accel settings, or switch profiles automatically. The app records a settings snapshot and attaches it to each calibration session so results can be compared against the exact parameters used.

This is a measurement-first phase. A recommendation is only valid when the app can observe both mouse movement and the resulting pointer behaviour in a controlled desktop test surface.

## What Jump can and cannot express

Raw Accel's Jump mode applies one sensitivity or gain below a threshold and another above it. The Smooth parameter softens the transition; it does not create an independently tunable third low / medium / high region. The official guide describes Smooth as an instantaneous jump at 0 and a small S-shaped transition at higher values.

For Gain mode, Raw Accel's implementation computes the gain response differently from legacy sensitivity mode. The threshold and output ratio therefore must be interpreted together with the selected Gain / Velocity switch. The app should display the exact mode and settings snapshot rather than infer the active device profile from the settings file.

The first objective is to find the best-performing **Jump parameter set** across short, medium, and long pointer-movement tasks. Only after measuring its limits should the project consider whether a richer curve such as a user-defined lookup table is necessary.

References:
- Raw Accel Guide: https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md
- Jump implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp

## Physical mouse-travel measurements

The recorder also reports physical-device movement estimates using the user-entered DPI:

- Per-packet path length: `hypot(dx, dy) / DPI × 2.54` centimetres.
- Total path length: the sum of all packet path lengths.
- Net displacement: the straight-line distance computed from the sum of X counts and the sum of Y counts.
- Millimetres: centimetres multiplied by 10. All exported display values are rounded to two decimal places.

Path length and net displacement must remain separate. A curved movement can have a long path but a much shorter start-to-end displacement.

The recorder no longer treats a long uninterrupted movement as one representative hand movement. Instead, it emits a record every 50 ms while recent movement is available, and calculates rolling 50, 100, 250, and 500 ms windows. Each window contains sample count, summed X/Y counts, path length, net displacement, mean and maximum physical speed, acceleration summaries, and direction-change summaries. Distance bands are accumulated independently for each window size.

These windows intentionally overlap. Their histogram counts describe how much the mouse tended to travel over fixed durations; they are not independent hand gestures. This makes the distribution less sensitive to an arbitrary pause threshold, while preserving the original per-packet data for event-level analysis.

These estimates depend on the DPI value entered by the user and on the optional Raw Accel original-input ExtraInformation channel. Ordinary Windows Raw Input in this application represents post-driver output; it must not be used as a substitute for original physical hand deltas. Without a trusted original-input channel, physical travel and mousepad mapping stay unavailable.

## Mousepad active area and movement heatmap

The user can enter the physical mousepad width / height and the approximate mouse position at the start of a recording. The recorder integrates each Raw Input delta using the entered DPI to reconstruct a relative physical path over the configured pad rectangle. The start anchor is user-supplied because relative Raw Input does not reveal the mouse's absolute location on the physical pad.

The heatmap adds the physical path distance travelled through each spatial cell, rather than counting packets or claiming to measure stationary dwell time. Movement outside the pad rectangle is excluded from the map and reported separately. The densest cells containing 80% of mapped path distance form the reported most-frequent area. The X and Y reports are the shortest independent axis intervals containing 80% of mapped path distance on their respective axes.

These measurements describe where movement was concentrated during the recording. They are not a direct measurement of hand comfort, and the axis ranges are not cm/360. Calculating cm/360 requires a game / sensitivity context and a validated mapping from mouse input to angular output.

## Raw Accel X/Y calculator and anisotropy guide

The UI includes an interactive calculator and three in-app guide tabs for the Jump acceleration style. It reads the selected `settings.json` profile and lets the user compare pure X, pure Y, and a two-dimensional vector input while editing the relevant values as a what-if scenario.

The calculator models both application modes:

- **Whole:** one shared horizontal/X acceleration curve evaluates the domain-weighted Lp speed of the complete input vector. The Range weight is interpolated from X to Y by the input angle. The Y-specific acceleration profile is not used as a separate curve in this mode.
- **By Component:** horizontal and vertical components are evaluated independently. X uses the horizontal curve with Domain X and Range X; Y uses the vertical curve with Domain Y and Range Y. Unlocking `Lock X & Y` in the Raw Accel editor is required to maintain different saved X/Y profiles.

It separately models the anisotropy controls:

- Domain scales the input speed sent to the curve. Domain Y=2 makes the Y curve see twice the raw vertical speed.
- Range scales only the acceleration delta around 1: `1 + (curve - 1) × Range`. It does not multiply the base sensitivity.
- Lp Norm controls how Whole combines vector components. It is not used by By Component.
- Y/X Ratio is applied after acceleration to the complete Y output, including the base sensitivity. It can be combined with independent Y curves or anisotropy; the effects multiply.

The calculator reads Output DPI / 1000 as the global base sensitivity. The Gain switch is modeled for Jump, including the fact that Jump Output is the high-speed gain plateau and the resulting sensitivity curve approaches it over speed. The UI and docs distinguish the finite-speed sensitivity from the asymptotic plateau. The calculator also applies L/R and U/D output ratios for negative components.

Other curve styles are explicitly rejected rather than approximated. The tool does not simulate time-based EMA smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization.

Implementation references: [Raw Accel Guide — Horizontal and Vertical](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#horizontal-and-vertical), [driver output pipeline](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp), and [Jump curve implementation](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp).


## What "fits the hand" means

The application cannot infer a person's hand mechanics or comfort from mouse velocity alone. It needs repeated, controlled pointer tasks and outcome measurements. A faster movement is not necessarily a better movement: it may arrive sooner but overshoot, require more corrections, or become less repeatable.

A candidate profile should be evaluated on at least these dimensions:

- **Acquisition time:** time from movement start until the pointer first enters the marker tolerance area.
- **Settling time:** time until the pointer stays within the tolerance area.
- **Normalized pointer error:** pointer-to-marker-center distance divided by marker width or radius.
- **Overshoot:** how far the pointer passes the marker center before correction.
- **Correction count:** meaningful direction reversals or corrective movements.
- **Stability:** residual pointer movement or position variance while holding over a marker.
- **Repeatability:** variation across repeated attempts under the same conditions.
- **Comfort rating:** optional user-reported control confidence or comfort after a trial block.

Short, medium, and long movements should be represented as separate test groups and reported separately. A single overall average must not hide a setting that improves long movements while making short corrections substantially worse.

## Required measurement streams

A complete calibration trial needs synchronized information from two streams:

1. **Mouse input:** timestamped relative X/Y movement, per-axis speed/acceleration/direction, and device identity when it can be reliably mapped.
2. **Environment/task outcome:** trial and condition identifiers, target position/size/velocity/spawn/despawn, crosshair or pointer position, shot/hit/miss events, coordinate-space definitions, and a clock that can be aligned with the mouse stream.

The first implementation should use a controlled desktop calibration surface with known marker positions and sizes. These measurements describe screen-space pointer behaviour; they do not represent physical distance or a person's hand anatomy.

The current build captures relative mouse movement, reports independent X/Y channel metrics, reads a Raw Accel settings-file snapshot, and exposes a generic loopback UDP receiver for timestamped environment events. It does not yet include an Aim Lab-specific sender, pointer-to-marker surface, target detector, or automatic coordinate transform. Consequently, the bridge alone does not score control performance or prove that a particular Jump setting is optimal. A responding driver and a settings file are also not proof that the selected profile is assigned to the captured mouse.

## Environment event bridge and synchronization

A generic loopback-only UDP event receiver is available at 127.0.0.1:47631 while a mouse recording is active. It accepts trial_start / trial_end, target_spawn / target_update / target_despawn, crosshair_position, shot, hit, and miss events. Events are persisted in environment_events.jsonl and included in the compact Analysis Bundle.

A local sender should:
- Include a stable trial_id and target_id where applicable.
- Declare coordinate_space (normalized_screen, screen_pixels, world_angles, or world_units).
- Publish target and crosshair positions in the same declared space.
- Send timestamp_ns from time.perf_counter_ns() on the same host when possible, so events can be aligned with Raw Input packet timestamps.
- Include target velocity and radius when available, plus viewport dimensions for screen-pixel coordinates.

The receiver checks schema and numeric validity, but cannot prove that a published coordinate corresponds to the rendered Aim Lab crosshair or target. It also cannot correct different clock domains or infer screen/world transforms. See docs/ENVIRONMENT_EVENT_PROTOCOL.md for the v1 envelope and example sender.

Before calculating aim performance, validate the bridge with a controlled known-position task: publish a static target, publish a static crosshair coordinate, move the crosshair by a known amount, then compare event timestamps and coordinates against the known setup. Only after this passes should a target-motion sender and hit/miss labels be trusted. No direct Aim Lab adapter is included yet.

## First test protocol

Keep mouse DPI, Windows pointer settings, display scaling, polling rate, and other relevant environment settings fixed during a comparison block. Record those conditions with the session.

Use controlled repetitions in three groups:

- **Short:** small pointer displacement with a precise stop.
- **Medium:** moderate pointer displacement with a deliberate stop.
- **Long:** larger pointer displacement followed by a stable stop.

Include horizontal, vertical, and diagonal movement. A separate slow-following task can be added after the initial acquisition tests are reliable.

For the first Jump-only search, vary only the parameters that define Jump behaviour: threshold (Jump input), output level (Jump output), and Smooth. Compare a manageable set of candidates, repeat each condition, and randomize the order where practical to reduce learning and fatigue bias. Do not simultaneously tune DPI, operating-system pointer settings, and unrelated Raw Accel parameters.

## Scoring and recommendation rules

Do not optimize only for top speed or one movement range. The analysis should:

1. calculate metrics independently for short, medium, and long tasks;
2. reject candidates that violate an agreed precision or stability threshold in any group;
3. compare the remaining candidates on acquisition time, settling time, overshoot, corrections, and repeatability;
4. report trade-offs instead of hiding them in one opaque score;
5. include a comfort rating as supporting evidence, not as a substitute for measured performance.

The first version should recommend parameter changes for the user to review. It should not silently write settings.json or alter the active Raw Accel profile. Any eventual profile export should be explicit, backed up, and reversible.

## Implementation stages

1. **UI and session foundation:** Basic / Advanced settings, complete X/Y settings snapshot, separate X/Y telemetry, session duration and counters, and saved-session access.
2. **Generic event ingress:** validated local UDP receiver, timestamp preservation, event persistence, and analysis-bundle export.
3. **Controlled environment sender:** implement a known-position pointer/target task that publishes crosshair/target/trial events and validates coordinate transforms and clock alignment.
4. **Aim Lab / richer environment adapter:** add only a supported data source for target and crosshair coordinates; do not infer them from mouse deltas or read protected game memory.
5. **Offline evaluation:** correlate per-axis mouse output/input with target-relative motion, per-range tracking error, overshoot/undershoot, hit outcomes, and repeatability.
6. **Model decision:** decide from evidence whether Jump is sufficient. If measured requirements genuinely need more than two regimes, evaluate a richer curve mode rather than forcing unsuitable settings into Jump.


## Implementation status — offline evaluation and model decision

The Phase 5 / Phase 6 analysis is now implemented in the ValTrainer session join:

- Phase 5 consumes target-relative ValTrainer frame errors, shots and per-event applied-input telemetry. It groups focus episodes by the initial angular offset (<2°, 2–8°, and ≥8°), and reports normalized tracking error, acquisition / stable-settle time, conservative overshoot and undershoot proxies, per-axis input reversals, shot hit rate, and between-episode variation.
- Phase 6 estimates output/input path gain in 10 ms windows using the user-confirmed Original Input channel and a single identified mouse. It compares constant, two-regime (Jump-like), and smooth log-speed descriptive models using weighted error and BIC.
- A model candidate is surfaced only when there are at least 100 trusted timed packets, 30 active windows, six speed quantiles, and at least three target-focus episodes in each angular range. This is a conservative evidence gate, not a proof of optimality.
- The model report never writes settings or changes the external driver. A richer curve is only a candidate for a randomized, repeated ValTrainer A/B test. The empirical smooth trend is not an exact replay of Raw Accel Synchronous.

See docs/PERFORMANCE_EVALUATION_AND_MODEL_SUFFICIENCY.md for the report fields and interpretation boundaries.
