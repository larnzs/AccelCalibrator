from __future__ import annotations

import ctypes
import os
import time
from ctypes import wintypes
from dataclasses import dataclass
from typing import Callable

from PySide6.QtCore import QAbstractNativeEventFilter


IS_WINDOWS = os.name == "nt"

if IS_WINDOWS:
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

    WM_INPUT = 0x00FF
    RID_INPUT = 0x10000003
    RIDEV_INPUTSINK = 0x00000100
    RIDEV_REMOVE = 0x00000001
    RIM_TYPEMOUSE = 0
    MOUSE_MOVE_ABSOLUTE = 0x0001
    RIDI_DEVICENAME = 0x20000007

    class RAWINPUTDEVICE(ctypes.Structure):
        _fields_ = [
            ("usUsagePage", wintypes.USHORT),
            ("usUsage", wintypes.USHORT),
            ("dwFlags", wintypes.DWORD),
            ("hwndTarget", wintypes.HWND),
        ]

    class RAWINPUTHEADER(ctypes.Structure):
        _fields_ = [
            ("dwType", wintypes.DWORD),
            ("dwSize", wintypes.DWORD),
            ("hDevice", wintypes.HANDLE),
            ("wParam", wintypes.WPARAM),
        ]

    class RAWMOUSE_BUTTONS(ctypes.Union):
        _fields_ = [("ulButtons", wintypes.ULONG)]

    class RAWMOUSE(ctypes.Structure):
        _anonymous_ = ("buttons",)
        _fields_ = [
            ("usFlags", wintypes.USHORT),
            ("buttons", RAWMOUSE_BUTTONS),
            ("ulRawButtons", wintypes.ULONG),
            ("lLastX", wintypes.LONG),
            ("lLastY", wintypes.LONG),
            ("ulExtraInformation", wintypes.ULONG),
        ]

    class RAWINPUT_UNION(ctypes.Union):
        _fields_ = [("mouse", RAWMOUSE), ("padding", ctypes.c_byte * 24)]

    class RAWINPUT(ctypes.Structure):
        _anonymous_ = ("data",)
        _fields_ = [("header", RAWINPUTHEADER), ("data", RAWINPUT_UNION)]

    class MSG(ctypes.Structure):
        _fields_ = [
            ("hwnd", wintypes.HWND),
            ("message", wintypes.UINT),
            ("wParam", wintypes.WPARAM),
            ("lParam", wintypes.LPARAM),
            ("time", wintypes.DWORD),
            ("pt_x", wintypes.LONG),
            ("pt_y", wintypes.LONG),
        ]

    user32.RegisterRawInputDevices.argtypes = [
        ctypes.POINTER(RAWINPUTDEVICE), wintypes.UINT, wintypes.UINT
    ]
    user32.RegisterRawInputDevices.restype = wintypes.BOOL
    user32.GetRawInputData.argtypes = [
        wintypes.HANDLE,
        wintypes.UINT,
        wintypes.LPVOID,
        ctypes.POINTER(wintypes.UINT),
        wintypes.UINT,
    ]
    user32.GetRawInputData.restype = wintypes.UINT
    user32.GetRawInputDeviceInfoW.argtypes = [
        wintypes.HANDLE,
        wintypes.UINT,
        wintypes.LPVOID,
        ctypes.POINTER(wintypes.UINT),
    ]
    user32.GetRawInputDeviceInfoW.restype = wintypes.UINT


@dataclass(slots=True)
class RawInputStatus:
    available: bool
    message: str


class RawMouseInputFilter(QAbstractNativeEventFilter):
    """Receives relative mouse Raw Input without suppressing normal input."""

    def __init__(
        self,
        on_motion: Callable[[int, int, int, int, int, str | None], None],
    ) -> None:
        super().__init__()
        self.on_motion = on_motion
        self.registered = False
        self.capture_enabled = False
        self.last_error: str | None = None
        self._device_path_cache: dict[int, str | None] = {}
        self._target_hwnd: int | None = None

    def _device_path(self, device_handle: int) -> str | None:
        if not IS_WINDOWS or not device_handle:
            return None
        if device_handle in self._device_path_cache:
            return self._device_path_cache[device_handle]

        size = wintypes.UINT(0)
        result = user32.GetRawInputDeviceInfoW(
            wintypes.HANDLE(device_handle),
            RIDI_DEVICENAME,
            None,
            ctypes.byref(size),
        )
        if result == 0xFFFFFFFF or size.value <= 1:
            self._device_path_cache[device_handle] = None
            return None

        name_buffer = ctypes.create_unicode_buffer(size.value)
        result = user32.GetRawInputDeviceInfoW(
            wintypes.HANDLE(device_handle),
            RIDI_DEVICENAME,
            ctypes.cast(name_buffer, wintypes.LPVOID),
            ctypes.byref(size),
        )
        if result == 0xFFFFFFFF:
            self._device_path_cache[device_handle] = None
            return None

        path = name_buffer.value or None
        self._device_path_cache[device_handle] = path
        return path

    def set_capture_enabled(self, enabled: bool) -> None:
        """Skip WM_INPUT decoding entirely outside an active recording session."""
        self.capture_enabled = bool(enabled)

    def register(self, hwnd: int) -> RawInputStatus:
        if not IS_WINDOWS:
            return RawInputStatus(False, "Raw Input capture is only available on Windows.")

        self._target_hwnd = int(hwnd)
        device = RAWINPUTDEVICE(
            usUsagePage=0x01,
            usUsage=0x02,
            dwFlags=RIDEV_INPUTSINK,
            hwndTarget=wintypes.HWND(hwnd),
        )
        if not user32.RegisterRawInputDevices(
            ctypes.byref(device), 1, ctypes.sizeof(RAWINPUTDEVICE)
        ):
            error = ctypes.get_last_error()
            self.last_error = f"RegisterRawInputDevices failed (WinError {error})."
            return RawInputStatus(False, self.last_error)

        self.registered = True
        return RawInputStatus(True, "Windows Raw Input is registered.")

    def unregister(self) -> None:
        if not IS_WINDOWS or not self.registered:
            return
        device = RAWINPUTDEVICE(
            usUsagePage=0x01,
            usUsage=0x02,
            dwFlags=RIDEV_REMOVE,
            hwndTarget=None,
        )
        user32.RegisterRawInputDevices(
            ctypes.byref(device), 1, ctypes.sizeof(RAWINPUTDEVICE)
        )
        self.registered = False
        self.capture_enabled = False

    def nativeEventFilter(self, event_type, message):  # noqa: N802 - Qt API name
        if not IS_WINDOWS or not self.registered or not self.capture_enabled:
            return False, 0

        try:
            msg_ptr = ctypes.cast(int(message), ctypes.POINTER(MSG))
            msg = msg_ptr.contents
            if msg.message != WM_INPUT:
                return False, 0
            self._read_raw_input(msg.lParam)
        except Exception as exc:
            # Raw Input must never break regular mouse/keyboard dispatch or
            # propagate callback failures into the Qt native message pump.
            self.last_error = f"Raw Input callback failed: {exc}"
            return False, 0
        return False, 0

    def _read_raw_input(self, raw_handle: int) -> None:
        size = wintypes.UINT(0)
        header_size = ctypes.sizeof(RAWINPUTHEADER)
        result = user32.GetRawInputData(
            wintypes.HANDLE(raw_handle), RID_INPUT, None, ctypes.byref(size), header_size
        )
        if result == 0xFFFFFFFF or size.value == 0:
            return

        buffer = ctypes.create_string_buffer(size.value)
        result = user32.GetRawInputData(
            wintypes.HANDLE(raw_handle), RID_INPUT, buffer, ctypes.byref(size), header_size
        )
        if result == 0xFFFFFFFF:
            return

        raw = ctypes.cast(buffer, ctypes.POINTER(RAWINPUT)).contents
        if raw.header.dwType != RIM_TYPEMOUSE:
            return
        mouse = raw.mouse
        if mouse.usFlags & MOUSE_MOVE_ABSOLUTE:
            return
        device_handle = int(raw.header.hDevice or 0)
        extra_information = int(mouse.ulExtraInformation)
        # ExtraInformation may contain the original non-zero input even when
        # the post-driver integer output rounds to (0, 0).
        if mouse.lLastX or mouse.lLastY or extra_information:
            self.on_motion(
                int(mouse.lLastX),
                int(mouse.lLastY),
                time.perf_counter_ns(),
                device_handle,
                extra_information,
                self._device_path(device_handle),
            )
