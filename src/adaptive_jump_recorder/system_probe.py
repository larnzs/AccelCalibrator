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

    def foreground_process_id(self) -> int | None:
        """Return the current foreground HWND owner PID without process enumeration."""
        if os.name != "nt":
            return None
        hwnd = user32.GetForegroundWindow()
        if not hwnd:
            return None
        pid = wintypes.DWORD(0)
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        return int(pid.value) if pid.value else None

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

    def find_rawaccel_settings(self) -> Path | None:
        """Locate Raw Accel's settings.json without recursively scanning whole drives.

        Discovery order: explicit environment override, running Raw Accel UI folder,
        registered installation folder, then common install/application-data folders.
        """
        candidates: list[Path] = []

        override = os.environ.get("RAWACCEL_SETTINGS_PATH")
        if override:
            candidates.append(Path(override).expanduser())

        if os.name == "nt":
            # If the Raw Accel control UI is running, its executable directory is
            # the most reliable place to look for the accompanying settings file.
            try:
                for proc in psutil.process_iter(["name", "exe"]):
                    try:
                        name = (proc.info.get("name") or "").lower().replace(" ", "")
                        exe = proc.info.get("exe")
                        if exe and ("rawaccel" in name or "rawaccel" in Path(exe).name.lower().replace(" ", "")):
                            candidates.append(Path(exe).parent / "settings.json")
                    except (psutil.NoSuchProcess, psutil.AccessDenied, psutil.ZombieProcess, OSError):
                        continue
            except (psutil.Error, OSError):
                pass

            # Read the install location from standard Windows uninstall entries.
            try:
                import winreg

                uninstall_roots = (
                    r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    r"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                )
                for hive in (winreg.HKEY_LOCAL_MACHINE, winreg.HKEY_CURRENT_USER):
                    for root_name in uninstall_roots:
                        try:
                            root = winreg.OpenKey(hive, root_name)
                        except OSError:
                            continue
                        with root:
                            index = 0
                            while True:
                                try:
                                    sub_name = winreg.EnumKey(root, index)
                                except OSError:
                                    break
                                index += 1
                                try:
                                    with winreg.OpenKey(root, sub_name) as app_key:
                                        display_name = str(winreg.QueryValueEx(app_key, "DisplayName")[0]).lower()
                                        if "raw accel" not in display_name and "rawaccel" not in display_name.replace(" ", ""):
                                            continue
                                        try:
                                            install_location = winreg.QueryValueEx(app_key, "InstallLocation")[0]
                                            if install_location:
                                                candidates.append(Path(str(install_location)) / "settings.json")
                                        except OSError:
                                            pass
                                        try:
                                            display_icon = str(winreg.QueryValueEx(app_key, "DisplayIcon")[0]).strip('"')
                                            if display_icon:
                                                candidates.append(Path(display_icon).parent / "settings.json")
                                        except OSError:
                                            pass
                                except OSError:
                                    continue
            except (ImportError, OSError):
                pass

        folder_names = ("Raw Accel", "RawAccel", "Raw Accel Driver", "RawAccelDriver")
        root_names = ("ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA", "APPDATA")
        for variable in root_names:
            base = os.environ.get(variable)
            if not base:
                continue
            base_path = Path(base)
            for folder_name in folder_names:
                candidates.append(base_path / folder_name / "settings.json")
            candidates.append(base_path / "RawAccel" / "settings.json")

        seen: set[str] = set()
        for candidate in candidates:
            try:
                normalized = candidate.expanduser()
                key = str(normalized.resolve()).casefold()
                if key in seen:
                    continue
                seen.add(key)
                if normalized.is_file() and normalized.name.lower() == "settings.json":
                    return normalized.resolve()
            except (OSError, RuntimeError):
                continue
        return None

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


def _summarize_accel_axis(section: Any) -> dict[str, Any]:
    """Normalize every Raw Accel 1.7 axis parameter without interpreting inactive fields."""
    if not isinstance(section, dict):
        section = {}
    jump = section.get("Cap / Jump")
    if not isinstance(jump, dict):
        jump = {}
    lut_data = section.get("data")
    normalized_lut_data = list(lut_data[:514]) if isinstance(lut_data, list) else []
    # The wrapper may serialize the fixed-capacity float buffer, including zero padding.
    while len(normalized_lut_data) >= 2 and normalized_lut_data[-2] == 0 and normalized_lut_data[-1] == 0:
        normalized_lut_data = normalized_lut_data[:-2]
    lut_point_count = len(normalized_lut_data) // 2 if isinstance(lut_data, list) else None
    return {
        "mode": section.get("mode"),
        "gain_enabled": section.get("Gain / Velocity"),
        "input_offset": section.get("inputOffset"),
        "output_offset": section.get("outputOffset"),
        "jump_input": jump.get("x"),
        "jump_output": jump.get("y"),
        "cap_mode": section.get("Cap mode"),
        "smooth": section.get("smooth"),
        "acceleration": section.get("acceleration"),
        "decay_rate": section.get("decayRate"),
        "gamma": section.get("gamma"),
        "motivity": section.get("motivity"),
        "exponent_classic": section.get("exponentClassic"),
        "scale": section.get("scale"),
        "exponent_power": section.get("exponentPower"),
        "limit": section.get("limit"),
        "sync_speed": section.get("syncSpeed"),
        "lut_point_count": lut_point_count,
        "lut_data": normalized_lut_data,
    }


def _summarize_device(device: Any) -> dict[str, Any]:
    if not isinstance(device, dict):
        device = {}
    config = device.get("config")
    if not isinstance(config, dict):
        config = {}
    return {
        "name": device.get("name"),
        "id": device.get("id"),
        "profile": device.get("profile"),
        "config": {
            "disable": bool(config.get("disable", False)),
            "set_extra_info": bool(config.get("setExtraInfo", False)),
            "dpi": config.get("DPI (normalizes input speed unit: counts/ms -> in/s)", 0),
            "polling_rate_hz": config.get("Polling rate Hz (keep at 0 for automatic adjustment)", 0),
            "poll_time_lock": bool(config.get("Use constant time interval based on polling rate", False)),
            "minimum_time_ms": config.get("minimumTime", 0.0625),
            "maximum_time_ms": config.get("maximumTime", 100.0),
        },
    }


def _summarize_profile(profile: Any) -> dict[str, Any]:
    if not isinstance(profile, dict):
        profile = {}
    horizontal = _summarize_accel_axis(profile.get("Whole or horizontal accel parameters"))
    vertical = _summarize_accel_axis(profile.get("Vertical accel parameters"))
    speed = profile.get("Input speed calculation parameters")
    if not isinstance(speed, dict):
        speed = {}
    domain_xy = profile.get("Stretches domain for horizontal vs vertical inputs")
    if not isinstance(domain_xy, dict):
        domain_xy = {}
    range_xy = profile.get("Stretches accel range for horizontal vs vertical inputs")
    if not isinstance(range_xy, dict):
        range_xy = {}
    return {
        "profile_name": profile.get("name") or "(unnamed profile)",
        "horizontal": horizontal,
        "vertical": vertical,
        "output_dpi": profile.get("Output DPI"),
        "yx_output_dpi_ratio": profile.get("Y/X output DPI ratio (vertical sens multiplier)"),
        "domain_xy": {
            "x": domain_xy.get("x", 1.0),
            "y": domain_xy.get("y", 1.0),
        },
        "range_xy": {
            "x": range_xy.get("x", 1.0),
            "y": range_xy.get("y", 1.0),
        },
        "lr_output_dpi_ratio": profile.get("L/R output DPI ratio (left sens multiplier)"),
        "ud_output_dpi_ratio": profile.get("U/D output DPI ratio (up sens multiplier)"),
        "rotation_degrees": profile.get("Degrees of rotation"),
        "angle_snapping_degrees": profile.get("Degrees of angle snapping"),
        "input_speed_cap": profile.get("Input Speed Cap"),
        "input_speed": {
            "combined": speed.get("Whole/combined accel (set false for 'by component' mode)", True),
            "lp_norm": speed.get("lpNorm", 2.0),
            "input_half_life_ms": speed.get("Time in ms after which an input is weighted at half its original value.", 0.0),
            "scale_half_life_ms": speed.get("Time in ms after which scale is weighted at half its original value.", 0.0),
            "output_half_life_ms": speed.get("Time in ms after which an output is weighted at half its original value.", 0.0),
        },
    }


def read_rawaccel_settings(settings_path: str | Path | None) -> dict[str, Any] | None:
    """Read and normalize Raw Accel's settings file. This is a file snapshot."""
    if not settings_path:
        return None
    path = Path(settings_path).expanduser()
    if not path.is_file():
        return {
            "file": str(path),
            "parse_status": "not_found",
            "profiles": [],
        }

    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
        if not isinstance(data, dict):
            raise ValueError("The settings root must be a JSON object.")

        device_config = data.get("defaultDeviceConfig")
        if not isinstance(device_config, dict):
            device_config = {}
        profiles = data.get("profiles")
        if not isinstance(profiles, list):
            profiles = []

        return {
            "file": str(path.resolve()),
            "parse_status": "valid" if profiles else "valid_json_no_profiles",
            "file_version": data.get("version"),
            "default_device_config": {
                "disable": device_config.get("disable"),
                "set_extra_info": bool(device_config.get("setExtraInfo", False)),
                "constant_time_interval": device_config.get("Use constant time interval based on polling rate"),
                "poll_time_lock": bool(device_config.get("Use constant time interval based on polling rate", False)),
                "dpi": device_config.get("DPI (normalizes input speed unit: counts/ms -> in/s)"),
                "polling_rate_hz": device_config.get("Polling rate Hz (keep at 0 for automatic adjustment)"),
                "poll_time_lock": bool(device_config.get("Use constant time interval based on polling rate", False)),
                "minimum_time_ms": device_config.get("minimumTime", 0.0625),
                "maximum_time_ms": device_config.get("maximumTime", 100.0),
            },
            "devices_count": len(data.get("devices") or []) if isinstance(data.get("devices") or [], list) else None,
            "devices": [
                _summarize_device(device)
                for device in (data.get("devices") or [])
                if isinstance(device, dict)
            ] if isinstance(data.get("devices") or [], list) else [],
            "profiles": [_summarize_profile(profile) for profile in profiles],
            "note": (
                "Read-only settings.json snapshot. It does not prove which profile or device "
                "configuration the driver currently has assigned."
            ),
        }
    except (OSError, json.JSONDecodeError, TypeError, ValueError, AttributeError) as exc:
        return {
            "file": str(path),
            "parse_status": "error",
            "error": str(exc),
            "profiles": [],
        }


def select_rawaccel_profile(document: dict[str, Any] | None, profile_index: int = 0) -> dict[str, Any] | None:
    """Return one compact session snapshot from a previously parsed settings document."""
    if not document:
        return None
    profiles = document.get("profiles") or []
    if not profiles:
        return dict(document)
    index = min(max(int(profile_index), 0), len(profiles) - 1)
    return {
        "file": document.get("file"),
        "parse_status": document.get("parse_status"),
        "file_version": document.get("file_version"),
        "default_device_config": document.get("default_device_config"),
        "devices_count": document.get("devices_count"),
        "devices": document.get("devices") or [],
        "profile_count": len(profiles),
        "profile_catalog": profiles,
        "profile_index": index,
        "active_profile_verified": False,
        **profiles[index],
        "note": document.get("note"),
    }


def summarize_rawaccel_settings(
    settings_path: str | Path | None, profile_index: int = 0
) -> dict[str, Any] | None:
    """Read settings.json and return a compact snapshot for the selected file profile."""
    return select_rawaccel_profile(read_rawaccel_settings(settings_path), profile_index)
