from pathlib import Path

from adaptive_jump_recorder.rawaccel_calculator import jump_acceleration_multiplier


ROOT = Path(__file__).resolve().parents[1]


def test_jump_formula_remains_available_without_standalone_gui():
    assert callable(jump_acceleration_multiplier)
    assert jump_acceleration_multiplier(10.0, 10.0, 2.0, 0.0, False) == 2.0


def test_removed_standalone_application_has_no_launcher_or_app_entrypoint():
    assert not (ROOT / "run_windows.bat").exists()
    assert not (ROOT / "src" / "adaptive_jump_recorder" / "app.py").exists()
