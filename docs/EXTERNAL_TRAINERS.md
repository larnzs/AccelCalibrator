# External aim-trainer research projects

ValTrainer is vendored as a complete, editable source snapshot under
external/ValTrainer/. ABCurves Capture remains a pinned Git submodule.

## Pinned sources

| Component | Upstream | Pinned commit | License | Purpose |
|---|---|---|---|---|
| ValTrainer | https://github.com/idoraz1/ValTrainer | 9f7b6641c9b4586f66b0ccc3976e81e8580cf9d3 | GPL-3.0-or-later | Primary 3D FPS trainer and per-run aim telemetry |
| ABCurves Capture | https://github.com/optima-manent/ABCurves-Capture | e61a58148f81b1b2fcc1b8230819791609578305 | MIT | Independent hardware-level USB mouse capture and research-session export |

ValTrainer's complete upstream working tree is stored as ordinary files
in this repository, including its project, assets, documentation, tools,
workflows, license, credits, and third-party notices. Its upstream Git
metadata is intentionally not nested inside the parent repo.

## Clone

Clone the AccelCalibrator integration branch with its ABCurves submodule:

git clone --branch feature/aim-trainer-research-integration --recurse-submodules https://github.com/larnzs/AccelCalibrator.git

For an existing clone:

git switch feature/aim-trainer-research-integration
git submodule update --init --recursive

The projects will be available at:

- external/ValTrainer — full editable source snapshot.
- external/ABCurves-Capture — MIT-licensed Git submodule.

## Updating ValTrainer

Use the Vendor ValTrainer source snapshot GitHub Actions workflow on
this branch. Supply an upstream branch, tag, or commit in upstream_ref.
The workflow fetches that exact ref, replaces the vendored source tree,
records the resolved commit here, and commits the complete snapshot to
this branch.

## Snapshot verification

The imported ValTrainer snapshot at upstream commit 9f7b6641c9b4586f66b0ccc3976e81e8580cf9d3 contains exactly 3,016 Git-tracked files totaling 297,269,310 bytes. In this repository, external/ValTrainer is a normal Git tree rather than a submodule. The snapshot includes all files tracked by upstream at that commit; the upstream .git directory and untracked build/cache outputs are not copied.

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
