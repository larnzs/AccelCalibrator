from __future__ import annotations

import json
import math
import socket
import threading
import time
from typing import Any, Callable


ENVIRONMENT_EVENT_SCHEMA_VERSION = 1
DEFAULT_ENVIRONMENT_BRIDGE_HOST = "127.0.0.1"
DEFAULT_ENVIRONMENT_BRIDGE_PORT = 47631
MAX_DATAGRAM_BYTES = 8192
ALLOWED_EVENT_TYPES = {
    "trial_start",
    "trial_end",
    "target_spawn",
    "target_update",
    "target_despawn",
    "target_focus",
    "crosshair_position",
    "shot",
    "hit",
    "miss",
}
ALLOWED_COORDINATE_SPACES = {
    "normalized_screen",
    "screen_pixels",
    "world_angles",
    "world_units",
}


class EnvironmentEventValidationError(ValueError):
    pass


def _identifier(value: Any, field: str, *, required: bool = False) -> str | None:
    if value is None:
        if required:
            raise EnvironmentEventValidationError(f"{field} is required")
        return None
    if not isinstance(value, str) or not value.strip() or len(value) > 128:
        raise EnvironmentEventValidationError(f"{field} must be a non-empty string of at most 128 characters")
    return value.strip()


def _finite_number(value: Any, field: str, *, positive: bool = False) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise EnvironmentEventValidationError(f"{field} must be numeric")
    number = float(value)
    if not math.isfinite(number):
        raise EnvironmentEventValidationError(f"{field} must be finite")
    if positive and number <= 0:
        raise EnvironmentEventValidationError(f"{field} must be greater than zero")
    return number


def _point(value: Any, field: str) -> dict[str, float] | None:
    if value is None:
        return None
    if not isinstance(value, dict) or set(value) != {"x", "y"}:
        raise EnvironmentEventValidationError(f"{field} must contain exactly x and y")
    return {
        "x": _finite_number(value["x"], f"{field}.x"),
        "y": _finite_number(value["y"], f"{field}.y"),
    }


def _viewport(value: Any) -> dict[str, float] | None:
    if value is None:
        return None
    if not isinstance(value, dict) or set(value) != {"width", "height"}:
        raise EnvironmentEventValidationError("viewport must contain exactly width and height")
    return {
        "width": _finite_number(value["width"], "viewport.width", positive=True),
        "height": _finite_number(value["height"], "viewport.height", positive=True),
    }


def normalize_environment_event(
    payload: Any,
    *,
    received_timestamp_ns: int | None = None,
) -> dict[str, Any]:
    """Validate and normalize one environment event without trusting arbitrary payload fields."""
    if not isinstance(payload, dict):
        raise EnvironmentEventValidationError("event must be a JSON object")

    schema_version = payload.get("schema_version", ENVIRONMENT_EVENT_SCHEMA_VERSION)
    if isinstance(schema_version, bool) or schema_version != ENVIRONMENT_EVENT_SCHEMA_VERSION:
        raise EnvironmentEventValidationError(
            f"unsupported environment event schema_version: {schema_version!r}"
        )

    allowed_fields = {
        "schema_version",
        "event_type",
        "timestamp_ns",
        "trial_id",
        "target_id",
        "coordinate_space",
        "target_position",
        "target_velocity",
        "crosshair_position",
        "target_radius",
        "target_distance_m",
        "viewport",
        "metadata",
    }
    unknown_fields = set(payload) - allowed_fields
    if unknown_fields:
        raise EnvironmentEventValidationError(
            f"unknown event fields: {', '.join(sorted(str(field) for field in unknown_fields))}"
        )

    event_type = payload.get("event_type")
    if not isinstance(event_type, str) or event_type not in ALLOWED_EVENT_TYPES:
        raise EnvironmentEventValidationError("event_type is missing or unsupported")

    source_timestamp = payload.get("timestamp_ns")
    if source_timestamp is not None:
        if isinstance(source_timestamp, bool) or not isinstance(source_timestamp, int) or source_timestamp <= 0:
            raise EnvironmentEventValidationError("timestamp_ns must be a positive integer monotonic timestamp")
    received = int(received_timestamp_ns or time.perf_counter_ns())

    trial_required = event_type in {
        "trial_start", "trial_end", "target_spawn", "target_update",
        "target_despawn", "crosshair_position", "shot", "hit", "miss",
    }
    trial_id = _identifier(payload.get("trial_id"), "trial_id", required=trial_required)
    target_id = _identifier(
        payload.get("target_id"),
        "target_id",
        required=event_type in {"target_spawn", "target_update", "target_despawn", "target_focus", "hit", "miss"},
    )
    coordinate_space = payload.get("coordinate_space")
    if coordinate_space is not None and (
        not isinstance(coordinate_space, str)
        or coordinate_space not in ALLOWED_COORDINATE_SPACES
    ):
        raise EnvironmentEventValidationError("coordinate_space is unsupported")

    target_position = _point(payload.get("target_position"), "target_position")
    target_velocity = _point(payload.get("target_velocity"), "target_velocity")
    crosshair_position = _point(payload.get("crosshair_position"), "crosshair_position")
    viewport = _viewport(payload.get("viewport"))

    if coordinate_space == "normalized_screen":
        for field, point in (
            ("target_position", target_position),
            ("crosshair_position", crosshair_position),
        ):
            if point is not None and any(not 0.0 <= point[axis] <= 1.0 for axis in ("x", "y")):
                raise EnvironmentEventValidationError(
                    f"{field} must stay within 0..1 for normalized_screen coordinates"
                )

    if event_type in {"target_spawn", "target_update"}:
        if target_position is None:
            raise EnvironmentEventValidationError(f"{event_type} requires target_position")
        if coordinate_space is None:
            raise EnvironmentEventValidationError(f"{event_type} requires coordinate_space")
    if event_type == "crosshair_position":
        if crosshair_position is None:
            raise EnvironmentEventValidationError("crosshair_position event requires crosshair_position")
        if coordinate_space is None:
            raise EnvironmentEventValidationError("crosshair_position event requires coordinate_space")

    target_radius = payload.get("target_radius")
    if target_radius is not None:
        target_radius = _finite_number(target_radius, "target_radius", positive=True)
    target_distance_m = payload.get("target_distance_m")
    if target_distance_m is not None:
        target_distance_m = _finite_number(target_distance_m, "target_distance_m", positive=True)
        if not 1.0 <= target_distance_m <= 100.0:
            raise EnvironmentEventValidationError("target_distance_m must be between 1 and 100 metres")
    if event_type == "target_spawn" and target_distance_m is None:
        raise EnvironmentEventValidationError("target_spawn requires target_distance_m between 1 and 100 metres")
    metadata = payload.get("metadata")
    if metadata is not None and not isinstance(metadata, dict):
        raise EnvironmentEventValidationError("metadata must be an object")
    if metadata is not None:
        try:
            if len(json.dumps(metadata, separators=(",", ":"), ensure_ascii=False).encode("utf-8")) > 2048:
                raise EnvironmentEventValidationError("metadata exceeds 2048 bytes")
        except (TypeError, ValueError) as exc:
            raise EnvironmentEventValidationError("metadata must be JSON serializable") from exc

    return {
        "schema_version": ENVIRONMENT_EVENT_SCHEMA_VERSION,
        "event_type": event_type,
        "timestamp_ns": int(source_timestamp or received),
        "source_timestamp_ns": source_timestamp,
        "received_timestamp_ns": received,
        "clock_source": "sender_monotonic" if source_timestamp is not None else "receiver_monotonic",
        "trial_id": trial_id,
        "target_id": target_id,
        "coordinate_space": coordinate_space,
        "target_position": target_position,
        "target_velocity": target_velocity,
        "crosshair_position": crosshair_position,
        "target_radius": target_radius,
        "target_distance_m": target_distance_m,
        "viewport": viewport,
        "metadata": metadata or {},
    }


class EnvironmentEventBridge:
    """Loopback-only UDP receiver for timestamped target/crosshair environment events."""

    def __init__(
        self,
        on_event: Callable[[dict[str, Any]], Any],
        *,
        host: str = DEFAULT_ENVIRONMENT_BRIDGE_HOST,
        port: int = DEFAULT_ENVIRONMENT_BRIDGE_PORT,
    ) -> None:
        self.on_event = on_event
        self.host = host
        self.port = int(port)
        self.accepted_count = 0
        self.invalid_count = 0
        self.last_error: str | None = None
        self._socket: socket.socket | None = None
        self._thread: threading.Thread | None = None
        self._stop_event = threading.Event()
        self.bound_address: tuple[str, int] | None = None

    @property
    def running(self) -> bool:
        return self._thread is not None and self._thread.is_alive()

    def start(self) -> tuple[bool, str]:
        if self.running:
            return True, f"Environment bridge is already listening on {self.bound_address}."
        self._stop_event.clear()
        self.accepted_count = 0
        self.invalid_count = 0
        self.last_error = None
        udp_socket = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            udp_socket.bind((self.host, self.port))
            udp_socket.settimeout(0.1)
        except OSError as exc:
            udp_socket.close()
            self.last_error = str(exc)
            return False, f"Could not bind environment bridge to {self.host}:{self.port}: {exc}"

        self._socket = udp_socket
        address = udp_socket.getsockname()
        self.bound_address = (str(address[0]), int(address[1]))
        self._thread = threading.Thread(
            target=self._receive_loop,
            name="environment-event-bridge",
            daemon=True,
        )
        self._thread.start()
        self.last_error = None
        return True, f"Listening on {self.bound_address[0]}:{self.bound_address[1]} (loopback only)."

    def stop(self) -> None:
        self._stop_event.set()
        udp_socket = self._socket
        self._socket = None
        if udp_socket is not None:
            try:
                udp_socket.close()
            except OSError:
                pass
        thread = self._thread
        if thread is not None and thread.is_alive():
            thread.join(timeout=1.0)
        self._thread = None
        self.bound_address = None

    def _receive_loop(self) -> None:
        udp_socket = self._socket
        if udp_socket is None:
            return
        while not self._stop_event.is_set():
            try:
                raw, address = udp_socket.recvfrom(MAX_DATAGRAM_BYTES + 1)
            except socket.timeout:
                continue
            except OSError as exc:
                # Windows UDP recvfrom raises WSAEMSGSIZE (10040) when the
                # datagram exceeds the supplied buffer instead of returning a
                # truncated payload. Treat that as one rejected event and keep
                # the listener alive; other socket errors remain fatal.
                if getattr(exc, "winerror", None) == 10040 or getattr(exc, "errno", None) == 10040:
                    self.invalid_count += 1
                    self.last_error = "Rejected environment event larger than 8192 bytes."
                    continue
                if not self._stop_event.is_set():
                    self.last_error = f"Environment bridge socket stopped unexpectedly: {exc}"
                break

            if len(raw) > MAX_DATAGRAM_BYTES:
                self.invalid_count += 1
                self.last_error = "Rejected environment event larger than 8192 bytes."
                continue
            # The socket is bound to IPv4 loopback; reject any unexpected source.
            if address[0] != "127.0.0.1":
                self.invalid_count += 1
                self.last_error = "Rejected a non-loopback environment event source."
                continue
            try:
                payload = json.loads(raw.decode("utf-8"))
                event = normalize_environment_event(payload)
                queued = self.on_event(event)
                if queued is False:
                    self.invalid_count += 1
                    self.last_error = (
                        "Environment event was valid but the recorder queue was full; "
                        "the event was not persisted."
                    )
                    continue
                self.accepted_count += 1
            except (UnicodeDecodeError, json.JSONDecodeError, EnvironmentEventValidationError, TypeError, ValueError) as exc:
                self.invalid_count += 1
                self.last_error = f"Rejected environment event: {exc}"
            except Exception as exc:
                self.last_error = f"Environment event callback failed: {exc}"
