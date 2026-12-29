import json
import zipfile

from adaptive_jump_recorder.session_export import export_analysis_bundle


def test_analysis_bundle_includes_paired_game_session_manifest(tmp_path):
    session_dir = tmp_path / "session"
    session_dir.mkdir()
    (session_dir / "paired_game_sessions.json").write_text(
        json.dumps({"linked_game_sessions": []}), encoding="utf-8"
    )
    (session_dir / "telemetry.jsonl.gz").write_bytes(b"not included")
    destination = tmp_path / "bundle.zip"

    export_analysis_bundle(session_dir, destination)

    with zipfile.ZipFile(destination) as archive:
        names = set(archive.namelist())
        manifest = json.loads(archive.read("analysis_manifest.json"))
    assert "paired_game_sessions.json" in names
    assert "telemetry.jsonl.gz" not in names
    assert manifest["version"] == 5
    assert "paired_game_sessions.json" in manifest["included"]
