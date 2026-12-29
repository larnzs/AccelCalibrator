import json

from adaptive_jump_recorder.system_probe import (
    SystemProbe,
    read_rawaccel_settings,
    select_rawaccel_profile,
    summarize_rawaccel_settings,
)


def _settings_document():
    return {
        "version": "1.7.0",
        "defaultDeviceConfig": {
            "disable": False,
            "setExtraInfo": False,
            "Use constant time interval based on polling rate": False,
            "DPI (normalizes input speed unit: counts/ms -> in/s)": 0,
            "Polling rate Hz (keep at 0 for automatic adjustment)": 0,
        },
        "profiles": [
            {
                "name": "default",
                "Whole or horizontal accel parameters": {
                    "mode": "jump",
                    "Gain / Velocity": True,
                    "inputOffset": 0.0,
                    "outputOffset": 0.0,
                    "smooth": 1.0,
                    "Cap / Jump": {"x": 5.0, "y": 2.0},
                    "Cap mode": "output",
                },
                "Vertical accel parameters": {
                    "mode": "jump",
                    "Gain / Velocity": True,
                    "smooth": 1.0,
                    "Cap / Jump": {"x": 5.0, "y": 2.0},
                    "Cap mode": "output",
                },
                "Stretches domain for horizontal vs vertical inputs": {"x": 1.0, "y": 1.0},
                "Stretches accel range for horizontal vs vertical inputs": {"x": 1.0, "y": 2.0},
                "Input speed calculation parameters": {
                    "Whole/combined accel (set false for 'by component' mode)": True,
                    "lpNorm": 2.0,
                    "Time in ms after which an input is weighted at half its original value.": 0.0,
                    "Time in ms after which scale is weighted at half its original value.": 0.0,
                    "Time in ms after which an output is weighted at half its original value.": 0.0,
                },
                "Output DPI": 750.0,
                "Y/X output DPI ratio (vertical sens multiplier)": 2.0,
                "L/R output DPI ratio (left sens multiplier)": 1.0,
                "U/D output DPI ratio (up sens multiplier)": 1.0,
                "Degrees of rotation": 0.0,
                "Degrees of angle snapping": 0.0,
                "Input Speed Cap": 0.0,
            },
            {
                "name": "alternate",
                "Whole or horizontal accel parameters": {
                    "mode": "classic",
                    "Gain / Velocity": False,
                    "Cap / Jump": {"x": 7.0, "y": 1.5},
                    "Cap mode": "input",
                    "smooth": 0.5,
                },
                "Vertical accel parameters": {},
                "Output DPI": 800.0,
            },
        ],
        "devices": [
            {
                "name": "Test mouse",
                "profile": "default",
                "id": r"\\\\?\\HID#VID_046D&PID_C52B#DEVICE",
                "config": {"disable": False, "setExtraInfo": True},
            }
        ],
    }


def test_reads_core_jump_profile_values(tmp_path):
    settings_path = tmp_path / "settings.json"
    settings_path.write_text(json.dumps(_settings_document()), encoding="utf-8")

    snapshot = summarize_rawaccel_settings(settings_path)

    assert snapshot["parse_status"] == "valid"
    assert snapshot["file_version"] == "1.7.0"
    assert snapshot["profile_name"] == "default"
    assert snapshot["horizontal"]["mode"] == "jump"
    assert snapshot["horizontal"]["gain_enabled"] is True
    assert snapshot["horizontal"]["jump_input"] == 5.0
    assert snapshot["horizontal"]["jump_output"] == 2.0
    assert snapshot["horizontal"]["cap_mode"] == "output"
    assert snapshot["horizontal"]["smooth"] == 1.0
    assert snapshot["vertical"]["mode"] == "jump"
    assert snapshot["output_dpi"] == 750.0
    assert snapshot["yx_output_dpi_ratio"] == 2.0
    assert snapshot["domain_xy"] == {"x": 1.0, "y": 1.0}
    assert snapshot["range_xy"] == {"x": 1.0, "y": 2.0}
    assert snapshot["rotation_degrees"] == 0.0
    assert snapshot["angle_snapping_degrees"] == 0.0
    assert snapshot["default_device_config"]["set_extra_info"] is False
    assert snapshot["default_device_config"]["poll_time_lock"] is False
    assert snapshot["default_device_config"]["minimum_time_ms"] == 0.0625
    assert snapshot["default_device_config"]["maximum_time_ms"] == 100.0
    assert snapshot["default_device_config"]["dpi"] == 0
    assert snapshot["default_device_config"]["polling_rate_hz"] == 0
    assert snapshot["devices_count"] == 1
    assert snapshot["devices"][0]["config"]["set_extra_info"] is True
    assert snapshot["devices"][0]["profile"] == "default"
    assert snapshot["devices"][0]["config"]["poll_time_lock"] is False
    assert snapshot["devices"][0]["config"]["minimum_time_ms"] == 0.0625
    assert snapshot["devices"][0]["config"]["maximum_time_ms"] == 100.0
    assert snapshot["profile_catalog"][1]["profile_name"] == "alternate"
    assert snapshot["active_profile_verified"] is False


def test_reads_full_x_and_y_curves_and_treats_absent_extra_info_as_off(tmp_path):
    settings = _settings_document()
    settings["defaultDeviceConfig"].pop("setExtraInfo", None)
    x_axis = settings["profiles"][0]["Whole or horizontal accel parameters"]
    x_axis.update(
        {
            "acceleration": 0.005,
            "decayRate": 0.1,
            "gamma": 1.0,
            "motivity": 1.5,
            "exponentClassic": 2.0,
            "scale": 1.0,
            "exponentPower": 0.05,
            "limit": 1.5,
            "syncSpeed": 5.0,
            "data": [],
        }
    )
    y_axis = settings["profiles"][0]["Vertical accel parameters"]
    y_axis.update(
        {
            "mode": "noaccel",
            "acceleration": 0.005,
            "decayRate": 0.1,
            "gamma": 1.0,
            "motivity": 1.5,
            "exponentClassic": 2.0,
            "scale": 1.0,
            "exponentPower": 0.05,
            "limit": 1.5,
            "syncSpeed": 5.0,
            "data": [],
        }
    )
    settings["profiles"][0]["Input speed calculation parameters"][
        "Whole/combined accel (set false for 'by component' mode)"
    ] = False

    settings_path = tmp_path / "settings.json"
    settings_path.write_text(json.dumps(settings), encoding="utf-8")
    snapshot = summarize_rawaccel_settings(settings_path)

    assert snapshot["input_speed"]["combined"] is False
    assert snapshot["horizontal"]["mode"] == "jump"
    assert snapshot["horizontal"]["acceleration"] == 0.005
    assert snapshot["horizontal"]["decay_rate"] == 0.1
    assert snapshot["horizontal"]["gamma"] == 1.0
    assert snapshot["horizontal"]["motivity"] == 1.5
    assert snapshot["horizontal"]["exponent_classic"] == 2.0
    assert snapshot["horizontal"]["scale"] == 1.0
    assert snapshot["horizontal"]["exponent_power"] == 0.05
    assert snapshot["horizontal"]["limit"] == 1.5
    assert snapshot["horizontal"]["sync_speed"] == 5.0
    assert snapshot["horizontal"]["lut_point_count"] == 0
    assert snapshot["horizontal"]["lut_data"] == []
    assert snapshot["vertical"]["mode"] == "noaccel"
    assert snapshot["vertical"]["acceleration"] == 0.005
    assert snapshot["vertical"]["decay_rate"] == 0.1
    assert snapshot["vertical"]["lut_point_count"] == 0
    # In Raw Accel 1.7.0 the optional field is omitted while disabled.
    assert snapshot["default_device_config"]["set_extra_info"] is False


def test_selects_another_file_profile_without_claiming_it_is_active(tmp_path):
    settings_path = tmp_path / "settings.json"
    settings_path.write_text(json.dumps(_settings_document()), encoding="utf-8")

    document = read_rawaccel_settings(settings_path)
    snapshot = select_rawaccel_profile(document, 1)

    assert snapshot["profile_name"] == "alternate"
    assert snapshot["horizontal"]["mode"] == "classic"
    assert snapshot["horizontal"]["jump_input"] == 7.0
    assert snapshot["profile_index"] == 1
    assert snapshot["devices"][0]["config"]["set_extra_info"] is True
    assert snapshot["active_profile_verified"] is False



def test_trims_fixed_capacity_zero_padding_from_lut_data(tmp_path):
    settings = _settings_document()
    axis = settings["profiles"][0]["Whole or horizontal accel parameters"]
    axis["mode"] = "lut"
    axis["data"] = [1.0, 1.0, 10.0, 20.0] + [0.0] * 510
    settings_path = tmp_path / "settings.json"
    settings_path.write_text(json.dumps(settings), encoding="utf-8")

    snapshot = summarize_rawaccel_settings(settings_path)

    assert snapshot["horizontal"]["lut_point_count"] == 2
    assert snapshot["horizontal"]["lut_data"] == [1.0, 1.0, 10.0, 20.0]


def test_invalid_settings_json_returns_parse_error(tmp_path):
    settings_path = tmp_path / "settings.json"
    settings_path.write_text("{ invalid json", encoding="utf-8")

    document = read_rawaccel_settings(settings_path)

    assert document["parse_status"] == "error"
    assert "error" in document


def test_settings_path_can_be_overridden_by_environment(tmp_path, monkeypatch):
    settings_path = tmp_path / "settings.json"
    settings_path.write_text("{}", encoding="utf-8")
    monkeypatch.setenv("RAWACCEL_SETTINGS_PATH", str(settings_path))

    discovered = SystemProbe().find_rawaccel_settings()

    assert discovered == settings_path.resolve()
