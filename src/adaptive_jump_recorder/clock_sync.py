from __future__ import annotations

import ctypes
import hashlib
import json
import os
import time
from functools import lru_cache
from typing import Any


@lru_cache(maxsize=1)
def monotonic_clock_info() -> dict[str, Any]:
    """Describe the clock behind perf_counter_ns for cross-process correlation.

    On Windows, Python's performance counter and .NET Stopwatch both use QPC.
    Timestamps in this project are represented in nanoseconds, while the
    frequency records the underlying QPC tick rate.
    """
    if os.name == "nt":
        try:
            kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
            query_frequency = kernel32.QueryPerformanceFrequency
            query_frequency.argtypes = [ctypes.POINTER(ctypes.c_longlong)]
            query_frequency.restype = ctypes.c_int
            frequency = ctypes.c_longlong()
            if query_frequency(ctypes.byref(frequency)) and frequency.value > 0:
                return {
                    "clock_domain": "windows_qpc",
                    "clock_frequency_hz": int(frequency.value),
                    "clock_timestamp_unit": "nanoseconds",
                    "cross_process_clock_comparable": True,
                }
        except (AttributeError, OSError, TypeError, ValueError):
            pass

    return {
        "clock_domain": "process_local_perf_counter",
        "clock_frequency_hz": 1_000_000_000,
        "clock_timestamp_unit": "nanoseconds",
        "cross_process_clock_comparable": False,
    }


def canonical_json_sha256(value: Any) -> str:
    """Hash a stable UTF-8 JSON representation without depending on dict order."""
    payload = json.dumps(
        value,
        ensure_ascii=False,
        sort_keys=True,
        separators=(",", ":"),
        allow_nan=False,
    ).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def monotonic_timestamp_ns() -> int:
    """Read the project's monotonic clock in the nanosecond representation."""
    return time.perf_counter_ns()
