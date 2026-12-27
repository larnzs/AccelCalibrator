from __future__ import annotations

import ctypes
import json
import os
from ctypes import wintypes
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import psutil


@dataclass(slots=True)
class ForegroundApplication:
    name: str | None = None
    executable: str | None = None
    process_id: int | None = None
    window_title: str | None = None


@dataclass(slots=True)
class RawAccelStatus:
    detected: bool
    version: str | None
    detail: str


if os.name == "nt":
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    user32.GetForegroundWindow.restype = wintypes.HWND
    user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user32.GetWindowThreadProcessId.restype = wintypes.DWORD
    user32.GetWindowTextLengthW.argtypes = [wintypes.HWND]
    user32.GetWindowTextLengthW.restype = ctypes.c_int
    user32.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user32.GetWindowTextW.restype = ctypes.c_int


class SystemProbe:
    def __init__(self) -> None:
        self.own_pid = os.getpid()
        self._last_external_app = ForegroundApplication()

    def foreground_application(self) -> ForegroundApplication:
        if os.name != "nt":
            return ForegroundApplication(name="Unsupported OS")

        hwnd = user32.GetForegroundWindow()
        if not hwnd:
            return self._last_external_app

        pid = wintypes.DWORD(0)
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        title_length = user32.GetWindowTextLengthW(hwnd)
        title_buffer = ctypes.create_unicode_buffer(max(title_length + 1, 2))
        user32.GetWindowTextW(hwnd, title_buffer, len(title_buffer))
        title = title_buffer.value or None

        if pid.value == self.own_pid:
            return self._last_external_app

        try:
            proc = psutil.Process(pid.value)
            result = ForegroundApplication(
                name=proc.name(),
                executable=proc.exe(),
                process_id=pid.value,
                window_title=title,
            )
            self._last_external_app = result
            return result
        except (psutil.NoSuchProcess, psutil.AccessDenied, psutil.ZombieProcess):
            result = ForegroundApplication(
                name=f"PID {pid.value}", process_id=pid.value, window_title=title
            )
            self._last_external_app = result
            return result

    def rawaccel_status(self) -> RawAccelStatus:
        """Probe the Raw Accel control device and query its driver version.

        This confirms the control device responds. It does NOT prove that a
        particular profile is currently assigned to the physical mouse.
        """
        if os.name != "nt":
            return RawAccelStatus(False, None, "Windows driver probe is unavailable on this OS.")

        invalid_handle = ctypes.c_void_p(-1).value
        create_file = kernel32.CreateFileW
        create_file.argtypes = [
            wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
            wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE
        ]
        create_file.restype = wintypes.HANDLE
        kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
        kernel32.CloseHandle.restype = wintypes.BOOL

        handle = create_file(r"\\.\rawaccel", 0, 0, None, 3, 0, None)
        handle_value = handle if isinstance(handle, int) else getattr(handle, "value", None)
        if handle_value is None or handle_value == invalid_handle:
            error = ctypes.get_last_error()
            return RawAccelStatus(False, None, f"Raw Accel device did not respond (WinError {error}).")

        try:
            # CTL_CODE(FILE_DEVICE_UNKNOWN=0x8888, function=0x88A, METHOD_BUFFERED, ANY)
            ioctl_get_version = 0x88882228
            version = (ctypes.c_int * 3)()
            returned = wintypes.DWORD(0)
            device_io = kernel32.DeviceIoControl
            device_io.argtypes = [
                wintypes.HANDLE, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), wintypes.LPVOID
            ]
            device_io.restype = wintypes.BOOL
            ok = device_io(
                handle, ioctl_get_version, None, 0,
                ctypes.byref(version), ctypes.sizeof(version), ctypes.byref(returned), None
            )
            if not ok:
                error = ctypes.get_last_error()
                return RawAccelStatus(True, None, f"Control device found; version query failed (WinError {error}).")
            version_text = f"{version[0]}.{version[1]}.{version[2]}"
            return RawAccelStatus(True, version_text, "Raw Accel control device responded.")
        finally:
            kernel32.CloseHandle(handle)


def summarize_rawaccel_settings(settings_path: str | Path | None) -> dict[str, Any] | None:
    """Read a user-selected settings.json as a snapshot, not as active-state proof."""
    if not settings_path:
        return None
    path = Path(settings_path).expanduser()
    if not path.is_file():
        return None

    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
        profiles = data.get("profiles") or []
        if not profiles:
            return {"file": str(path), "parse_status": "valid_json_no_profiles"}
        profile = profiles[0]
        accel = profile.get("Whole or horizontal accel parameters", {})
        cap = accel.get("Cap / Jump", {})
        return {
            "file": str(path),
            "parse_status": "valid",
            "profile_name": profile.get("name"),
            "mode": accel.get("mode"),
            "gain_enabled": accel.get("Gain / Velocity"),
            "jump_input": cap.get("x"),
            "jump_output": cap.get("y"),
            "cap_mode": accel.get("Cap mode"),
            "smooth": accel.get("smooth"),
            "output_dpi": profile.get("Output DPI"),
            "yx_output_dpi_ratio": profile.get("Y/X output DPI ratio (vertical sens multiplier)"),
            "note": "Settings-file snapshot only; not verified as active driver configuration.",
        }
    except (OSError, json.JSONDecodeError, TypeError, AttributeError) as exc:
        return {"file": str(path), "parse_status": "error", "error": str(exc)}
