from pathlib import Path

from adaptive_jump_recorder.main_window import resolve_sessions_root


def test_windows_session_data_is_outside_replaceable_application_bundle(tmp_path):
    app_root = tmp_path / "dist" / "AccelCalibrator"
    local_app_data = tmp_path / "user" / "AppData" / "Local"

    result = resolve_sessions_root(
        app_root,
        environ={"LOCALAPPDATA": str(local_app_data)},
        platform_name="nt",
    )

    assert result == local_app_data / "larnzs" / "AccelCalibrator" / "sessions"
    assert app_root not in result.parents


def test_windows_session_data_has_stable_fallback_when_localappdata_is_missing(tmp_path, monkeypatch):
    home = tmp_path / "home"
    monkeypatch.setattr(Path, "home", lambda: home)

    result = resolve_sessions_root(
        tmp_path / "dist",
        environ={},
        platform_name="nt",
    )

    assert result == home / "AppData" / "Local" / "larnzs" / "AccelCalibrator" / "sessions"


def test_non_windows_development_sessions_remain_under_app_root(tmp_path):
    app_root = tmp_path / "repo"
    assert resolve_sessions_root(
        app_root, environ={}, platform_name="posix"
    ) == app_root / "data" / "sessions"
