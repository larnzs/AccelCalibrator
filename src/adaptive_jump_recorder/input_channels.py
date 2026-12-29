from __future__ import annotations

from typing import Any


def decode_rawaccel_extra_information(value: int) -> tuple[int, int]:
    """Decode Raw Accel's packed pair of signed 16-bit original mouse deltas.

    Raw Accel's driver writes:
        union { short input[2]; ULONG data; } = { short(LastX), short(LastY) };
    Windows is little-endian, so X occupies the low word and Y the high word.
    """
    packed = int(value) & 0xFFFFFFFF
    x = packed & 0xFFFF
    y = (packed >> 16) & 0xFFFF
    if x >= 0x8000:
        x -= 0x10000
    if y >= 0x8000:
        y -= 0x10000
    return x, y


def normalize_device_path(value: str | None) -> str | None:
    if not value:
        return None
    normalized = str(value).strip().replace("/", "\\").rstrip("\x00").casefold()
    if normalized.startswith("\\\\?\\"):
        normalized = normalized[4:]
    return normalized


def normalize_rawaccel_device_id(value: str | None) -> str | None:
    """Normalize Raw Accel's BusQueryDeviceID representation."""
    normalized = normalize_device_path(value)
    if not normalized:
        return None
    return normalized.replace("#", "\\").rstrip("\\")


def raw_input_path_matches_rawaccel_device_id(
    raw_input_path: str | None,
    rawaccel_device_id: str | None,
) -> bool:
    """Match Raw Input's interface path to Raw Accel's bus device ID.

    Example:
      Raw Input: \\\\?\\HID#VID_1234&PID_5678#instance#{guid}
      Raw Accel: HID\\VID_1234&PID_5678

    Raw Accel stores BusQueryDeviceID, not the complete interface path. The
    hardware ID is therefore a component prefix, not an exact string match.
    """
    path = normalize_device_path(raw_input_path)
    device_id = normalize_rawaccel_device_id(rawaccel_device_id)
    if not path or not device_id:
        return False
    path_components = path.replace("#", "\\")
    return path_components == device_id or path_components.startswith(device_id + "\\")


def rawaccel_extra_info_device_status(
    snapshot: dict[str, Any] | None,
    device_path: str | None,
) -> dict[str, Any]:
    """Resolve setExtraInfo by matching a Raw Input interface path to Raw Accel's bus device ID.

    The settings snapshot is not proof that the driver has already applied it.
    The UI therefore also requires explicit user confirmation before decoded
    values are used as physical input.
    """
    if not isinstance(snapshot, dict):
        return {
            "configured": False,
            "matched": False,
            "source": "settings_unavailable",
            "message": "Raw Accel settings.json is unavailable.",
        }

    target = normalize_device_path(device_path)
    if not target:
        return {
            "configured": False,
            "matched": False,
            "source": "device_path_unavailable",
            "message": "Windows did not provide a device interface path; physical input is not trusted.",
        }

    devices = snapshot.get("devices") or []
    if target and isinstance(devices, list):
        for device in devices:
            if not isinstance(device, dict):
                continue
            candidate = device.get("id")
            if candidate and raw_input_path_matches_rawaccel_device_id(target, str(candidate)):
                config = device.get("config") or {}
                enabled = bool(config.get("set_extra_info", False)) and not bool(
                    config.get("disable", False)
                )
                return {
                    "configured": enabled,
                    "matched": True,
                    "source": "per_device",
                    "device_name": device.get("name"),
                    "profile_name": device.get("profile") or None,
                    "message": (
                        "setExtraInfo is enabled for this matched device."
                        if enabled
                        else "setExtraInfo is disabled for this matched device."
                    ),
                }

    # Raw Accel starts with defaultDeviceConfig, then overrides it only
    # when a matching bus device ID is found. A known interface path with no
    # matching hardware ID therefore uses the default; a missing path is ambiguous.
    default_config = snapshot.get("default_device_config") or {}
    enabled = bool(default_config.get("set_extra_info", False)) and not bool(
        default_config.get("disable", False)
    )
    return {
        "configured": enabled,
        "matched": True,
        "source": (
            "default_device_config_fallback"
            if target and devices
            else "default_device_config"
        ),
        "message": (
            "No exact per-device override matches this Raw Input path; Raw Accel therefore uses the default configuration."
            if target and devices and enabled
            else "Default setExtraInfo is enabled; no per-device overrides are present."
            if enabled
            else "Default setExtraInfo is disabled."
        ),
    }


def resolve_rawaccel_device_configuration(
    snapshot: dict[str, Any] | None,
    device_path: str | None,
) -> dict[str, Any]:
    """Resolve the Raw Accel DPI normalizer and enable flags for a Raw Input device."""
    if not isinstance(snapshot, dict):
        return {
            "resolved": False,
            "source": "settings_unavailable",
            "dpi": None,
            "disable": None,
        }
    target = normalize_device_path(device_path)
    devices = snapshot.get("devices") or []
    if not target:
        return {
            "resolved": False,
            "source": "device_path_unavailable",
            "dpi": None,
            "disable": None,
        }
    if isinstance(devices, list):
        for device in devices:
            if not isinstance(device, dict):
                continue
            candidate = device.get("id")
            if candidate and raw_input_path_matches_rawaccel_device_id(target, str(candidate)):
                config = device.get("config") or {}
                return {
                    "resolved": True,
                    "source": "per_device",
                    "device_id": str(candidate),
                    "device_name": device.get("name"),
                    "profile": device.get("profile"),
                    "dpi": config.get("dpi", 0),
                    "disable": bool(config.get("disable", False)),
                    "set_extra_info": bool(config.get("set_extra_info", False)),
                    "poll_time_lock": bool(config.get("poll_time_lock", False)),
                    "polling_rate_hz": config.get("polling_rate_hz", 0) or 0,
                    "minimum_time_ms": config.get("minimum_time_ms", 0.0625),
                    "maximum_time_ms": config.get("maximum_time_ms", 100.0),
                }
    default_config = snapshot.get("default_device_config") or {}
    return {
        "resolved": True,
        "source": "default_device_config",
        "device_id": None,
        "device_name": None,
        "profile": None,
        "dpi": default_config.get("dpi", 0),
        "disable": bool(default_config.get("disable", False)),
        "set_extra_info": bool(default_config.get("set_extra_info", False)),
        "poll_time_lock": bool(default_config.get("poll_time_lock", False)),
        "polling_rate_hz": default_config.get("polling_rate_hz", 0) or 0,
        "minimum_time_ms": default_config.get("minimum_time_ms", 0.0625),
        "maximum_time_ms": default_config.get("maximum_time_ms", 100.0),
    }
