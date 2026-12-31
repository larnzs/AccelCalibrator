# Raw Accel Synchronous parameter tuning — phase 1

## Scope

Phase 1 implements the isolated Motivity comparison core. It is the first parameter-specific layer beyond the existing Raw Accel Base Sens Finder; it does not yet replace or alter that mode's Base Sens search flow. This file documents the standalone `RawAccelSyncTuningCore` prototype and its deterministic checks; it is not the active Synchronous Settings Finder workflow. The live experiment lifecycle, persisted schedules, 15.6 interaction studies and 15.7 target design are documented in `docs/sensfinder-rawaccel-syncronous.md`.

Only one parameter is changed per stage. For this phase that parameter is Motivity, on one selected axis:

- **By Component:** X and Y are separate experiments. A stage changes Motivity on exactly one axis and preserves the other axis.
- **Whole / Combined:** the X curve is shared by the complete vector. The tuner permits X only and rejects a fictional independent Y-curve experiment.
- The selected axis must already be an enabled Synchronous curve.

Gamma, Sync Speed, Smooth, Gain / Legacy, Domain, Range, Lp norm, Input Speed Cap, Output DPI ratios, and Input / Scale / Output smoothing half-lives remain fixed. Those controls are represented in every candidate profile snapshot so an accidental change invalidates the block instead of contaminating the Motivity comparison.

## Candidate generation

The RawAccelSyncTuningCore.CreateMotivityStage method creates two candidates around a log-space centre C with multiplicative half-width h greater than 1:

\[
M_0 = \max(\operatorname{nextafter}(1,+\infty), C/h)
\]
\[
M_1 = C\,h
\]

When a downward step would cross 1.000000001, the lower candidate stays at the current centre instead of creating a nearly neutral value. The current ValTrainer Synchronous evaluator treats Motivity at or below that threshold as neutral. No undocumented upper Motivity limit is invented; non-finite candidates are rejected.

The candidates retain the imported profile's Gain / Legacy mode and every other curve / profile setting. In Combined mode, the updated X curve is also retained as the shared Y representation.

## Repeated, randomized comparison

Each stage has exactly four blocks. Candidate labels A/B are randomized independently from the condition values, and the order is balanced as either **ABBA** or **BAAB**. Each condition therefore appears twice. The block order is reproducible from the supplied random seed.

The comparison receives one composite score per completed block. The block—not each flick, micro target, or tracking window—is the independent experimental unit. It calculates the difference of the two condition means and Welch's standard error from the two repeated block scores per condition.

- Higher composite score is better.
- |t| < 1 is treated as no clear winner.
- 1 <= |t| < 2 is a low-confidence edge.
- 2 <= |t| < 3 is medium confidence.
- |t| >= 3 is high confidence.

A winning lower candidate moves the next centre halfway downward in log space; a winning higher candidate moves it halfway upward. A tie leaves the centre unchanged. The caller chooses the next stage's narrower half-width; this core does not silently change other parameters or invent a stopping schedule.

## Per-block profile evidence

Before a block can be scored, CaptureBlockSnapshot stores both:

1. the exact expected candidate profile; and
2. the currently imported settings.json profile snapshot.

All fields of RawAccelProfileSnapshot are compared, not merely Motivity. The numeric comparison tolerance is 1e-6 relative to the larger of one and the compared magnitudes. A mismatching snapshot or missing manual confirmation blocks statistical scoring.

Manual confirmation means the user checked the Raw Accel application and attested that the intended profile is selected. It does **not** prove the active kernel-driver state. ActiveDriverProfileVerified remains false. The tuning core never writes settings.json, changes device assignments, controls the Raw Accel GUI, installs the driver, or processes mouse movement.

RawAccelSessionTelemetry.SyncTuningStages is the persistence slot for the complete stage result and the per-block expected / observed profile snapshots.

## Verification

The Godot-hosted NativeSessionAnalysisCheck now covers:

- Motivity X and Y isolation in By Component mode;
- Combined mode rejecting independent Y tuning;
- preserving Gain / Legacy and the other Synchronous controls;
- deterministic balanced ABBA / BAAB block scheduling;
- expected-versus-imported profile snapshot validation;
- blocking unconfirmed or mismatched blocks; and
- block-level Welch comparison and log-space centre movement.

This phase provides the parameter-specific experiment core and persistence model. The existing in-game Raw Accel Sens Finder still searches Base Sens only until a later phase adds the manual per-block profile-application workflow and connects these results to the training UI.
