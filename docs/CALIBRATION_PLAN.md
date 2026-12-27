# Jump Calibration Plan

## Scope of the first calibration phase

The first calibration phase evaluates the user's existing Raw Accel **Jump** profile. It does not create a new acceleration model, edit Raw Accel settings, or switch profiles while a game is running. The app records a settings snapshot and attaches it to each calibration session so results can be compared against the exact parameters used.

This is deliberately a measurement-first phase. A recommendation is only valid when the app can observe both the mouse movement and the aiming result.

## What Jump can and cannot express

Raw Accel's Jump mode applies one sensitivity or gain below a threshold and another above it. The Smooth parameter softens the transition; it does not create an independently tunable third low / medium / high region. The official guide describes Smooth as an instantaneous jump at 0 and a small S-shaped transition at higher values.

For Gain mode, Raw Accel's implementation computes the gain response differently from legacy sensitivity mode. The threshold and output ratio therefore must be interpreted together with the selected Gain / Velocity switch. The app should display the exact mode and settings snapshot rather than infer the active device profile from the settings file.

The first objective is to find the best-performing **Jump parameter set** across near, medium, and far aiming tasks. Only after measuring its limits should the project consider whether a richer curve such as a user-defined lookup table is necessary.

References:
- Raw Accel Guide: https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md
- Jump implementation: https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp

## What "fits the hand" means

The application cannot infer a person's hand mechanics or comfort from mouse velocity alone. It needs repeated, controlled tasks and outcome measurements. A faster movement is not necessarily a better movement: it may arrive sooner but overshoot, require more corrections, or become less repeatable.

A candidate profile should be evaluated on at least these dimensions:

- **Acquisition time:** time from movement start until the target is first reached.
- **Settling time:** time until the cursor / crosshair stays within the target tolerance.
- **Normalized aim error:** crosshair-to-target-center distance divided by target width or radius.
- **Overshoot:** how far the movement passes the target before correction.
- **Correction count:** meaningful direction reversals or corrective movements.
- **Stability:** residual error or movement variance while holding / tracking a target.
- **Repeatability:** variation across repeated attempts under the same conditions.
- **Comfort rating:** optional user-reported control confidence or comfort after a trial block.

Near, medium, and far should be represented as separate test groups and reported separately. A single overall average must not hide a setting that improves far flicks while making close corrections substantially worse.

## Required measurement streams

A complete calibration trial needs synchronized information from two streams:

1. **Mouse input:** timestamped relative movement, speed, acceleration, direction, and device identity when it can be reliably mapped.
2. **Task outcome:** target location and size, cursor / crosshair location, target movement, trial start and end, and a reliable indication that the target was acquired.

For game-based calibration, screen-space error and target apparent size can be measured from approved screen capture and computer vision. They are not the same as true 3D world distance. Unless the game exposes a reliable world-distance signal through a documented and permitted interface, near / medium / far should be defined using visible target size and/or controlled screen-space movement requirements.

The current MVP captures relative mouse movement and reads a Raw Accel settings-file snapshot. It does not yet capture target positions, crosshair positions, clicks, or post-driver output. Consequently, it is not yet possible to score aiming performance or prove that a particular Jump setting is optimal. A responding driver and a settings file are also not proof that the selected profile is assigned to the captured mouse.

## First test protocol

Keep mouse DPI, in-game sensitivity, resolution, polling rate, and other relevant environment settings fixed during a comparison block. Record those conditions with the session.

Use controlled repetitions in three groups:

- **Near:** short, precise corrections with small target displacement.
- **Medium:** moderate target displacement with a deliberate stop.
- **Far:** large displacement / flick followed by a stable stop.

Include both horizontal and diagonal movement. A separate tracking task can be added after the initial acquisition tests are reliable.

For the first Jump-only search, vary only the parameters that define Jump behaviour: threshold (Jump input), output level (Jump output), and Smooth. Compare a manageable set of candidates, repeat each condition, and randomize the order where practical to reduce learning and fatigue bias. Do not simultaneously tune DPI, game sensitivity, and unrelated Raw Accel parameters.

## Scoring and recommendation rules

Do not optimize only for top speed or one distance band. The analysis should:

1. calculate metrics independently for near, medium, and far tasks;
2. reject candidates that violate an agreed accuracy or stability threshold in any band;
3. compare the remaining candidates on acquisition time, settling time, overshoot, corrections, and repeatability;
4. report trade-offs instead of hiding them in one opaque score;
5. include a comfort rating as supporting evidence, not as a substitute for measured performance.

The first version should recommend parameter changes for the user to review. It should not silently write settings.json or alter the active Raw Accel profile. Any eventual profile export should be explicit, backed up, and reversible.

## Implementation stages

1. **UI and session foundation:** Basic / Advanced settings, persistent overlay preferences, session duration and counters, and direct access to saved session folders.
2. **Controlled calibration trials:** near / medium / far task definitions, trial markers, repeat tracking, and a calibration-session schema.
3. **Outcome capture:** a controlled calibration surface first, followed by a separately validated game-screen capture path if needed.
4. **Offline evaluation:** per-band metrics, candidate comparisons, confidence / repeatability checks, and human-readable recommendations.
5. **Model decision:** decide from the evidence whether Jump is sufficient. If the measured requirement genuinely needs more than a two-regime response, evaluate a richer curve mode rather than forcing unsuitable settings into Jump.

