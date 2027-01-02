# AccelCalibrator · ValTrainer

AccelCalibrator is the Godot-based aim-training and analysis game. The Python Raw Accel standalone UI / calculator is no longer built or released from this repository; its reusable math and analysis modules remain as source references and are tested without packaging an application.

## Main game

The playable project is under `external/ValTrainer/ValTrainerGodot`. It includes:

- [Jump Sens Finder](docs/jump-sens-finder.md) for Raw Accel Jump profiles. Run `Run-Jump.cmd` to open it directly.
- [V4 Quick and Advanced calibration](docs/intelligent-calibration-v4.md) with directional diagnostics, bounded offline search, independent checks and driver restore.
- Standard Sens Finder and Raw Accel Base Sens Finder.
- [Synchronous Settings Finder with integrated X/Y calibration](docs/sensfinder-rawaccel-syncronous.md) for controlled profile comparisons. See Section 15.11 for the Windows playtest checklist.
- VALORANT and Source controls, per-run snapshots and an optional Raw Accel trial editor with restore.
- Jump and Synchronous curve evaluation, including Whole / By Component, Domain / Range, output ratios and temporal smoothing.
- Replay recording, per-frame aim telemetry, Native Session Analysis and persistent per-run metrics.
- Independent Coach and Issues workspaces with replay-linked history.

Build and run the game using the Godot project and workflow documented under `external/ValTrainer`.

### Test Synchronous on Windows

Close any running ValTrainer, then run [Run-Synchronous.cmd](Run-Synchronous.cmd) from this checkout. It builds with the .NET 8 SDK, imports assets and opens V4 using Godot 4.7.2 .NET. Set `GODOT` to the engine executable or select it when prompted. Check the **SYNC V4** build row. An older installed executable stays unchanged.

In **Aim Settings**, choose VALORANT or CS2 / SOURCE, set horizontal and vertical sensitivity and adjust the FOV slider. Confirm the mouse sensor DPI and select the live Raw Accel profile in Settings. Open **V4 · Quick / Advanced**, select 1–6 parameters, review the ranges and choose **Set up Quick**. Click **Review and start round**. Verify the active profile and press **P**. Return to the centre between clicks and follow moving targets without firing in Tracking. Rate comfort and fatigue after every round.

For the longer registered protocol choose **Synchronous · Research**, start a fresh baseline with **B** and confirm with **P**. The two histories are independent.

Research and Profile have a one-field editor. V4 can apply a set of bounded changes in one write between rounds. Select the installed Raw Accel `writer.exe` and review the file and profile before applying. Changes affect Windows and persist after exit. Use **Restore original settings** to reapply the backup.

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
