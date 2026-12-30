# Sens Finder Full-Screen History and 3D Rewind

## Workspace

The home menu's **TEST HISTORY** entry opens the standalone Sensitivity workspace. It reuses the same three main views as the Coach sensitivity card:

- **RECOMMENDATION** — standard sensitivity advice plus the most recent Raw Accel Base Sens recommendation when a completed Raw Accel Sens Finder report exists.
- **YOUR SENS HISTORY** — the existing comparison by sensitivity, DPI, polling rate or full setup. The standalone workspace shows every saved bucket; the compact Coach card keeps its short list.
- **TEST LOG** — every saved standard Sens Finder and Raw Accel Sens Finder report, expanded into one row per tested candidate. The Test Log subtabs filter All, Standard or Raw Accel sessions.

The table carries the session snapshot, candidate score and uncertainty, Flick/Micro/Tracking results, replay-derived Flick/Micro over/undershoot counts and angular depths, session-level target diagnostics, and links to the original Rewind and Raw Accel JSON data where those files exist.

## Rewind capture

Both `sensfinder` and `rawaccel_sensfinder` now opt into the shared 3D Rewind pipeline without opting into standard Career, Stats or Coach run history:

- `.vtt` stores the high-rate player/camera/focus frame stream used by Rewind.
- `.vtr` stores the 3D target/entity track and replay header.
- Both files are written under `telemetry/sensfinder-replays`; the most recent 200 complete Rewind recordings are retained.
- The Native session report stores the `.vtt` path. A Test Log **REPLAY** action loads the run and opens Rewind paused at the first recorded trial for that sensitivity candidate.
- A Raw Accel **RAW DATA** action opens the original JSON telemetry, including the complete imported Synchronous profile snapshot and Raw Accel test samples.

This is deliberately separate from Career: these calibration sessions do not become standard drill runs, do not add Career PBs, and do not enter the normal Coach run-history aggregation.

## Over/undershoot measurement

Flick and Micro attempts use the full-rate focus-angle samples from the same player timeline saved in `.vtt`. For each scored target attempt, the analyzer projects the target-relative angular error onto the initial target direction:

- **Replay overshoot**: the aim path crosses past the far edge of the target radius.
- **Replay undershoot**: a missed attempt ends beyond the near edge in the original target direction and the path never crossed the far edge.
- **Angular depth**: median amount beyond the corresponding target-radius edge, in degrees.

The 3D `.vtr` recording provides the visual target/entity replay. The full-rate `.vtt` player/focus samples preserve render-frame timing for the Flick/Micro path measurement; the target entity poses themselves are recorded at the Rewind track cadence. Flick and Micro targets are stationary during an attempt, so the high-rate focus angle is the target-relative measurement for those two task types.

Tracking is intentionally not classified as a single Flick-style overshoot/undershoot event: its target moves continuously. It remains measured with on-target percentage and angular-error summaries, and can be inspected in the same 3D Rewind.

The older session-level **TARGET OVER / TARGET UNDER** values remain labeled as conservative episode proxies. They are distinct from the candidate-level **FLICK/MICRO REPLAY OVER / UNDER** counts.

## Raw Accel configuration safety

The Raw Accel profile, style, mousepad bounds, and raw telemetry are a read-only test snapshot. Saving a recommendation updates only ValTrainer's stored `RawAccelBaseSens`; the application does not edit Raw Accel's `settings.json`, change device mappings, or assign the active driver profile. A saved settings file also cannot prove which profile the kernel driver currently has assigned.
