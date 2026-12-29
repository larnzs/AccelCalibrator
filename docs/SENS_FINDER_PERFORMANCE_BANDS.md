# Sens Finder performance bands

## Why the result is a band, not a command

The logarithmic search still produces a search centre. The measured blocks also provide a separate best observed candidate. Neither should be presented as a mandatory exact setting: nearby candidates may be practically indistinguishable at the available sample size.

The result separates three values:

- Best observed candidate: the tested sensitivity with the highest mean composite block score.
- Near-best tested band: the minimum and maximum tested sensitivities whose mean block score is no more than one standard error below the best observed candidate.
- Search centre: the logarithmic search result produced by the stage decisions and optional final confirmation. This remains a reference and is not automatically equated with the best observed candidate.

Only sensitivities that were actually tested are listed. The band is not interpolated between candidates. If only one candidate meets the rule, the UI says that only one tested value is supported instead of inventing a wider range.

## Statistical comparison unit

A block is the repeated experimental unit. Within each stage, trial-level Flick scores, Micro scores and Tracking-window logits are standardized over both candidate conditions. Each component is then averaged inside each block. Welch difference-of-means and its standard error are calculated from the repeated block means (two blocks per condition in the normal four-block ABBA/BAAB search), rather than treating every Flick, Micro target or Tracking window as an independent replicate.

The component weights remain:

| Component | Micro enabled | Micro disabled |
|---|---:|---:|
| Flick | 0.45 | 0.65 |
| Micro-adjustment | 0.30 | — |
| Tracking | 0.25 | 0.35 |

Block-level aggregation reduces pseudoreplication from multiple trials inside one block. It does not make a two-block comparison a high-powered experiment. The band is an exploratory summary of measured candidates, not a formal confidence interval, a guarantee of the global optimum, or proof that every value between the endpoints performed equally. The actual candidate list and each candidate block count, mean score and standard error remain in the session report.

## Standard Sens Finder

The result shows the best observed VALORANT sensitivity, the near-best tested band, every tested sensitivity, the near-best candidate list and the search centre. The summary graph shades the near-best band and marks the current sensitivity, search centre and top observed candidate.

Baseline cm/360 and eDPI use the normal VALORANT sensitivity transform. Flick, Micro and Tracking task summaries remain descriptive supporting metrics.

## Raw Accel Sens Finder

The same block aggregation and candidate-band rule are used for Raw Accel Base Sens. The Raw Accel result explicitly labels these values as Base Sens. Its cm/360 is the unaccelerated baseline conversion of Base Sens only; it is not the effective movement distance of the selected Synchronous profile, whose response varies with input speed and profile parameters.

The Raw Accel result presents the best observed Base Sens, near-best tested band, all tested Base Sens values, near-best candidate list, search centre and starting Base Sens. The optional Try action updates only ValTrainer saved RawAccelBaseSens after the player clicks it. It does not write settings.json, launch or control the Raw Accel GUI, activate a profile, or change the external driver.

## Session reports and export

Native INPUT ANALYSIS stores per-candidate block scores and task-level summaries for Flick, Micro-adjustment and Tracking. Standard Sens Finder and Raw Accel Sens Finder share the report schema but remain separate data domains.

Each compressed session (.json.gz) and its analysis sidecar (.analysis.json) form one retention and export pair. Pruning removes both files together and cleans orphan sidecars. The ZIP exporter refuses incomplete pairs and writes both analysis.json and the original session.json.gz; a report-only ZIP is not reported as a successful session export.

## Validation boundary

Automated tests cover candidate grouping, the one-standard-error band, standard and Raw Accel report parsing, paired save/load/export, retention cleanup, and a synthetic Native capture-to-report/save/load/ZIP integration path. Godot headless checks exercise standard and Raw Accel target placement.

These checks do not prove that a particular Windows device, driver and Godot combination delivers live WM_INPUT. A physical mouse session is still required to validate real packet delivery and hardware timing.
