# AccelCalibrator · ValTrainer

AccelCalibrator is the Godot-based aim-training and analysis game. The Python Raw Accel standalone UI / calculator is no longer built or released from this repository; its reusable math and analysis modules remain as source references and are tested without packaging an application.

## Main game

The playable project is under `external/ValTrainer/ValTrainerGodot`. It includes:

- [Jump Sens Finder](docs/jump-sens-finder.md) for Raw Accel Jump profiles. Run `Run-Jump.cmd` to open it directly.
- [Five-range Quick and Advanced calibration](docs/intelligent-calibration-v4.md) with directional diagnostics, bounded offline search, optional extension and driver restore.
- Standard Sens Finder and Raw Accel Base Sens Finder.
- [Synchronous Settings Finder with integrated X/Y calibration](docs/sensfinder-rawaccel-syncronous.md) for controlled profile comparisons. See Section 15.11 for the Windows playtest checklist.
- VALORANT and Source controls, per-run snapshots and an optional Raw Accel trial editor with restore.
- Jump and Synchronous curve evaluation, including Whole / By Component, Domain / Range, output ratios and temporal smoothing.
- Replay recording, per-frame aim telemetry, Native Session Analysis and persistent per-run metrics.
- Independent Coach and Issues workspaces with replay-linked history.

Build and run the game using the Godot project and workflow documented under `external/ValTrainer`.

### Run calibration on Windows

Close ValTrainer, then run [Run-Synchronous.cmd](Run-Synchronous.cmd) or [Run-Jump.cmd](Run-Jump.cmd) with .NET 8 SDK and Godot 4.7.2 .NET. Each launcher rebuilds the checkout. Look for **FIVE RANGES** and the build revision. An older installed executable stays unchanged.

1. In **Aim and FOV**, choose VALORANT or CS2 / SOURCE, adjust X and Y sensitivity, FOV and mouse DPI. In **Raw Accel Profile**, select the live settings file and the matching mouse profile.
2. Choose X, Y or both. **Set up Quick** takes three rounds including your starting settings. **Set up Advanced** takes five and allows more than six controls. Each round moves from long to very close range.
3. Verify the active profile. Press **Enter** or **P**. Hold centre between shots and track moving targets without firing. Rate comfort and fatigue to save each round. Original mouse input is optional.
4. Review your best measured settings or choose **Extend Testing** for two more candidates. The estimate is specific to these trials. **Sync Research** is a separate controlled experiment.

The game looks for `writer.exe` beside `settings.json`. Confirm the path belongs to your trusted Raw Accel installation and close the Raw Accel GUI before changing the profile. Changes are applied between rounds, affect Windows and persist after exit. **Restore Original Settings** reapplies the backup. If you have a previous long-range test, restore any pending trial and use **Archive and Start Over** for the new protocol.

## Retained Raw Accel math reference

Pure calculation / analysis modules remain in `src/adaptive_jump_recorder`, particularly:

- `rawaccel_calculator.py` — Jump, Synchronous, X/Y and output-response formulas.
- `motion_analysis.py`, `game_input_analysis.py`, `game_performance.py`, `distance_analysis.py` and `mousepad_analysis.py` — reusable analysis mathematics.
- `calibration_math.py` and `rawaccel_replay.py` — calibration and replay-analysis logic.

The archived `external/RawAccelStandalone` folder retains the Raw Accel math / analysis implementation and tests. Its GUI entry points, calculator dialog, packaging metadata and Windows launch script have been removed.

## Python formula tests

The Python workflow is test-only. It does not create a GUI application, executable, installer or ZIP package.

```powershell
python -m pip install -r requirements.txt
$env:PYTHONPATH = "src"
python -m pytest -q
```

## Formula references

- `docs/RAWACCEL_SYNCHRONOUS_SENS_FINDER.md`
- `docs/RAWACCEL_XY_GUIDE.md`
- `docs/RAWACCEL_REPLAY_VALIDATION.md`
- `docs/RAWACCEL_FORMULAS.md`

The game never claims to know the active kernel-driver profile unless independently verified. Game-observed ScreenRelative input can already be transformed by Raw Accel; it is not labelled as pre-driver physical HID input.
