import pytest

from adaptive_jump_recorder.input_channels import (
    decode_rawaccel_extra_information,
    normalize_device_path,
    raw_input_path_matches_rawaccel_device_id,
    rawaccel_extra_info_device_status,
)


def _pack(x: int, y: int) -> int:
    return ((y & 0xFFFF) << 16) | (x & 0xFFFF)


RAW_INPUT_PATH = r"\\?\HID#VID_1234&PID_5678#INSTANCE_ABC#{4d1e55b2-f16f-11cf-88cb-001111000030}"
RAWACCEL_BUS_ID = r"HID\VID_1234&PID_5678"


@pytest.mark.parametrize(
    ("x", "y"),
    [(0, 0), (1, 2), (-1, 1), (32767, -32768), (-32768, -1)],
)
def test_decodes_rawaccel_signed_16_bit_xy_pair(x, y):
    assert decode_rawaccel_extra_information(_pack(x, y)) == (x, y)


def test_device_path_normalization_is_case_insensitive_and_prefix_agnostic():
    assert normalize_device_path(RAW_INPUT_PATH) != normalize_device_path(RAWACCEL_BUS_ID)
    assert raw_input_path_matches_rawaccel_device_id(
        RAW_INPUT_PATH, RAWACCEL_BUS_ID
    )
    assert raw_input_path_matches_rawaccel_device_id(
        RAW_INPUT_PATH.lower(), RAWACCEL_BUS_ID.lower()
    )
    assert not raw_input_path_matches_rawaccel_device_id(
        RAW_INPUT_PATH, r"HID\\VID_1234&PID_9999"
    )


def test_per_device_set_extra_info_overrides_default_config():
    snapshot = {
        "default_device_config": {"set_extra_info": True, "disable": False},
        "devices": [
            {
                "id": RAWACCEL_BUS_ID,
                "name": "Test mouse",
                "profile": "Jump",
                "config": {"set_extra_info": False, "disable": False},
            }
        ],
    }

    status = rawaccel_extra_info_device_status(snapshot, RAW_INPUT_PATH)

    assert status["matched"] is True
    assert status["configured"] is False
    assert status["source"] == "per_device"


def test_matched_enabled_device_can_use_extra_information():
    snapshot = {
        "default_device_config": {"set_extra_info": False, "disable": False},
        "devices": [
            {
                "id": RAWACCEL_BUS_ID,
                "name": "Test mouse",
                "profile": "Jump",
                "config": {"set_extra_info": True, "disable": False},
            }
        ],
    }

    status = rawaccel_extra_info_device_status(snapshot, RAW_INPUT_PATH)

    assert status["matched"] is True
    assert status["configured"] is True
    assert status["profile_name"] == "Jump"


def test_default_config_is_used_when_no_per_device_override_matches():
    snapshot = {
        "default_device_config": {"set_extra_info": True, "disable": False},
        "devices": [
            {
                "id": r"HID\VID_OTHER&PID_0001",
                "config": {"set_extra_info": False, "disable": False},
            }
        ],
    }

    status = rawaccel_extra_info_device_status(snapshot, r"\\?\HID#VID_1234")

    assert status["matched"] is True
    assert status["configured"] is True
    assert status["source"] == "default_device_config_fallback"


def test_missing_device_path_with_overrides_is_not_guessed():
    snapshot = {
        "default_device_config": {"set_extra_info": True, "disable": False},
        "devices": [
            {
                "id": r"\\?\HID#VID_OTHER",
                "config": {"set_extra_info": False, "disable": False},
            }
        ],
    }

    status = rawaccel_extra_info_device_status(snapshot, None)

    assert status["matched"] is False
    assert status["configured"] is False
    assert status["source"] == "device_path_unavailable"


def test_default_config_applies_when_no_device_overrides_exist():
    snapshot = {
        "default_device_config": {"set_extra_info": True, "disable": False},
        "devices": [],
    }

    status = rawaccel_extra_info_device_status(snapshot, RAW_INPUT_PATH)

    assert status["matched"] is True
    assert status["configured"] is True
    assert status["source"] == "default_device_config"
