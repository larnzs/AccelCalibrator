# External aim-trainer research projects

ValTrainer is vendored as a complete, editable source snapshot under
. ABCurves Capture remains a pinned Git submodule.

## Pinned sources

| Component | Upstream | Pinned commit | License | Purpose |
|---|---|---|---|---|
| ValTrainer | https://github.com/idoraz1/ValTrainer |  | GPL-3.0-or-later | Primary 3D FPS trainer and per-run aim telemetry |
| ABCurves Capture | https://github.com/optima-manent/ABCurves-Capture |  | MIT | Independent hardware-level USB mouse capture and research-session export |

ValTrainer's complete upstream working tree is stored as ordinary files
in this repository, including its project, assets, documentation, tools,
workflows, license, credits, and third-party notices. Its upstream
 metadata is intentionally not nested inside the parent repo.

## Clone

Submodule path 'external/ABCurves-Capture': checked out 'e61a58148f81b1b2fcc1b8230819791609578305'
Submodule path 'external/ValTrainer': checked out '9f7b6641c9b4586f66b0ccc3976e81e8580cf9d3'

For an existing clone:

M	.gitmodules
M	docs/EXTERNAL_TRAINERS.md
D	external/ValTrainer
Your branch is up to date with 'origin/feature/aim-trainer-research-integration'.
Submodule path 'external/ABCurves-Capture': checked out 'e61a58148f81b1b2fcc1b8230819791609578305'

The projects will be available at:

-  — full editable source snapshot.
-  — MIT-licensed Git submodule.

## Updating ValTrainer

Use the **Vendor ValTrainer source snapshot** GitHub Actions workflow on
this branch. Supply an upstream branch, tag, or commit in
. The workflow fetches that exact ref, replaces the
vendored source tree, records the resolved commit here, and commits the
complete snapshot to this branch.

## Integration intent

ValTrainer is the primary environment because it already provides a
3D first-person trainer, target/camera telemetry, and per-run records.
The first engineering task is to inspect its telemetry schema and
validate whether its mouse deltas represent original physical input
or a post-driver stream on this Windows setup.

ABCurves Capture is the independent reference/validation path for raw
USB mouse reports and high-resolution capture. It should be used to
compare device counts, report timing, polling behaviour, and session
clock alignment. It is not the primary 3D environment.

## Important boundaries

- ValTrainer is GPL-3.0-or-later. Keep its license, credits, asset
  manifest, and third-party notices intact. Review GPL compliance
  before distributing a modified or combined ValTrainer build.
- ABCurves Capture is MIT-licensed; retain its copyright and license
  notice if its code is copied or redistributed.
- No raw-input, output-input, target, or crosshair channel should be
  treated as equivalent until timebase and coordinate transforms
  have been validated.

## Initial acceptance checklist

- [ ] Vendored ValTrainer file count matches the upstream tracked tree.
- [ ] ValTrainer launches from source on Windows.
- [ ] A short drill produces timestamped mouse deltas, camera angles,
      and target-relative measurements.
- [ ] AccelCalibrator records trusted physical input (when Raw Accel
      ExtraInformation is available) and post-driver output.
- [ ] ABCurves Capture records a short session on the target mouse/USB path.
- [ ] A comparison report quantifies polling cadence, timestamp offset
      and drift, and per-axis mouse counts before the optimizer uses data.
