# Offline performance evaluation and model sufficiency (Phases 5–6)

## Phase 5 — Outcome evaluation

The analysis uses the exact ValTrainer session already joined by the Phase 4 game_session_id and shared Windows QPC clock. It reads ValTrainer's saved Frames, Shots, and AppliedInputEvents arrays.

Target-focus episodes are contiguous sequences of the same nonzero FocusId; a focus gap over 250 ms or a target identity change starts a new episode. Each episode reports:

- Mean, RMS and p95 target-relative angular error, plus error normalized by target angular radius.
- On-target frame percentage.
- Acquisition time, whether a 50 ms stable settle was observed, and final residual error.
- Conservative overshoot / undershoot geometry proxies based on projection onto the initial target-offset direction.
- Per-axis applied input travel, direction reversals and approach-direction reversals.
- Per-axis Pearson correlation and estimated target-relative angular motion per applied input count; target motion and other camera effects can confound these measures.
- Shot count, hits, misses and hit rate where ValTrainer shot samples overlap the episode.

Short, medium and long groups use the initial target angular offset: short under 2 degrees, medium 2–8 degrees, long 8 degrees or more. They are angular task groups, not physical mouse travel or target world-distance bins. Episode variation is reported as a repeatability proxy; it is not a controlled repeatability claim unless task and target conditions are repeated consistently.

## Phase 6 — Model sufficiency

When there is one identifiable mouse device and a user-confirmed original-input channel, the analyzer forms per-device 10 ms path-gain windows:

post-driver output path / original input path

Windows are grouped into equal-population quantiles of observed input speed. Speed is derived from post-filter Raw Input interarrival estimates, so it is in counts/ms rather than verified physical IPS.

The combined vector response and each axis independently are reported. X/Y models use absolute axis input/output path gain, binned by that axis's observed counts-per-millisecond speed; an axis with insufficient movement or speed diversity is marked unavailable instead of borrowing the other axis's samples. The model sufficiency gate requires both X and Y axis models to be available before it labels a session decision-ready. Different X/Y response classifications are surfaced as a separate candidate for a controlled per-axis comparison.

The observed combined and per-axis responses are compared with three descriptive model families:

1. Constant response — one fixed output/input path gain.
2. Two-regime response — two gain plateaus and a fitted breakpoint (Jump-like only).
3. Smooth log-speed trend — a continuous empirical trend against log observed speed (not an exact Raw Accel Synchronous replay).

The model choice uses weighted residual error and BIC. It remains observational and is not proof of the active kernel profile. A controlled model decision also requires at least three target-focus episodes in each short, medium and long angular range, at least three target-focus episodes in each angular range, a Phase 5 report with at least 20 valid target-focus frames, and at least a 1.5× observed speed range with six distinct speed values for the combined and each axis model. Otherwise the analyzer requests more data.

## Guardrails

- No profile is written, edited or activated.
- A strong Phase 3 replay match is called snapshot consistency, never proof that the active kernel-driver profile was loaded.
- Multiple mouse devices block attribution of the logical game stream to one physical device.
- The model family is only a candidate for a randomized, repeated ValTrainer comparison. It is not an automatic settings recommendation.
- USB/HID capture and direct external Aim Lab / CS2 task adapters remain outside these phases.
