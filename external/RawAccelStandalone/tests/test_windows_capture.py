import pytest

# The native-event filter is a Qt integration point. Formula/analysis CI does not install
# the optional PySide6 GUI dependency, so skip this one integration test when Qt is absent.
pytest.importorskip("PySide6", reason="Windows native-event filter tests require optional PySide6")

import adaptive_jump_recorder.windows_capture as windows_capture


def test_native_filter_does_not_decode_input_outside_recording(monkeypatch):
    callback_calls = []
    capture = windows_capture.RawMouseInputFilter(
        lambda *args: callback_calls.append(args)
    )
    capture.registered = True
    capture.set_capture_enabled(False)
    monkeypatch.setattr(windows_capture, "IS_WINDOWS", True)

    result = capture.nativeEventFilter("windows_generic_MSG", 0)

    assert result == (False, 0)
    assert callback_calls == []
