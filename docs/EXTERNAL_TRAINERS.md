# External aim-trainer research projects

This branch pins two upstream projects as Git submodules. They remain independent
repositories: their histories, source licenses, and upstream attribution are
preserved, and their large asset trees are not copied into AccelCalibrator's
Git history.

## Pinned sources

| Component | Upstream | Pinned commit | License | Purpose |
|---|---|---|---|---|
| ValTrainer | https://github.com/idoraz1/ValTrainer | `9f7b6641c9b4586f66b0ccc3976e81e8580cf9d3` | GPL-3.0 | Primary 3D FPS trainer and per-run aim telemetry |
| ABCurves Capture | https://github.com/optima-manent/ABCurves-Capture | `e61a58148f81b1b2fcc1b8230819791609578305` | MIT | Independent hardware-level USB mouse capture and research-session export |

The ValTrainer pin is the upstream `main` head inspected for this integration
and is based on the v1.29.0 code line. ABCurves Capture is pinned to its upstream
`main` head.

## Clone

Clone the AccelCalibrator integration branch with its submodules:

```powershell
git clone --branch feature/aim-trainer-research-integration --recurse-submodules https://github.com/larnzs/AccelCalibrator.git
```

For an existing clone:

```powershell
git switch feature/aim-trainer-research-integration
git submodule update --init --recursive
```

The projects will be available at:

- `external/ValTrainer`
- `external/ABCurves-Capture`

## Integration intent

ValTrainer is the primary environment candidate because it already provides a
3D first-person trainer, target/camera telemetry, and per-run records. The
first engineering task is to inspect its telemetry schema and validate whether
its mouse deltas represent the original physical input or a post-driver stream
on this Windows setup.

ABCurves Capture is the independent reference/validation path for raw USB
mouse reports and high-resolution capture. It should be used to compare device
counts, report timing, polling behaviour, and session clock alignment. It is
not the primary 3D environment.

The eventual data pipeline is:

1. ValTrainer supplies trial, target, camera, and gameplay telemetry.
2. AccelCalibrator captures the Windows/Raw Accel mouse channels and device
   metadata.
3. ABCurves Capture provides an independent raw-USB comparison when its USBPcap
   requirements are met.
4. AccelCalibrator aligns these sources by timestamp and computes aim metrics.
5. The Synchronous optimizer evaluates candidate profiles only after the
   telemetry channels and scoring metrics have been validated.

## Important boundaries

- These submodules are pinned snapshots. Updating them requires an explicit
  submodule commit change in this branch.
- Do not copy upstream assets or code into AccelCalibrator's Python package
  unless there is a specific integration need and the applicable license and
  third-party notices are retained.
- ValTrainer is GPL-3.0. Any distributed modified/combined ValTrainer work
  must be reviewed for GPL compliance. Keep it as a separately built component
  unless a deliberate licensing decision is made for a combined distribution.
- ABCurves Capture is MIT-licensed; retain its copyright and license notice if
  its code is copied or redistributed.
- No raw-input, output-input, target, or crosshair channel should be treated as
  equivalent until the timebase and coordinate transforms have been validated.

## Initial acceptance checklist

- [ ] Recursive clone completes and both submodules match the pinned commits.
- [ ] ValTrainer launches from source on Windows.
- [ ] A short drill produces a telemetry session with timestamps, mouse deltas,
      camera angles, and target-relative measurements.
- [ ] AccelCalibrator records the same run's trusted physical input (when the
      Raw Accel ExtraInformation channel is available) and post-driver output.
- [ ] ABCurves Capture can record a short session on the target mouse/USB path.
- [ ] A comparison report quantifies polling cadence, timestamp offset/drift,
      and per-axis mouse counts before any optimizer consumes the data.
