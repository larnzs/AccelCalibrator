# Five-range calibration

## Playing Quick and Advanced

Open **Sync Sens Finder** or **Jump Sens Finder**. Choose the profile assigned to your mouse and confirm your game controls. Whole uses one shared curve. By Component uses separate curves and can leave one component on NoAccel.

- Select X for left/right, Y for up/down, or both for eight directions and curved tracking. Axis-specific controls on an unused axis are excluded. Shared driver controls still affect both axes.
- **Adjust Controls** shows separate horizontal, vertical and shared groups. Quick accepts 1–6 settings. Advanced accepts all applicable numeric controls and switches with at least one numeric setting. Game and driver sensitivity multiply together, so changing both makes individual effects hard to interpret.
- **Priorities and Search Range** sets the relative task weights and approved limits. Smooth uses percentage points. Verify the bounds and the writer location before accepting. The app checks for a regular `writer.exe` next to the live `settings.json`. You can pick the installed writer manually.
- Close the Raw Accel GUI before writing. The writer only runs between rounds with approval. Auto-apply lasts for this session and only proceeds after your rating. **Driver changes affect Windows and persist after exit.** Use **Restore Original Settings** to recover the original file. Confirm the driver's live assignment yourself. Never delete the backup journal while a trial is active.
- Press Enter or P after checking the profile. Hold centre between targets. Click once for Flick or Micro. Track without shooting. I discards the round. F9 is optional when original mouse input is available. Camera observations are sufficient for scoring.
- Rate comfort and fatigue. A fatigue rating of six or seven excludes the round. The latest saved round survives restart. Use **Compare Settings** for grouped results or **Full History and Charts** for individual measurements.

## Timing and geometry

Quick runs a baseline plus two distinct candidates. Advanced runs a baseline plus four. **Extend Testing** adds two more candidates. Each round uses the same five stages for comparable scores. Quick includes two flicks, two small corrections and one tracking path at each stage. Advanced runs twice that number. Tracking lasts 1.85 seconds per path, with the first 0.35 seconds excluded. Stage results are descriptive because the order is fixed.

| Stage | Depth in game units | Flick angle | Micro angle | Tracking amplitude |
| --- | ---: | ---: | ---: | ---: |
| Long | 18 | 6° | 1.65° | 3° |
| Mid / long | 14 | 8° | 2° | 4.4° |
| Mid | 10 | 11° | 2.6° | 6.2° |
| Close | 7 | 15° | 3.4° | 8.5° |
| Very close | 4.5 | 20° | 4.8° | 11° |

The table shows nominal angles. A narrow field of view scales all excursions together to keep targets in view. Target radius stays at 0.14 game units, so angular size increases with proximity. Errors use the current angular radius. Tracking frequency and amplitude increase with proximity. Paths include changes of direction, acceleration and lateral movement.

## Interpreting a result

Lower weighted loss is better. Click loss includes misses, distance from centre, time and correction count. Pursuit combines time-weighted target-relative RMS error with velocity residual. The search uses a directional probe when flick bias is large, coarse values first, then halves tick spacing every two candidates. Wider searches use Halton samples beyond the six-dimensional Sobol table. Gaussian-process estimates guide new proposals. The results table only ranks measured settings.

Repeat runs of a setting count as one entry with averaged losses and comfort. The pick must improve weighted loss by more than 0.005, avoid increasing any task loss by more than 0.045 and remain within one comfort point of baseline or better. Otherwise keep the starting settings. These are practical screening rules. With only a few rounds, learning, noise and fatigue can affect the result. No fixed percentage improvement is guaranteed. Use [Research](sensfinder-rawaccel-syncronous.md) for a separately controlled comparison.

Older long-range studies keep their original data. Review their grouped results, restore any pending trial and choose **Archive and Start Over** to collect five-range data separately.

## Historical V4 design

The following notes describe the previous long-range protocol and its original release criteria. They remain here to interpret archived studies.

## Contract and release gates

This is an offline, single-player search. A result applies to one mouse, game setup and test plan. Quick and Advanced produce exploratory estimates only. Research retains the separately registered OA72, matched order, factorial, interval and non-inferiority workflow in [the Synchronous design](sensfinder-rawaccel-syncronous.md). Never pool adaptive rows with Research. The proposed 5–10 and 20–45 minute windows are usability targets, not statistical guarantees.

1. **V4.0, motor profile and input.** Record endpoint and pursuit errors in target radii, signed approach, time, corrections, angular velocity and dispersion by direction. Preserve both axes in every block. Include the four diagonals. Use the existing F9 consent, packet validation, coverage and device timing pipeline. A view delta is angular movement after processing. Only trusted original input may supply original speed, device units and exposure. Test disabled consent and missing coverage.
2. **V4.1, diagnostics and adaptive trials.** Use observed errors to prioritize overshoot, underreach, unstable pursuit, direction asymmetry, corrective movement and poor stopping. These are hypotheses. Hold a common scored core constant and adapt extra probes to the baseline. Use balanced opposite movements and a fresh matched validation sequence. Reject idle, incomplete, interrupted or stale captures.
3. **V4.2, controller.** Require the live file, the selected profile, explicit local writer selection and confirmation before activation. Manual approval is the default. Automatic permission covers only selected fields and reviewed ranges for the active session. Never store executable authority in history. Changes happen between rounds. Keep the original journal across restarts, refuse external changes, restore the file on writer rejection and allow explicit recovery. A process exit code cannot verify kernel assignment. Confirm the active profile before scoring.
4. **V4.3, optimizer.** Use bounded Sobol exploration, noisy Gaussian processes, non-dominated outcomes and expected hypervolume improvement for candidate selection. Search a small active subspace. Exclude duplicate gain controls and invalid curves. Test bounds, deterministic proposals, flat data, ties and conflicting endpoints.
5. **V4.4, preferences and drift.** Lock positive normalized task weights before play. Compare against paired reference performance. Flag deterioration across repeated references, ask for comfort and fatigue, pause suspect runs and prevent a single weighted gain from hiding a large regression. Validate the selected point on fresh targets before offering adoption.
6. **V4.5, review and delivery.** Expose observed versus estimated quantities, trial history, direction and speed distributions, curve response, trajectory, objective tradeoffs, uncertainty, changes and recovery. Export an independent copy. Require the same controls on resume. Test menu layout, JSON round trips, restart and compatibility with earlier studies.

## Measurement model

For aim error e = (view − target) / angular radius, report RMS per coordinate as sqrt(mean(e²)). For direction unit vector u, e·u is signed terminal error along the movement and e·perpendicular(u) is cross-track error. Use both signed components and hit rate. Evaluate pursuit over scored time and exclude transitions. Distinguish angular speed in degrees/s from device counts/ms and IPS. Estimate reaction from the onset of deliberate movement. Report unavailable measurements explicitly. Keep the per-direction sample count alongside every estimate.

## Experimental plan

Collect a baseline, bounded candidates, repeated checks and fresh validation. Hold the selected mouse, DPI, FOV, units, curve mode and non-search parameters fixed. Use paired conditions within stages. Changes in a set of parameters can identify a useful combination without establishing the effect of an individual setting. Lock the candidate before validation. A tie, missing data or excessive drift should lead to another test or retaining baseline. Each independent block contributes one score per task. Never treat frames as independent experiments.

For normalized parameter locations x, use k(x,y) = exp(−||x−y||² / (2ℓ²)). For each task, posterior mean is m + kᵀ(K + σ²I)⁻¹(y−m), and variance is k(x,x) − kᵀ(K + σ²I)⁻¹k. Integrate improvement against the observed Pareto frontier by sampling the posterior. Normalize losses to common scales before ranking. This uncertainty is model-based and cannot certify real-world performance.

## External acceptance

Before general release, exercise Whole, two active components and either component disabled with a real device on Windows. Verify the journal, competing edits, rejected activation, alt-tab, interruption, restore and F9 revocation. Check horizontal, vertical and diagonal labels, short and full session duration, discomfort and learning effects. Compare repeated-day outcomes against both unchanged settings and simpler one-dimensional search. Record recommendation reversals and false positive rates before tuning thresholds. No synthetic test substitutes for that study.

## Playing the V4 implementation

Run `Run-Synchronous.cmd` from the repository root on Windows with .NET 8 SDK and Godot 4.7.2 .NET. The build identifier is visible on the V4 screen. Settings → Aim selects the units, FOV, sensitivity and sensor DPI. Use Settings → Raw Accel to import the actual settings.json and choose the matching profile. Whole accepts one Synchronous curve. By Component also accepts one Synchronous axis paired with NoAccel. Leave other controls unchanged while collecting data.

1. Open V4 and choose Balanced, CS2, VALORANT, Tracking, Sniper or Custom. Presets are initial preferences. The three positive weights are normalized. The active study locks these preferences.
2. Select one to six controls, including at least one continuous control. Unchecked fields stay fixed. Search game X/Y separately from driver scale and Y/X. Game X alone preserves the absolute vertical value. A disabled speed cap stays disabled. A gain switch can be studied alongside a continuous parameter. Smooth uses absolute percentage points. The menu shows the actual bounds, including any filter times in ms. The controls available depend on which numeric keys are present.
3. Review the baseline. For driver edits choose the trusted installed writer.exe and close the Raw Accel GUI. Manual review is the default. Automatic mode applies the next trial after the player submits ratings. It has no authority to adopt a recommendation. Stopping or exiting ends the permission. Neither action rolls back the driver. **Restore original settings** reapplies the journal through the writer. If the GUI or another program changes the file, review the conflict before retrying. Do not delete the journal. Game trials are temporary until explicit final adoption. Driver restore does not change saved game controls.
4. Verify the live assignment, press P, and complete the two practice targets. Hold the centre between trials, shoot click targets, then follow moving targets without shooting. I discards a block. F9 toggles collection of original deltas for this recording. Pausing an active recording invalidates the block. The last completed and rated block survives a restart. Reselect the writer after restarting.
5. The report shows a provisional leader, raw observations, directional errors and weighted loss. After matched validation, explicitly apply or export the result, continue with three more candidates up to 24, or restore. Archive the study to set up a new one. With no active study, archived reports are available for read-only inspection. Exports include a private settings.json, report.json and controls.txt in a new directory. Import a profile through Raw Accel settings. Do not select an exported copy as the live driver file unless that is intentional.

## Implemented scoring and search

Quick uses 8 Flick, 8 Micro and 4 pursuit paths per core. Advanced doubles these counts and adds moving click targets. Target paths include constant-speed reversals, smooth pursuit, acceleration, deceleration and mixed frequency sweeps. The 8 click directions are randomized using the same seed across screening. Tracking paths sweep opposite directions on each axis and diagonal. Extra precision or tracking probes focus on the baseline task with the highest loss. Probes and practice never enter selection. Scored pursuit begins after 0.5 seconds and lasts about 2.7 seconds per path. Camera samples are time weighted. Reaction is a travel-threshold estimate. Correction count uses sign changes of the approach velocity above a small displacement threshold.

- Click loss = 0.48 × miss + 0.27 × min(error in radii / 3, 1) + 0.18 × min(seconds / 1.6, 1) + 0.07 × min(corrections / 4, 1), averaged separately for Flick and Micro.
- Tracking loss = 0.85 × RMS / (1 + RMS) + 0.15 × mean(min(residual angular velocity / 40, 1)). RMS uses radial error in target radii. Velocity residual includes lag and frame effects. It is not a physiological tremor measurement.
- A strong signed endpoint bias can trigger an isolated first test halfway to a bound. Early points otherwise use Sobol coordinates. Later proposals use a shared RBF kernel, length scale 0.5, diagonal noise 0.04, baseline means and loss scale 0.12. Evaluate 96 proposals with 32 common posterior draws. Half of the proposals explore around the eligible leader, narrowing the radius after seven candidates. Binary coordinates are snapped. Predicted sigma and volume gain are model diagnostics.
- The initial budgets are four and twelve candidates. Every third candidate triggers a repeated baseline. Fatigue of 6–7 or reference degradation greater than 0.10 on two tasks excludes that block and asks for rest. Neither an isolated low score nor a high model prediction qualifies for adoption. The leader must keep each observed task loss within +0.045 and comfort within one point of baseline. Lower weighted loss wins, with baseline retained on a tie.
- Validate a non-baseline leader in AB (Quick) or ABBA (Advanced) order. A is original and B is the locked candidate. Each matched set uses a new seed. Require every matched pair to meet the task and comfort limits and improve weighted loss by more than 0.005. This is a practical heuristic. Order effects remain possible, especially with Quick. Research retains its own statistical intervals.

## Scope and reproducibility

The dashboard combines endpoint maps, polar direction summaries, per-axis pursuit traces, speed distributions, fatigue ratings, parameter plots, Pareto points and finite-difference static response slopes. The physical speed channel requires trusted original counts, a resolved device, valid time intervals and consent. Angular movement and measured transfer ratios include processing and rounding. Missing coverage remains missing. Do not interpret the direction radar alone as a prescription for changing vertical sensitivity.

This implementation uses a fixed exploration budget and task variants inside a shared drill. It does not ship 18 separate drill entries, a pre-trained player model, automatic hardware verification or calibrated population confidence for Quick and Advanced. Motor history is recorded per study. Cross-study transfer, blinded longitudinal testing and hardware validation remain open. Ranges, task coefficients and practical margins need real player validation.

The existing headless command `--dev --data-dir <scratch> --rawaccel-synchronous-settings-check` runs deterministic optimizer, synthetic aim, trial file, consent, menu and legacy checks. The simulated rig drives real Godot targets at 90 Hz. The tests use no installed driver. Native analysis and target placement suites run separately in Windows CI.
