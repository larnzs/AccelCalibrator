import re

from adaptive_jump_recorder.clock_sync import canonical_json_sha256, monotonic_clock_info


def test_canonical_snapshot_hash_does_not_depend_on_dictionary_order():
    left = {"profile_name": "Synchronous", "horizontal": {"gamma": 1.0, "smooth": 1.0}}
    right = {"horizontal": {"smooth": 1.0, "gamma": 1.0}, "profile_name": "Synchronous"}

    assert canonical_json_sha256(left) == canonical_json_sha256(right)
    assert re.fullmatch(r"[0-9a-f]{64}", canonical_json_sha256(left))


def test_clock_metadata_declares_timestamp_representation():
    result = monotonic_clock_info()

    assert result["clock_domain"]
    assert result["clock_frequency_hz"] > 0
    assert result["clock_timestamp_unit"] == "nanoseconds"
    assert isinstance(result["cross_process_clock_comparable"], bool)
