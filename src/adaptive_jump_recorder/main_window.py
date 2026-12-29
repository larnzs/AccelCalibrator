from __future__ import annotations

import hashlib
import json
import os
import sys
import time
import uuid
from collections import deque
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
import pyqtgraph as pg
from PySide6.QtCore import QSettings, QTimer, Qt, QUrl, QRectF
from PySide6.QtGui import QDesktopServices
from PySide6.QtWidgets import (
    QDialog,
    QDialogButtonBox,
    QFormLayout,
    QDoubleSpinBox,
    QSlider,
    QCheckBox,
    QComboBox,
    QFileDialog,
    QGridLayout,
    QGroupBox,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QMainWindow,
    QMessageBox,
    QPushButton,
    QSpinBox,
    QVBoxLayout,
    QWidget,
)

from . import __version__
from .overlay import TelemetryOverlay
from .environment_bridge import (
    DEFAULT_ENVIRONMENT_BRIDGE_HOST,
    DEFAULT_ENVIRONMENT_BRIDGE_PORT,
    EnvironmentEventBridge,
)
from .system_probe import (
    SystemProbe,
    read_rawaccel_settings,
    select_rawaccel_profile,
)
from .input_channels import rawaccel_extra_info_device_status
from .session_export import export_analysis_bundle
from .rawaccel_calculator_dialog import RawAccelCalculatorDialog
from .telemetry import SessionMetadata, SessionRecorder
from .clock_sync import canonical_json_sha256
from .windows_capture import IS_WINDOWS, RawMouseInputFilter


APP_ROOT = Path(__file__).resolve().parents[2]


def resolve_sessions_root(
    app_root: Path,
    environ: dict[str, str] | None = None,
    platform_name: str | None = None,
) -> Path:
    """Keep long-lived session data outside the replaceable PyInstaller bundle."""
    env = os.environ if environ is None else environ
    platform = os.name if platform_name is None else platform_name
    if platform == "nt":
        local_app_data = env.get("LOCALAPPDATA")
        if not local_app_data:
            local_app_data = str(Path.home() / "AppData" / "Local")
        return (
            Path(local_app_data)
            / "larnzs"
            / "AccelCalibrator"
            / "sessions"
        )
    return Path(app_root) / "data" / "sessions"


SESSIONS_ROOT = resolve_sessions_root(APP_ROOT)


class MainWindow(QMainWindow):
    def __init__(self) -> None:
        super().__init__()
        self.setWindowTitle(f"Adaptive Jump Recorder v{__version__}")
        self.resize(1120, 790)
        self.setMinimumSize(920, 660)

        self.settings_store = QSettings("larnzs", "AccelCalibrator")
        self.probe = SystemProbe()
        self.recorder = SessionRecorder(SESSIONS_ROOT)
        self.environment_bridge = EnvironmentEventBridge(
            self.recorder.add_environment_event,
            host=DEFAULT_ENVIRONMENT_BRIDGE_HOST,
            port=DEFAULT_ENVIRONMENT_BRIDGE_PORT,
        )
        self.overlay = TelemetryOverlay()
        self.overlay.apply_preferences(
            mode=str(self.settings_store.value("overlay/mode", "normal")),
            opacity=self.settings_store.value("overlay/opacity", 92, type=int),
            position=str(self.settings_store.value("overlay/position", "top_right")),
        )
        saved_session_dir = str(self.settings_store.value("session/last_directory", ""))
        self.last_session_dir = Path(saved_session_dir) if saved_session_dir else None
        if self.last_session_dir is not None and not self.last_session_dir.is_dir():
            self.last_session_dir = None
        self._recording_started_monotonic: float | None = None
        self._last_duration_s = 0.0
        self.raw_filter = RawMouseInputFilter(self._on_raw_mouse_motion)
        self._raw_input_hwnd: int | None = None
        self.settings_path: str | None = None
        self.settings_path_manual = False
        self.settings_document: dict | None = None
        self.current_rawaccel_snapshot: dict | None = None
        self.rawaccel_driver_available = False
        self._extra_info_device_status_cache: dict[str, dict] = {}
        self._recording_rawaccel_snapshot: dict | None = None
        self._recording_extra_info_confirmed = False
        self._settings_file_signature: tuple[int, int] | None = None
        self._last_settings_scan = 0.0
        self.foreground = self.probe.foreground_application()
        self._foreground_process_id = self.probe.foreground_process_id()
        self.latest_sample = None
        self.latest_sample_time = 0.0
        self.graph_window_s = 12.0
        self.graphs_visible = False

        self._build_ui()
        self._install_capture()

        self.probe_timer = QTimer(self)
        self.probe_timer.timeout.connect(self._refresh_system_status)
        self.probe_timer.start(1000)

        self.focus_timer = QTimer(self)
        self.focus_timer.timeout.connect(self._refresh_foreground_process_id)

        self.graph_timer = QTimer(self)
        self.graph_timer.timeout.connect(self._refresh_graphs)
        self.graph_timer.start(50)

        self.metric_timer = QTimer(self)
        self.metric_timer.timeout.connect(self._refresh_metrics)
        self.metric_timer.start(100)

        self.aggregate_timer = QTimer(self)
        self.aggregate_timer.timeout.connect(self._flush_motion_aggregates)
        self.aggregate_timer.start(50)

        self._refresh_system_status()
        self._refresh_rawaccel_settings(force=True)
        self._refresh_mousepad_analysis(self.last_session_dir)
        self._refresh_motion_analysis(self.last_session_dir)

    def _build_ui(self) -> None:
        pg.setConfigOptions(antialias=True, background="#0d1117", foreground="#d7dee8")

        root = QWidget()
        main_layout = QVBoxLayout(root)
        main_layout.setContentsMargins(12, 10, 12, 10)
        main_layout.setSpacing(7)

        header = QHBoxLayout()
        brand = QLabel("ADAPTIVE JUMP  /  RECORDER")
        brand.setObjectName("brand")
        header.addWidget(brand)
        header.addStretch(1)
        self.driver_badge = QLabel("RAW ACCEL: CHECKING")
        self.driver_badge.setObjectName("badge")
        self.capture_badge = QLabel("RAW INPUT: READY")
        self.capture_badge.setObjectName("badge")
        self.environment_badge = QLabel("ENV LINK: IDLE")
        self.environment_badge.setObjectName("badge")
        self.environment_badge.setToolTip(
            f"Loopback UDP event bridge: {DEFAULT_ENVIRONMENT_BRIDGE_HOST}:{DEFAULT_ENVIRONMENT_BRIDGE_PORT}"
        )
        header.addWidget(self.driver_badge)
        header.addWidget(self.capture_badge)
        header.addWidget(self.environment_badge)
        main_layout.addLayout(header)

        info_grid = QGridLayout()
        info_grid.setHorizontalSpacing(8)
        info_grid.setVerticalSpacing(5)
        self.game_label = QLabel("Foreground app: detecting…")
        self.game_label.setObjectName("info")
        self.driver_detail = QLabel("Raw Accel: checking driver control device…")
        self.driver_detail.setObjectName("muted")
        info_grid.addWidget(self.game_label, 0, 0, 1, 2)
        info_grid.addWidget(self.driver_detail, 1, 0, 1, 2)
        self.dpi_spin = QSpinBox()
        self.dpi_spin.setRange(100, 30000)
        self.dpi_spin.setValue(400)
        self.poll_combo = QComboBox()
        self.poll_combo.addItems(["Unknown / Auto", "125 Hz", "250 Hz", "500 Hz", "1000 Hz", "2000 Hz", "4000 Hz", "8000 Hz"])
        info_grid.addWidget(QLabel("Mouse DPI (manual / verified)"), 0, 2)
        info_grid.addWidget(self.dpi_spin, 0, 3)
        info_grid.addWidget(QLabel("Polling rate"), 1, 2)
        info_grid.addWidget(self.poll_combo, 1, 3)
        self.config_path_edit = QLineEdit()
        self.config_path_edit.setPlaceholderText("Auto-detected Raw Accel settings.json path · use Browse to override")
        self.config_path_edit.setReadOnly(True)
        browse_button = QPushButton("Browse settings.json")
        browse_button.clicked.connect(self._browse_settings)
        self.browse_settings_button = browse_button
        info_grid.addWidget(self.config_path_edit, 2, 0, 1, 3)
        info_grid.addWidget(browse_button, 2, 3)
        main_layout.addLayout(info_grid)

        mousepad_group = QGroupBox("MOUSEPAD SURFACE  ·  PHYSICAL COORDINATE MAP")
        mousepad_grid = QGridLayout(mousepad_group)
        mousepad_grid.setContentsMargins(8, 6, 8, 6)
        mousepad_grid.setHorizontalSpacing(8)
        mousepad_grid.setVerticalSpacing(4)

        pad_width = self.settings_store.value("mousepad/width_cm", 45.0, type=float)
        pad_height = self.settings_store.value("mousepad/height_cm", 40.0, type=float)
        self.mousepad_width_spin = QDoubleSpinBox()
        self.mousepad_width_spin.setRange(10.0, 300.0)
        self.mousepad_width_spin.setDecimals(1)
        self.mousepad_width_spin.setSingleStep(1.0)
        self.mousepad_width_spin.setSuffix(" cm")
        self.mousepad_width_spin.setValue(pad_width)

        self.mousepad_height_spin = QDoubleSpinBox()
        self.mousepad_height_spin.setRange(10.0, 300.0)
        self.mousepad_height_spin.setDecimals(1)
        self.mousepad_height_spin.setSingleStep(1.0)
        self.mousepad_height_spin.setSuffix(" cm")
        self.mousepad_height_spin.setValue(pad_height)

        self.mousepad_start_x_spin = QDoubleSpinBox()
        self.mousepad_start_x_spin.setRange(0.0, self.mousepad_width_spin.value())
        self.mousepad_start_x_spin.setDecimals(1)
        self.mousepad_start_x_spin.setSingleStep(0.5)
        self.mousepad_start_x_spin.setSuffix(" cm")
        self.mousepad_start_x_spin.setValue(
            self.settings_store.value(
                "mousepad/start_x_cm", self.mousepad_width_spin.value() / 2.0, type=float
            )
        )

        self.mousepad_start_y_spin = QDoubleSpinBox()
        self.mousepad_start_y_spin.setRange(0.0, self.mousepad_height_spin.value())
        self.mousepad_start_y_spin.setDecimals(1)
        self.mousepad_start_y_spin.setSingleStep(0.5)
        self.mousepad_start_y_spin.setSuffix(" cm")
        self.mousepad_start_y_spin.setValue(
            self.settings_store.value(
                "mousepad/start_y_cm", self.mousepad_height_spin.value() / 2.0, type=float
            )
        )

        mousepad_grid.addWidget(QLabel("Width"), 0, 0)
        mousepad_grid.addWidget(self.mousepad_width_spin, 0, 1)
        mousepad_grid.addWidget(QLabel("Height"), 0, 2)
        mousepad_grid.addWidget(self.mousepad_height_spin, 0, 3)
        mousepad_grid.addWidget(QLabel("Start X · from left"), 1, 0)
        mousepad_grid.addWidget(self.mousepad_start_x_spin, 1, 1)
        mousepad_grid.addWidget(QLabel("Start Y · from top"), 1, 2)
        mousepad_grid.addWidget(self.mousepad_start_y_spin, 1, 3)

        mousepad_hint = QLabel(
            "Set the real pad size once. Before RECORD, place the mouse at the chosen start point "
            "and enter its approximate X/Y position; this anchors the relative Raw Input path to the pad."
        )
        mousepad_hint.setObjectName("muted")
        mousepad_hint.setWordWrap(True)
        mousepad_grid.addWidget(mousepad_hint, 2, 0, 1, 4)
        self.mousepad_width_spin.valueChanged.connect(self._on_mousepad_width_changed)
        self.mousepad_height_spin.valueChanged.connect(self._on_mousepad_height_changed)
        self.mousepad_start_x_spin.valueChanged.connect(
            lambda value: self.settings_store.setValue("mousepad/start_x_cm", round(value, 1))
        )
        self.mousepad_start_y_spin.valueChanged.connect(
            lambda value: self.settings_store.setValue("mousepad/start_y_cm", round(value, 1))
        )
        main_layout.addWidget(mousepad_group)

        # A compact, read-only view of the values that matter for interpreting
        # the Raw Accel profile. It is explicitly a settings-file snapshot.
        self.current_settings_group = QGroupBox("CURRENT SETTINGS  ·  RAW ACCEL")
        current_settings_layout = QVBoxLayout(self.current_settings_group)
        current_settings_layout.setContentsMargins(8, 6, 8, 6)
        current_settings_layout.setSpacing(4)
        settings_header = QHBoxLayout()
        self.settings_status_label = QLabel("Searching for settings.json…")
        self.settings_status_label.setObjectName("muted")
        self.settings_profile_combo = QComboBox()
        self.settings_profile_combo.setMinimumWidth(130)
        self.settings_profile_combo.currentIndexChanged.connect(self._on_settings_profile_changed)
        settings_header.addWidget(self.settings_status_label, 1)
        settings_header.addWidget(QLabel("File profile:"))
        settings_header.addWidget(self.settings_profile_combo)
        self.y_axis_calculator_button = QPushButton("X/Y Calculator & Guide")
        self.y_axis_calculator_button.setEnabled(False)
        self.y_axis_calculator_button.clicked.connect(self._open_y_axis_calculator)
        settings_header.addWidget(self.y_axis_calculator_button)
        current_settings_layout.addLayout(settings_header)

        extra_info_row = QHBoxLayout()
        self.rawaccel_extra_info_checkbox = QCheckBox(
            "Confirm original pre-acceleration X/Y data is enabled and applied for this mouse"
        )
        self.rawaccel_extra_info_checkbox.setToolTip(
            "Only use this confirmation when Raw Accel exposes and has applied the optional original-input ExtraInformation setting."
        )
        # This is a per-session attestation, never persisted across launches.
        # It is disabled unless the selected settings snapshot actually contains
        # setExtraInfo=true for a default or mapped device configuration.
        self.rawaccel_extra_info_checkbox.setChecked(False)
        self.rawaccel_extra_info_checkbox.setEnabled(False)
        self.rawaccel_extra_info_checkbox.toggled.connect(
            self._on_rawaccel_extra_info_confirmation_changed
        )
        self.rawaccel_extra_info_status_label = QLabel(
            "Original physical input is unavailable unless the Raw Accel configuration exposes and applies the optional ExtraInformation setting."
        )
        self.rawaccel_extra_info_status_label.setObjectName("muted")
        self.rawaccel_extra_info_status_label.setWordWrap(True)
        extra_info_row.addWidget(self.rawaccel_extra_info_checkbox)
        extra_info_row.addWidget(self.rawaccel_extra_info_status_label, 1)
        current_settings_layout.addLayout(extra_info_row)

        self.current_setting_labels: dict[str, QLabel] = {}
        self.current_setting_fields = [
            ("Profile", "profile_name"),
            ("File version", "file_version"),
            ("X mode", "horizontal.mode"),
            ("X gain / velocity", "horizontal.gain_enabled"),
            ("X Jump input", "horizontal.jump_input"),
            ("X Jump output", "horizontal.jump_output"),
            ("X cap mode", "horizontal.cap_mode"),
            ("X smooth", "horizontal.smooth"),
            ("X input offset", "horizontal.input_offset"),
            ("X output offset", "horizontal.output_offset"),
            ("X acceleration", "horizontal.acceleration"),
            ("X decay rate", "horizontal.decay_rate"),
            ("X gamma", "horizontal.gamma"),
            ("X motivity", "horizontal.motivity"),
            ("X classic exponent", "horizontal.exponent_classic"),
            ("X scale", "horizontal.scale"),
            ("X power exponent", "horizontal.exponent_power"),
            ("X limit", "horizontal.limit"),
            ("X sync speed", "horizontal.sync_speed"),
            ("X LUT points", "horizontal.lut_point_count"),
            ("Y mode", "vertical.mode"),
            ("Y gain / velocity", "vertical.gain_enabled"),
            ("Y Jump input", "vertical.jump_input"),
            ("Y Jump output", "vertical.jump_output"),
            ("Y cap mode", "vertical.cap_mode"),
            ("Y smooth", "vertical.smooth"),
            ("Y input offset", "vertical.input_offset"),
            ("Y output offset", "vertical.output_offset"),
            ("Y acceleration", "vertical.acceleration"),
            ("Y decay rate", "vertical.decay_rate"),
            ("Y gamma", "vertical.gamma"),
            ("Y motivity", "vertical.motivity"),
            ("Y classic exponent", "vertical.exponent_classic"),
            ("Y scale", "vertical.scale"),
            ("Y power exponent", "vertical.exponent_power"),
            ("Y limit", "vertical.limit"),
            ("Y sync speed", "vertical.sync_speed"),
            ("Y LUT points", "vertical.lut_point_count"),
            ("Output DPI", "output_dpi"),
            ("Y/X ratio", "yx_output_dpi_ratio"),
            ("Domain X", "domain_xy.x"),
            ("Domain Y", "domain_xy.y"),
            ("Range X", "range_xy.x"),
            ("Range Y", "range_xy.y"),
            ("L/R ratio", "lr_output_dpi_ratio"),
            ("U/D ratio", "ud_output_dpi_ratio"),
            ("Rotation", "rotation_degrees"),
            ("Angle snap", "angle_snapping_degrees"),
            ("Input speed cap", "input_speed_cap"),
            ("Axis processing", "input_speed.combined"),
            ("LpNorm", "input_speed.lp_norm"),
            ("Input half-life", "input_speed.input_half_life_ms"),
            ("Scale half-life", "input_speed.scale_half_life_ms"),
            ("Output half-life", "input_speed.output_half_life_ms"),
            ("Device disabled", "default_device_config.disable"),
            ("Default ExtraInfo", "default_device_config.set_extra_info"),
            ("Raw Accel DPI", "default_device_config.dpi"),
            ("Raw Accel polling", "default_device_config.polling_rate_hz"),
            ("Fixed polling interval", "default_device_config.constant_time_interval"),
            ("Device mappings", "devices_count"),
        ]
        basic_keys = {
            "profile_name",
            "input_speed.combined",
            "horizontal.mode",
            "horizontal.gain_enabled",
            "horizontal.jump_input",
            "horizontal.jump_output",
            "horizontal.cap_mode",
            "horizontal.smooth",
            "vertical.mode",
            "vertical.gain_enabled",
            "vertical.jump_input",
            "vertical.jump_output",
            "vertical.smooth",
            "output_dpi",
            "yx_output_dpi_ratio",
            "domain_xy.x",
            "domain_xy.y",
            "range_xy.x",
            "range_xy.y",
        }
        self.basic_setting_fields = [
            field for field in self.current_setting_fields if field[1] in basic_keys
        ]
        self.advanced_setting_fields = [
            field for field in self.current_setting_fields if field[1] not in basic_keys
        ]

        basic_grid = QGridLayout()
        basic_grid.setContentsMargins(0, 0, 0, 0)
        basic_grid.setHorizontalSpacing(5)
        basic_grid.setVerticalSpacing(3)
        self._add_setting_cells(basic_grid, self.basic_setting_fields, columns=4)
        current_settings_layout.addLayout(basic_grid)

        advanced_header = QHBoxLayout()
        advanced_header.addWidget(QLabel("ADVANCED PARAMETERS"))
        advanced_header.addStretch(1)
        self.advanced_settings_button = QPushButton("Show Advanced")
        self.advanced_settings_button.clicked.connect(self._toggle_advanced_settings)
        advanced_header.addWidget(self.advanced_settings_button)
        current_settings_layout.addLayout(advanced_header)

        self.advanced_settings_container = QWidget()
        advanced_grid = QGridLayout(self.advanced_settings_container)
        advanced_grid.setContentsMargins(0, 0, 0, 0)
        advanced_grid.setHorizontalSpacing(5)
        advanced_grid.setVerticalSpacing(3)
        self._add_setting_cells(advanced_grid, self.advanced_setting_fields, columns=6)
        self.advanced_settings_container.setVisible(False)
        current_settings_layout.addWidget(self.advanced_settings_container)
        self.xy_profile_interpretation_label = QLabel("")
        self.xy_profile_interpretation_label.setObjectName("muted")
        self.xy_profile_interpretation_label.setWordWrap(True)
        current_settings_layout.addWidget(self.xy_profile_interpretation_label)
        main_layout.addWidget(self.current_settings_group)

        # Physical mouse travel metrics are independent of any game or target.
        movement_group = QGroupBox("DUAL-CHANNEL MOUSE MOVEMENT")
        movement_grid = QGridLayout(movement_group)
        movement_grid.setContentsMargins(8, 6, 8, 6)
        movement_grid.setHorizontalSpacing(12)
        movement_grid.setVerticalSpacing(3)

        self.mouse_path_distance_label = QLabel("0.00 cm  ·  0.00 mm")
        self.mouse_net_displacement_label = QLabel("0.00 cm  ·  0.00 mm")
        self.mouse_dominant_range_label = QLabel("—")
        self.mouse_output_path_label = QLabel("0 counts")
        for value_label in (
            self.mouse_path_distance_label,
            self.mouse_net_displacement_label,
            self.mouse_dominant_range_label,
            self.mouse_output_path_label,
        ):
            value_label.setObjectName("sessionStats")
        movement_grid.addWidget(QLabel("Physical hand path"), 0, 0)
        movement_grid.addWidget(self.mouse_path_distance_label, 0, 1)
        movement_grid.addWidget(QLabel("Post-Accel output path"), 0, 2)
        movement_grid.addWidget(self.mouse_output_path_label, 0, 3)
        movement_grid.addWidget(QLabel("Physical net displacement"), 0, 4)
        movement_grid.addWidget(self.mouse_net_displacement_label, 0, 5)
        movement_grid.addWidget(QLabel("Most common 50ms hand travel band"), 1, 0)
        movement_grid.addWidget(self.mouse_dominant_range_label, 1, 1, 1, 2)
        movement_note = QLabel(
            "Physical hand metrics require a supported Raw Accel configuration with setExtraInfo=true for the matching mouse, "
            "an applied driver configuration, and the explicit confirmation above. If your Raw Accel UI/config does not expose "
            "that option, leave confirmation disabled; post-driver X/Y output is still recorded separately."
        )
        movement_note.setObjectName("muted")
        movement_grid.addWidget(movement_note, 2, 0, 1, 6)
        main_layout.addWidget(movement_group)

        mousepad_analysis_group = QGroupBox("MOST FREQUENT MOUSEPAD AREA")
        mousepad_analysis_layout = QGridLayout(mousepad_analysis_group)
        mousepad_analysis_layout.setContentsMargins(8, 6, 8, 6)
        self.mousepad_result_label = QLabel(
            "Complete a recording to calculate the active X/Y ranges and mousepad movement heatmap."
        )
        self.mousepad_result_label.setObjectName("sessionStats")
        self.mousepad_result_label.setWordWrap(True)
        self.view_mousepad_heatmap_button = QPushButton("View Mousepad Heatmap")
        self.view_mousepad_heatmap_button.setEnabled(False)
        self.view_mousepad_heatmap_button.clicked.connect(self._open_mousepad_heatmap)
        mousepad_analysis_layout.addWidget(self.mousepad_result_label, 0, 0)
        mousepad_analysis_layout.addWidget(self.view_mousepad_heatmap_button, 0, 1)
        main_layout.addWidget(mousepad_analysis_group)

        motion_analysis_group = QGroupBox("MOVEMENT RESPONSE ANALYSIS")
        motion_analysis_layout = QGridLayout(motion_analysis_group)
        motion_analysis_layout.setContentsMargins(8, 6, 8, 6)
        self.motion_analysis_label = QLabel(
            "Complete a recording to compare physical hand input with post-Raw Accel output."
        )
        self.motion_analysis_label.setObjectName("sessionStats")
        self.motion_analysis_label.setWordWrap(True)
        self.open_motion_analysis_button = QPushButton("Open movement_analysis.json")
        self.open_motion_analysis_button.setEnabled(
            self.last_session_dir is not None
            and (self.last_session_dir / "movement_analysis.json").is_file()
        )
        self.open_motion_analysis_button.clicked.connect(self._open_motion_analysis_file)
        motion_analysis_layout.addWidget(self.motion_analysis_label, 0, 0)
        motion_analysis_layout.addWidget(self.open_motion_analysis_button, 0, 1)
        main_layout.addWidget(motion_analysis_group)

        controls = QHBoxLayout()

        self.record_button = QPushButton("●  RECORD")
        self.record_button.setObjectName("record")
        self.record_button.clicked.connect(self._start_recording)
        self.stop_button = QPushButton("■  STOP")
        self.stop_button.setObjectName("stop")
        self.stop_button.setEnabled(False)
        self.stop_button.clicked.connect(self._stop_recording)
        self.overlay_button = QPushButton("Show Overlay")
        self.overlay_button.clicked.connect(self._toggle_overlay)
        self.overlay_settings_button = QPushButton("Overlay Settings")
        self.overlay_settings_button.clicked.connect(self._open_overlay_settings)
        self.session_label = QLabel("No active session")
        self.session_label.setObjectName("muted")
        controls.addWidget(self.record_button)
        controls.addWidget(self.stop_button)
        controls.addWidget(self.overlay_button)
        controls.addWidget(self.overlay_settings_button)
        self.graph_button = QPushButton("Show Graph")
        self.graph_button.clicked.connect(self._toggle_graphs)
        controls.addWidget(self.graph_button)
        controls.addStretch(1)
        controls.addWidget(self.session_label)
        main_layout.addLayout(controls)

        session_controls = QHBoxLayout()
        session_caption = QLabel("SESSION")
        session_caption.setObjectName("muted")
        self.session_stats_label = QLabel("00:00:00 elapsed  ·  0 samples  ·  0 dropped")
        self.session_stats_label.setObjectName("sessionStats")
        self.open_session_button = QPushButton("Open Session Folder")
        self.open_session_button.setEnabled(
            self.last_session_dir is not None and self.last_session_dir.is_dir()
        )
        self.open_session_button.clicked.connect(self._open_session_folder)
        self.export_bundle_button = QPushButton("Export Analysis Bundle")
        self.export_bundle_button.setEnabled(
            self.last_session_dir is not None and self.last_session_dir.is_dir()
        )
        self.export_bundle_button.clicked.connect(self._export_analysis_bundle)
        session_controls.addWidget(session_caption)
        session_controls.addWidget(self.session_stats_label, 1)
        session_controls.addWidget(self.export_bundle_button)
        session_controls.addWidget(self.open_session_button)
        main_layout.addLayout(session_controls)

        stats = QGridLayout()
        self.speed_value = self._stat_card(stats, 0, "OUTPUT VELOCITY", "0.00", "counts/ms")
        self.accel_value = self._stat_card(stats, 1, "OUTPUT ACCELERATION", "0.00", "counts/ms²")
        self.jerk_value = self._stat_card(stats, 2, "OUTPUT JERK", "0.00", "counts/ms³")
        self.samples_value = self._stat_card(stats, 3, "SAMPLES", "0", "recorded packets")
        self.input_speed_value = self._stat_card(stats, 4, "HAND INPUT VELOCITY", "—", "counts/ms · verified channel")
        main_layout.addLayout(stats)

        self.graph_container = QWidget()
        self.graph_container.setMinimumHeight(340)
        chart_grid = QGridLayout(self.graph_container)
        chart_grid.setContentsMargins(0, 0, 0, 0)
        chart_grid.setHorizontalSpacing(8)
        chart_grid.setVerticalSpacing(8)
        self.speed_plot = self._make_plot("Mouse velocity", "counts/ms")
        self.accel_plot = self._make_plot("Mouse acceleration", "counts/ms²")
        self.delta_plot = self._make_plot("Raw X / Y movement", "counts / packet")
        self.hist_plot = self._make_plot("Velocity distribution", "samples")
        self.speed_curve = self.speed_plot.plot(pen=pg.mkPen("#63b3ed", width=2))
        self.accel_curve = self.accel_plot.plot(pen=pg.mkPen("#f6ad55", width=2))
        self.dx_curve = self.delta_plot.plot(pen=pg.mkPen("#68d391", width=1.5), name="Delta X")
        self.dy_curve = self.delta_plot.plot(pen=pg.mkPen("#b794f4", width=1.5), name="Delta Y")
        self.hist_curve = self.hist_plot.plot(pen=pg.mkPen("#f687b3", width=2), stepMode="center", fillLevel=0, brush=(246, 135, 179, 35))
        self.delta_plot.addLegend()
        chart_grid.addWidget(self.speed_plot, 0, 0)
        chart_grid.addWidget(self.accel_plot, 0, 1)
        chart_grid.addWidget(self.delta_plot, 1, 0)
        chart_grid.addWidget(self.hist_plot, 1, 1)
        main_layout.addWidget(self.graph_container, stretch=1)
        self.graph_container.setVisible(False)

        footer = QLabel(
            "Capture scope: post-driver mouse output plus optional verified Raw Accel original-input channel. "
            "No keyboard, button clicks, screenshots, or game-memory access."
        )
        footer.setObjectName("muted")
        main_layout.addWidget(footer)

        self.setCentralWidget(root)
        self.setStyleSheet("""
            QMainWindow, QWidget { background: #0d1117; color: #e6edf3; font-family: Segoe UI; font-size: 9pt; }
            QLabel#brand { font-size: 12pt; font-weight: 800; letter-spacing: 1px; color: #f0f6fc; padding: 2px 0; }
            QLabel#badge { border: 1px solid #30363d; border-radius: 6px; padding: 4px 7px; color: #9da7b3; font-size: 8pt; }
            QLabel#info { font-size: 10pt; font-weight: 650; color: #e6edf3; }
            QLabel#muted { color: #8b949e; font-size: 8pt; }
            QLabel#settingCaption { color: #8b949e; font-size: 6.5pt; font-weight: 700; border: none; background: transparent; }
            QLabel#settingValue { color: #f0f6fc; font-size: 8pt; font-weight: 650; border: none; background: transparent; }
            QLabel#sessionStats { color: #c9d1d9; font-size: 8pt; font-weight: 600; }
            QPushButton { background: #21262d; border: 1px solid #30363d; border-radius: 6px; padding: 6px 9px; font-weight: 650; }
            QPushButton:hover { background: #30363d; }
            QPushButton:disabled { color: #6e7681; background: #161b22; }
            QPushButton#record { background: #7f1d1d; border-color: #b91c1c; color: white; min-width: 106px; }
            QPushButton#record:hover { background: #991b1b; }
            QPushButton#stop { background: #263341; color: #e6edf3; min-width: 82px; }
            QSpinBox, QComboBox, QLineEdit { background: #161b22; border: 1px solid #30363d; border-radius: 5px; padding: 4px 6px; }
        """)

    def _add_setting_cells(
        self,
        grid: QGridLayout,
        fields: list[tuple[str, str]],
        columns: int,
    ) -> None:
        for position, (caption, key) in enumerate(fields):
            cell = QWidget()
            cell_layout = QVBoxLayout(cell)
            cell_layout.setContentsMargins(5, 3, 5, 3)
            cell_layout.setSpacing(0)
            caption_label = QLabel(caption.upper())
            caption_label.setObjectName("settingCaption")
            value_label = QLabel("—")
            value_label.setObjectName("settingValue")
            value_label.setTextInteractionFlags(Qt.TextInteractionFlag.TextSelectableByMouse)
            cell_layout.addWidget(caption_label)
            cell_layout.addWidget(value_label)
            cell.setStyleSheet(
                "background: #161b22; border: 1px solid #30363d; border-radius: 7px;"
            )
            grid.addWidget(cell, position // columns, position % columns)
            self.current_setting_labels[key] = value_label

    def _stat_card(self, grid: QGridLayout, column: int, title: str, value: str, unit: str) -> QLabel:
        card = QWidget()
        layout = QVBoxLayout(card)
        layout.setContentsMargins(8, 5, 8, 5)
        layout.setSpacing(1)
        title_label = QLabel(title)
        title_label.setStyleSheet("color: #8b949e; font-size: 8pt; font-weight: 700;")
        value_label = QLabel(value)
        value_label.setStyleSheet("font-size: 15pt; font-weight: 750; color: #f0f6fc;")
        unit_label = QLabel(unit)
        unit_label.setStyleSheet("color: #8b949e; font-size: 8pt;")
        layout.addWidget(title_label)
        layout.addWidget(value_label)
        layout.addWidget(unit_label)
        card.setMinimumHeight(66)
        card.setStyleSheet("background: #161b22; border: 1px solid #30363d; border-radius: 8px;")
        grid.addWidget(card, 0, column)
        return value_label

    def _make_plot(self, title: str, y_label: str) -> pg.PlotWidget:
        plot = pg.PlotWidget(title=title)
        plot.setTitle(title, size="9pt", color="#e6edf3")
        plot.setMinimumHeight(160)
        plot.setLabel("left", y_label)
        plot.setLabel("bottom", "Time / speed")
        plot.showGrid(x=True, y=True, alpha=0.22)
        plot.getPlotItem().getAxis("bottom").setPen("#586069")
        plot.getPlotItem().getAxis("left").setPen("#586069")
        plot.setBackground("#0d1117")
        return plot

    def _on_mousepad_width_changed(self, value: float) -> None:
        self.settings_store.setValue("mousepad/width_cm", round(value, 1))
        self.mousepad_start_x_spin.setMaximum(value)

    def _on_mousepad_height_changed(self, value: float) -> None:
        self.settings_store.setValue("mousepad/height_cm", round(value, 1))
        self.mousepad_start_y_spin.setMaximum(value)

    def _install_capture(self) -> None:
        if not IS_WINDOWS:
            self.capture_badge.setText("RAW INPUT: WINDOWS ONLY")
            self.record_button.setEnabled(False)
            return
        self.native_filter = self.raw_filter
        self.app = self._app_instance()
        self.app.installNativeEventFilter(self.raw_filter)
        # Force creation of the native window handle before registering Raw Input.
        hwnd = int(self.winId())
        self._raw_input_hwnd = hwnd
        # Validate that registration works, then unregister immediately. The
        # app should not receive 1–8 kHz WM_INPUT messages while idle.
        status = self.raw_filter.register(hwnd)
        if status.available:
            self.raw_filter.unregister()
        self.capture_badge.setText(
            "RAW INPUT: READY (ON RECORD)" if status.available else "RAW INPUT: ERROR"
        )
        if not status.available:
            self.record_button.setEnabled(False)
            QMessageBox.warning(self, "Raw Input registration failed", status.message)

    @staticmethod
    def _app_instance():
        from PySide6.QtWidgets import QApplication
        return QApplication.instance()

    def _on_raw_mouse_motion(
        self,
        dx: int,
        dy: int,
        timestamp_ns: int,
        device_handle: int | None = None,
        extra_information: int | None = None,
        device_path: str | None = None,
    ) -> None:
        if not self.recorder.recording:
            return

        physical_input_trusted = False
        session_snapshot = (
            self._recording_rawaccel_snapshot
            if self._recording_rawaccel_snapshot is not None
            else self.current_rawaccel_snapshot
        )
        if device_path and device_path not in self._extra_info_device_status_cache:
            self._extra_info_device_status_cache[device_path] = rawaccel_extra_info_device_status(
                session_snapshot, device_path
            )
        status = (
            self._extra_info_device_status_cache.get(device_path)
            if device_path else rawaccel_extra_info_device_status(session_snapshot, None)
        )
        if (
            self._recording_extra_info_confirmed
            and self.rawaccel_driver_available
            and status
            and status.get("configured")
            and status.get("matched")
        ):
            physical_input_trusted = True

        sample = self.recorder.add_raw_motion(
            dx,
            dy,
            timestamp_ns,
            device_handle,
            extra_information=extra_information,
            device_path=device_path,
            foreground_process_id=self._foreground_process_id,
            physical_input_trusted=physical_input_trusted,
        )
        if sample is not None:
            self.latest_sample = sample
            if sample.physical_dx is not None and sample.physical_dy is not None:
                active_text = (
                    "Dual channel active for the selected mouse. "
                    "Original input and post-driver output are being stored separately."
                )
                if self.rawaccel_extra_info_status_label.text() != active_text:
                    self.rawaccel_extra_info_status_label.setText(active_text)
            elif self._recording_extra_info_confirmed and status:
                message = status.get(
                    "message",
                    "Physical input configuration is not verified.",
                )
                if self.rawaccel_extra_info_status_label.text() != message:
                    self.rawaccel_extra_info_status_label.setText(message)

    def _refresh_foreground_process_id(self) -> None:
        self._foreground_process_id = self.probe.foreground_process_id()

    def _refresh_system_status(self) -> None:
        self.foreground = self.probe.foreground_application()
        app_name = self.foreground.name or "Unknown"
        self.game_label.setText(
            f"Foreground application: {app_name}  |  PID: {self.foreground.process_id or '—'}"
        )
        raw = self.probe.rawaccel_status()
        self.rawaccel_driver_available = raw.detected
        if raw.detected:
            self.driver_badge.setText(f"RAW ACCEL: RESPONDING {raw.version or ''}".strip())
            self.driver_badge.setStyleSheet("color: #34d399; border: 1px solid #275d45; border-radius: 8px; padding: 6px 9px;")
        else:
            self.driver_badge.setText("RAW ACCEL: NOT DETECTED")
            self.driver_badge.setStyleSheet("color: #f6ad55; border: 1px solid #8a5a25; border-radius: 8px; padding: 6px 9px;")
        self.driver_detail.setText(raw.detail + "  A responding driver does not prove a specific profile is assigned to this mouse.")
        self._refresh_rawaccel_settings()
        self._refresh_rawaccel_extra_info_status()

    def _browse_settings(self) -> None:
        path, _ = QFileDialog.getOpenFileName(
            self, "Select Raw Accel settings.json", "", "JSON files (*.json);;All files (*.*)"
        )
        if path:
            self.settings_path = path
            self.settings_path_manual = True
            self.config_path_edit.setText(path)
            self._settings_file_signature = None
            self._refresh_rawaccel_settings(force=True)

    @staticmethod
    def _nested_setting_value(snapshot: dict, key: str):
        value = snapshot
        for part in key.split("."):
            if not isinstance(value, dict):
                return None
            value = value.get(part)
        return value

    @staticmethod
    def _format_setting_value(key: str, value) -> str:
        if value is None:
            return "—"
        if isinstance(value, bool):
            if key == "input_speed.combined":
                return "Whole / combined" if value else "By component"
            return "ON" if value else "OFF"
        if key in {"default_device_config.dpi", "default_device_config.polling_rate_hz"} and value == 0:
            return "Auto (0)"
        if isinstance(value, float):
            return f"{value:g}"
        return str(value)

    def _show_current_settings(self, snapshot: dict | None) -> None:
        values = snapshot or {}
        for caption, key in self.current_setting_fields:
            value = self._nested_setting_value(values, key)
            self.current_setting_labels[key].setText(self._format_setting_value(key, value))

        processing = self._nested_setting_value(values, "input_speed.combined")
        x_mode = self._nested_setting_value(values, "horizontal.mode")
        y_mode = self._nested_setting_value(values, "vertical.mode")
        yx_ratio = self._nested_setting_value(values, "yx_output_dpi_ratio")
        if processing is False:
            interpretation = (
                "BY COMPONENT: X and Y use separate acceleration profiles. "
                f"X mode = {x_mode or 'unknown'}; Y mode = {y_mode or 'unknown'}. "
            )
            if str(y_mode).casefold() == "noaccel":
                interpretation += (
                    "The Y acceleration curve is disabled (noaccel). "
                    "However, Y/X output ratio is still applied after the curve"
                )
                if yx_ratio is not None:
                    interpretation += f" ({float(yx_ratio):g}×)."
                else:
                    interpretation += "."
        elif processing is True:
            interpretation = (
                "WHOLE / COMBINED: one shared X/horizontal curve processes the input vector; "
                "the saved Y curve is not applied as an independent acceleration curve. "
            )
            if yx_ratio is not None:
                interpretation += f"The Y/X output ratio is still applied after the shared curve ({float(yx_ratio):g}×)."
        else:
            interpretation = (
                "Axis processing mode is unavailable. The displayed values are a settings.json snapshot, "
                "not proof of the profile currently active in the driver."
            )
        interpretation += (
            " Settings file values do not prove which device/profile is currently active in Raw Accel."
        )
        self.xy_profile_interpretation_label.setText(interpretation)

    def _toggle_advanced_settings(self) -> None:
        visible = not self.advanced_settings_container.isVisible()
        self.advanced_settings_container.setVisible(visible)
        self.advanced_settings_button.setText(
            "Hide Advanced" if visible else "Show Advanced"
        )

    def _on_settings_profile_changed(self, index: int) -> None:
        if not self.settings_document or index < 0:
            self.current_rawaccel_snapshot = None
            self._extra_info_device_status_cache.clear()
            self._show_current_settings(None)
            self.y_axis_calculator_button.setEnabled(False)
            self._refresh_rawaccel_extra_info_status()
            return
        self.current_rawaccel_snapshot = select_rawaccel_profile(self.settings_document, index)
        self._extra_info_device_status_cache.clear()
        self._show_current_settings(self.current_rawaccel_snapshot)
        self.y_axis_calculator_button.setEnabled(self.current_rawaccel_snapshot is not None)
        self._refresh_rawaccel_extra_info_status()

    def _on_rawaccel_extra_info_confirmation_changed(self, checked: bool) -> None:
        self._extra_info_device_status_cache.clear()
        self._refresh_rawaccel_extra_info_status()

    def _refresh_rawaccel_extra_info_status(self) -> None:
        snapshot = self.current_rawaccel_snapshot
        if not snapshot:
            self.rawaccel_extra_info_checkbox.setEnabled(False)
            if self.rawaccel_extra_info_checkbox.isChecked():
                self.rawaccel_extra_info_checkbox.setChecked(False)
            self.rawaccel_extra_info_status_label.setText(
                "settings.json unavailable; original physical X/Y input cannot be verified."
            )
            return
        default_enabled = bool(
            (snapshot.get("default_device_config") or {}).get("set_extra_info", False)
        )
        device_enabled = any(
            bool((device.get("config") or {}).get("set_extra_info", False))
            for device in (snapshot.get("devices") or [])
            if isinstance(device, dict)
        )
        config_enabled = default_enabled or device_enabled
        self.rawaccel_extra_info_checkbox.setEnabled(config_enabled and self.rawaccel_driver_available)
        if not config_enabled:
            if self.rawaccel_extra_info_checkbox.isChecked():
                self.rawaccel_extra_info_checkbox.setChecked(False)
            self.rawaccel_extra_info_status_label.setText(
                "No setExtraInfo=true value was found. In Raw Accel 1.7.0 the optional field is omitted while disabled. "
                "This configuration provides no verified original-input channel, so this checkbox is unavailable; "
                "the app will still measure post-driver X/Y output."
            )
        elif not self.rawaccel_driver_available:
            self.rawaccel_extra_info_status_label.setText(
                "The settings snapshot contains setExtraInfo=true, but the Raw Accel driver is not responding. "
                "Physical input confirmation is unavailable until the driver responds."
            )
        elif not self.rawaccel_extra_info_checkbox.isChecked():
            self.rawaccel_extra_info_status_label.setText(
                "The settings file contains setExtraInfo=true. This is only a file snapshot; confirm only after "
                "you have applied the configuration and verified that the selected mouse receives original X/Y deltas. "
                "Confirmation resets after each recording."
            )
        else:
            self.rawaccel_extra_info_status_label.setText(
                "Confirmation enabled. Physical input is still trusted only for a matching device configuration."
            )

    def _open_y_axis_calculator(self) -> None:
        snapshot = self.current_rawaccel_snapshot
        if not snapshot or snapshot.get("parse_status") not in {"valid", "valid_json_no_profiles"}:
            QMessageBox.information(
                self,
                "Raw Accel profile unavailable",
                "Select a readable Raw Accel settings.json profile before opening the Y-axis calculator.",
            )
            return
        dialog = RawAccelCalculatorDialog(snapshot, self)
        dialog.exec()

    def _refresh_rawaccel_settings(self, force: bool = False) -> None:
        now = time.monotonic()
        current_exists = bool(self.settings_path and Path(self.settings_path).is_file())

        # Retry automatic discovery every few seconds if no file was found.
        if not self.settings_path_manual and (not current_exists) and (force or now - self._last_settings_scan >= 5.0):
            self._last_settings_scan = now
            discovered = self.probe.find_rawaccel_settings()
            discovered_text = str(discovered) if discovered else None
            if discovered_text != self.settings_path:
                self.settings_path = discovered_text
                self._settings_file_signature = None
                force = True

        if not self.settings_path or not Path(self.settings_path).is_file():
            self.settings_document = None
            self.current_rawaccel_snapshot = None
            self.config_path_edit.setText("")
            self.settings_status_label.setText(
                "settings.json not found · use Browse or set RAWACCEL_SETTINGS_PATH"
            )
            combo = self.settings_profile_combo
            combo.blockSignals(True)
            combo.clear()
            combo.setEnabled(False)
            combo.blockSignals(False)
            self._show_current_settings(None)
            self.y_axis_calculator_button.setEnabled(False)
            return

        path = Path(self.settings_path)
        try:
            stat = path.stat()
            signature = (stat.st_mtime_ns, stat.st_size)
        except OSError as exc:
            self.settings_status_label.setText(f"Cannot read settings.json: {exc}")
            return

        self.config_path_edit.setText(str(path))
        if not force and signature == self._settings_file_signature:
            return
        self._settings_file_signature = signature
        self.settings_document = read_rawaccel_settings(path)

        combo = self.settings_profile_combo
        combo.blockSignals(True)
        combo.clear()
        profiles = self.settings_document.get("profiles") or []
        for profile in profiles:
            combo.addItem(str(profile.get("profile_name") or "(unnamed profile)"))
        combo.setEnabled(len(profiles) > 1)
        combo.setCurrentIndex(0 if profiles else -1)
        combo.blockSignals(False)

        parse_status = self.settings_document.get("parse_status")
        if parse_status == "valid" and profiles:
            version = self.settings_document.get("file_version") or "unknown"
            self.settings_status_label.setText(
                f"Found · Raw Accel settings v{version} · file snapshot only; active device/profile not verified"
            )
            self._on_settings_profile_changed(combo.currentIndex())
        elif parse_status == "valid_json_no_profiles":
            self.settings_status_label.setText("settings.json read, but no profiles were found")
            self.current_rawaccel_snapshot = self.settings_document
            self._show_current_settings(self.current_rawaccel_snapshot)
            self.y_axis_calculator_button.setEnabled(False)
        else:
            error = self.settings_document.get("error") or parse_status or "unknown error"
            self.settings_status_label.setText(f"Could not parse settings.json: {error}")
            self.current_rawaccel_snapshot = self.settings_document
            self._show_current_settings(None)
            self.y_axis_calculator_button.setEnabled(False)

    def _open_overlay_settings(self) -> None:
        dialog = QDialog(self)
        dialog.setWindowTitle("Overlay Settings")
        dialog.setModal(True)
        dialog.setMinimumWidth(360)

        form = QFormLayout(dialog)
        mode_combo = QComboBox()
        mode_combo.addItem("Compact", "compact")
        mode_combo.addItem("Normal", "normal")
        mode_combo.addItem("Detailed", "detailed")
        current_mode = str(self.settings_store.value("overlay/mode", "normal"))
        mode_index = mode_combo.findData(current_mode)
        mode_combo.setCurrentIndex(max(0, mode_index))

        position_combo = QComboBox()
        positions = [
            ("Top right", "top_right"),
            ("Top left", "top_left"),
            ("Bottom right", "bottom_right"),
            ("Bottom left", "bottom_left"),
        ]
        for label, value in positions:
            position_combo.addItem(label, value)
        current_position = str(
            self.settings_store.value("overlay/position", "top_right")
        )
        position_index = position_combo.findData(current_position)
        position_combo.setCurrentIndex(max(0, position_index))

        opacity_row = QWidget()
        opacity_layout = QHBoxLayout(opacity_row)
        opacity_layout.setContentsMargins(0, 0, 0, 0)
        opacity_slider = QSlider(Qt.Orientation.Horizontal)
        opacity_slider.setRange(55, 100)
        opacity_slider.setSingleStep(5)
        opacity_slider.setValue(
            self.settings_store.value("overlay/opacity", 92, type=int)
        )
        opacity_value = QLabel(f"{opacity_slider.value()}%")
        opacity_value.setMinimumWidth(42)
        opacity_slider.valueChanged.connect(
            lambda value: opacity_value.setText(f"{value}%")
        )
        opacity_layout.addWidget(opacity_slider, 1)
        opacity_layout.addWidget(opacity_value)

        form.addRow("HUD layout", mode_combo)
        form.addRow("Opacity", opacity_row)
        form.addRow("Screen position", position_combo)

        buttons = QDialogButtonBox(
            QDialogButtonBox.StandardButton.Ok
            | QDialogButtonBox.StandardButton.Cancel
        )
        buttons.accepted.connect(dialog.accept)
        buttons.rejected.connect(dialog.reject)
        form.addRow(buttons)
        dialog.setStyleSheet(
            """
            QDialog { background: #0d1117; color: #e6edf3; }
            QLabel { color: #c9d1d9; }
            QComboBox { background: #161b22; border: 1px solid #30363d; border-radius: 5px; padding: 5px; }
            QSlider::groove:horizontal { height: 5px; background: #30363d; border-radius: 2px; }
            QSlider::handle:horizontal { background: #f97316; width: 13px; margin: -5px 0; border-radius: 6px; }
            QPushButton { background: #21262d; border: 1px solid #30363d; border-radius: 6px; padding: 6px 12px; }
            """
        )

        if dialog.exec() != QDialog.DialogCode.Accepted:
            return

        mode = str(mode_combo.currentData())
        position = str(position_combo.currentData())
        opacity = opacity_slider.value()
        self.overlay.apply_preferences(mode=mode, opacity=opacity, position=position)
        self.settings_store.setValue("overlay/mode", mode)
        self.settings_store.setValue("overlay/opacity", opacity)
        self.settings_store.setValue("overlay/position", position)

    @staticmethod
    def _format_elapsed(seconds: float) -> str:
        total = max(0, int(seconds))
        hours, remainder = divmod(total, 3600)
        minutes, seconds_part = divmod(remainder, 60)
        return f"{hours:02d}:{minutes:02d}:{seconds_part:02d}"

    def _export_analysis_bundle(self) -> None:
        if self.recorder.recording:
            QMessageBox.information(
                self, "Stop recording first", "Stop the current session before exporting its analysis bundle."
            )
            return
        folder = self.last_session_dir
        if folder is None or not folder.is_dir():
            QMessageBox.information(self, "No session", "No saved session is available to export.")
            return
        suggested = folder.parent / f"{folder.name}-analysis.zip"
        filename, _ = QFileDialog.getSaveFileName(
            self, "Export compact analysis bundle", str(suggested), "ZIP archive (*.zip)"
        )
        if not filename:
            return
        try:
            destination = export_analysis_bundle(folder, filename)
        except Exception as exc:
            QMessageBox.critical(self, "Export failed", str(exc))
            return
        QMessageBox.information(
            self,
            "Analysis bundle exported",
            f"Saved compact bundle to:\n{destination}\n\nRaw telemetry.jsonl is excluded; compact physical-movement metrics are included.",
        )

    def _refresh_mousepad_analysis(self, session_dir: Path | None) -> None:
        self.view_mousepad_heatmap_button.setEnabled(False)
        self.last_mousepad_analysis = None
        if session_dir is None:
            self.mousepad_result_label.setText("No saved mousepad analysis is available.")
            return

        summary_path = session_dir / "summary.json"
        try:
            summary = json.loads(summary_path.read_text(encoding="utf-8"))
            analysis = summary.get("mousepad_usage")
        except (OSError, json.JSONDecodeError) as exc:
            self.mousepad_result_label.setText(f"Could not read mousepad analysis: {exc}")
            return

        if not isinstance(analysis, dict) or not analysis.get("enabled"):
            self.mousepad_result_label.setText("Mousepad analysis is unavailable for this session.")
            return

        x_range = analysis.get("most_frequent_x_range_cm")
        y_range = analysis.get("most_frequent_y_range_cm")
        area = analysis.get("most_frequent_area_cm2", 0.0)
        area_fraction = 100.0 * float(analysis.get("most_frequent_area_path_fraction", 0.0))
        mapped = float(analysis.get("mapped_path_distance_cm", 0.0))
        off_pad = float(analysis.get("off_pad_path_distance_cm", 0.0))

        def format_range(value: dict | None) -> str:
            if not isinstance(value, dict):
                return "Not enough movement"
            return (
                f"{float(value.get('min_cm', 0.0)):.1f}–"
                f"{float(value.get('max_cm', 0.0)):.1f} cm "
                f"(span {float(value.get('range_cm', 0.0)):.1f} cm)"
            )

        self.mousepad_result_label.setText(
            f"X most-frequent range (80% of X path): {format_range(x_range)}    ·    "
            f"Y most-frequent range (80% of Y path): {format_range(y_range)}\n"
            f"Most-frequent area: {float(area):.1f} cm² "
            f"({area_fraction:.0f}% of mapped movement in the densest cells)    ·    "
            f"Mapped path: {mapped:.1f} cm    ·    Off-pad: {off_pad:.1f} cm"
        )
        heatmap = analysis.get("heatmap")
        self.last_mousepad_analysis = analysis
        self.view_mousepad_heatmap_button.setEnabled(
            isinstance(heatmap, dict) and isinstance(heatmap.get("grid_path_distance_cm"), list)
        )

    def _open_mousepad_heatmap(self) -> None:
        analysis = getattr(self, "last_mousepad_analysis", None)
        if not isinstance(analysis, dict):
            self._refresh_mousepad_analysis(self.last_session_dir)
            analysis = getattr(self, "last_mousepad_analysis", None)
        if not isinstance(analysis, dict):
            return
        dialog = MousepadHeatmapDialog(analysis, self)
        dialog.exec()

    def _flush_motion_aggregates(self) -> None:
        if self.recorder.recording:
            self.recorder.flush_aggregates()

    def _refresh_mouse_distance_metrics(self) -> None:
        if self.recorder.physical_input_available:
            path_cm = self.recorder.total_path_distance_cm
            net_cm = self.recorder.net_displacement_cm
            self.mouse_path_distance_label.setText(
                f"{path_cm:.2f} cm  ·  {path_cm * 10.0:.2f} mm"
            )
            self.mouse_net_displacement_label.setText(
                f"{net_cm:.2f} cm  ·  {net_cm * 10.0:.2f} mm"
            )
            self.mouse_dominant_range_label.setText(
                self.recorder.dominant_50ms_band or "Collecting…"
            )
        else:
            self.mouse_path_distance_label.setText("Not verified")
            self.mouse_net_displacement_label.setText("Not verified")
            self.mouse_dominant_range_label.setText("No physical-input samples")
        self.mouse_output_path_label.setText(
            f"{self.recorder.output_path_counts:.1f} counts"
        )

    def _refresh_motion_analysis(self, session_dir: Path | None) -> None:
        self.open_motion_analysis_button.setEnabled(False)
        if session_dir is None or not session_dir.is_dir():
            self.motion_analysis_label.setText(
                "Complete a recording to compare physical hand input with post-Raw Accel output."
            )
            return
        path = session_dir / "movement_analysis.json"
        if not path.is_file():
            self.motion_analysis_label.setText("No movement analysis report is available for this session.")
            return
        try:
            result = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as exc:
            self.motion_analysis_label.setText(f"Could not read movement analysis: {exc}")
            return

        quality = result.get("data_quality") or {}
        hand = result.get("physical_hand_input") or {}
        output = result.get("post_accel_output") or {}
        response = result.get("observed_acceleration_response") or {}
        coverage = 100.0 * float(quality.get("physical_input_coverage_fraction") or 0.0)
        focus = result.get("foreground_context") or {}
        integrity = result.get("recorder_integrity") or {}
        integrity_text = (
            f"Data status: {quality.get('status', 'unknown')}  ·  "
            f"dropped raw packets: {integrity.get('dropped_samples', 0)}"
        )
        focus_text = (
            f"Foreground PIDs seen: {focus.get('unique_process_count', 0)}  ·  "
            f"focus switches: {focus.get('observed_focus_switch_count', 0)}"
        )
        try:
            session_summary = json.loads((session_dir / "summary.json").read_text(encoding="utf-8"))
            game_links = session_summary.get("linked_game_sessions") or []
        except (OSError, json.JSONDecodeError):
            game_links = []
        comparable_links = sum(1 for link in game_links if link.get("clock_comparable"))
        paired_text = (
            f"ValTrainer sessions linked: {len(game_links)}  ·  "
            f"same-QPC comparable: {comparable_links}  ·  "
            f"pairing manifest: {'paired_game_sessions.json' if game_links else 'no game beacon received'}"
        )
        if result.get("physical_hand_input"):
            output_input_ratio = response.get("overall_output_to_input_path_ratio")
            ratio_text = (
                f"{output_input_ratio:.4f}"
                if output_input_ratio is not None else "—"
            )
            hand_axes = hand.get("axis_metrics") or {}
            output_axes = output.get("axis_metrics") or {}
            axis_text = (
                f"Hand X/Y reversals: {((hand_axes.get('x') or {}).get('direction_reversal_count', 0))}/"
                f"{((hand_axes.get('y') or {}).get('direction_reversal_count', 0))}  ·  "
                f"Output X/Y reversals: {((output_axes.get('x') or {}).get('direction_reversal_count', 0))}/"
                f"{((output_axes.get('y') or {}).get('direction_reversal_count', 0))}"
            )
            self.motion_analysis_label.setText(
                f"Physical input coverage: {coverage:.1f}%  ·  "
                f"{integrity_text}\n"
                f"Hand path: {float(hand.get('path_distance_cm') or 0.0):.2f} cm  ·  "
                f"Output path: {float(output.get('path_distance_counts') or 0.0):.1f} counts\n"
                f"{axis_text}  ·  {focus_text}\n"
                f"{paired_text}\n"
                f"Observed output/input path ratio: {ratio_text}\n"
                f"Hand variation proxy: {hand.get('high_frequency_velocity_residual_percent', '—')}%  ·  "
                f"Output variation proxy: {output.get('high_frequency_velocity_residual_percent', '—')}%\n"
                "Target-relative aim metrics are not measured yet; they require timestamped target and hit events."
            )
        else:
            output_axes = output.get("axis_metrics") or {}
            x_axis = output_axes.get("x") or {}
            y_axis = output_axes.get("y") or {}
            self.motion_analysis_label.setText(
                "Output-only recording: physical hand input is not verified.\n"
                f"Output X: path {x_axis.get('absolute_delta_counts', 0):,} counts  ·  "
                f"reversals {x_axis.get('direction_reversal_count', 0)}  ·  "
                f"p95 speed {x_axis.get('p95_abs_speed_counts_ms', '—')} counts/ms\n"
                f"Output Y: path {y_axis.get('absolute_delta_counts', 0):,} counts  ·  "
                f"reversals {y_axis.get('direction_reversal_count', 0)}  ·  "
                f"p95 speed {y_axis.get('p95_abs_speed_counts_ms', '—')} counts/ms\n"
                f"{integrity_text}\n"
                f"{focus_text}\n"
                f"{paired_text}\n"
                "Game-applied camera input and target results are stored in the linked ValTrainer session file."
            )
        self.open_motion_analysis_button.setEnabled(True)

    def _open_motion_analysis_file(self) -> None:
        folder = self.last_session_dir
        path = folder / "movement_analysis.json" if folder else None
        if path is None or not path.is_file():
            QMessageBox.information(self, "No analysis", "No movement analysis report exists for this session.")
            return
        opened = QDesktopServices.openUrl(QUrl.fromLocalFile(str(path.resolve())))
        if not opened:
            QMessageBox.warning(self, "Could not open analysis", "Windows did not open movement_analysis.json.")

    def _refresh_session_controls(self) -> None:
        elapsed = self._last_duration_s
        if self.recorder.recording and self._recording_started_monotonic is not None:
            elapsed = time.monotonic() - self._recording_started_monotonic
        self.session_stats_label.setText(
            f"{self._format_elapsed(elapsed)} elapsed  ·  "
            f"{self.recorder.total_sample_count:,} samples  ·  "
            f"{self.recorder.dropped_samples:,} dropped"
        )

    def _open_session_folder(self) -> None:
        folder = self.last_session_dir
        if folder is None or not folder.is_dir():
            self.open_session_button.setEnabled(False)
            QMessageBox.information(
                self, "Session folder unavailable", "No saved session folder is available yet."
            )
            return
        opened = QDesktopServices.openUrl(QUrl.fromLocalFile(str(folder.resolve())))
        if not opened:
            QMessageBox.warning(
                self, "Could not open folder", "Windows did not open the selected session folder."
            )

    def _selected_poll_rate(self) -> int | None:
        text = self.poll_combo.currentText()
        if text.startswith("Unknown"):
            return None
        return int(text.split()[0])

    def _start_recording(self) -> None:
        if not IS_WINDOWS:
            QMessageBox.warning(self, "Unsupported platform", "Raw mouse capture currently requires Windows 10/11.")
            return
        # Refresh/discover the Raw Accel file immediately before freezing session metadata.
        self._refresh_rawaccel_settings(force=True)
        raw_status = self.probe.rawaccel_status()
        self.rawaccel_driver_available = raw_status.detected
        config_snapshot = dict(self.current_rawaccel_snapshot) if self.current_rawaccel_snapshot else None
        try:
            settings_file_sha256 = (
                hashlib.sha256(Path(self.settings_path).read_bytes()).hexdigest()
                if self.settings_path and Path(self.settings_path).is_file() else None
            )
        except OSError:
            settings_file_sha256 = None
        try:
            selected_profile_for_hash = (
                {key: value for key, value in config_snapshot.items() if key != "profile_catalog"}
                if config_snapshot is not None else None
            )
            selected_profile_snapshot_sha256 = (
                canonical_json_sha256(selected_profile_for_hash)
                if selected_profile_for_hash is not None else None
            )
        except (TypeError, ValueError):
            selected_profile_snapshot_sha256 = None
        app = self.foreground
        if self._raw_input_hwnd is None:
            QMessageBox.warning(self, "Raw Input unavailable", "The application window handle is not ready.")
            return
        raw_capture_status = self.raw_filter.register(self._raw_input_hwnd)
        if not raw_capture_status.available:
            QMessageBox.warning(self, "Raw Input registration failed", raw_capture_status.message)
            return
        metadata = SessionMetadata(
            session_id=str(uuid.uuid4()),
            started_at_utc=datetime.now(timezone.utc).isoformat(),
            application_name=app.name,
            executable=app.executable,
            process_id=app.process_id,
            mouse_dpi=self.dpi_spin.value(),
            polling_rate_hz=self._selected_poll_rate(),
            rawaccel_driver_detected=raw_status.detected,
            rawaccel_driver_version=raw_status.version,
            rawaccel_config_path=self.settings_path,
            rawaccel_config_snapshot=config_snapshot,
            rawaccel_settings_file_sha256=settings_file_sha256,
            rawaccel_selected_profile_snapshot_sha256=selected_profile_snapshot_sha256,
            rawaccel_extra_info_user_confirmed=self.rawaccel_extra_info_checkbox.isChecked(),
            mousepad_width_cm=self.mousepad_width_spin.value(),
            mousepad_height_cm=self.mousepad_height_spin.value(),
            mousepad_start_x_cm=self.mousepad_start_x_spin.value(),
            mousepad_start_y_cm=self.mousepad_start_y_spin.value(),
        )
        try:
            session_dir = self.recorder.start(metadata)
        except Exception as exc:
            self.raw_filter.unregister()
            QMessageBox.critical(self, "Could not start recording", str(exc))
            return
        self.last_session_dir = session_dir
        self._refresh_foreground_process_id()
        self.focus_timer.start(50)
        self.raw_filter.set_capture_enabled(True)
        self._recording_rawaccel_snapshot = config_snapshot
        self._recording_extra_info_confirmed = self.rawaccel_extra_info_checkbox.isChecked()
        self.rawaccel_extra_info_checkbox.setEnabled(False)
        self.settings_profile_combo.setEnabled(False)
        bridge_ok, bridge_message = self.environment_bridge.start()
        self.environment_badge.setText(
            "ENV LINK: LISTENING" if bridge_ok else "ENV LINK: OFFLINE"
        )
        self.environment_badge.setToolTip(bridge_message)
        self.browse_settings_button.setEnabled(False)
        self.settings_store.setValue("session/last_directory", str(session_dir))
        self.open_session_button.setEnabled(True)
        self.export_bundle_button.setEnabled(False)
        self._recording_started_monotonic = time.monotonic()
        self._last_duration_s = 0.0
        self.last_mousepad_analysis = None
        self._extra_info_device_status_cache.clear()
        self.mousepad_result_label.setText("Recording mousepad movement…")
        self.motion_analysis_label.setText("Recording dual-channel movement telemetry…")
        self.open_motion_analysis_button.setEnabled(False)
        self.view_mousepad_heatmap_button.setEnabled(False)
        self.record_button.setEnabled(False)
        self.stop_button.setEnabled(True)
        self.session_label.setText(f"Recording: {session_dir.name}")
        self._refresh_session_controls()
        self.overlay.update_metrics(True, app.name, 0.0, 0.0, None, 0.0)
        self._toggle_overlay(force_show=True)

    def _stop_recording(self) -> None:
        self.focus_timer.stop()
        self.environment_bridge.stop()
        self.environment_badge.setText("ENV LINK: IDLE")
        self.environment_badge.setToolTip(
            f"Loopback UDP event bridge stopped · {self.environment_bridge.accepted_count} accepted · "
            f"{self.environment_bridge.invalid_count} rejected"
        )
        self.raw_filter.set_capture_enabled(False)
        self.raw_filter.unregister()
        session_dir = self.recorder.stop()
        if self._recording_started_monotonic is not None:
            self._last_duration_s = time.monotonic() - self._recording_started_monotonic
        self._recording_started_monotonic = None
        if session_dir is not None:
            self.last_session_dir = session_dir
            self.settings_store.setValue("session/last_directory", str(session_dir))
            self.open_session_button.setEnabled(session_dir.is_dir())
        self.record_button.setEnabled(True)
        self.stop_button.setEnabled(False)
        self.export_bundle_button.setEnabled(session_dir is not None and session_dir.is_dir())
        self.session_label.setText(
            f"Saved: {session_dir.name}" if session_dir else "No active session"
        )
        self._recording_rawaccel_snapshot = None
        self._recording_extra_info_confirmed = False
        self.rawaccel_extra_info_checkbox.setEnabled(True)
        self.rawaccel_extra_info_checkbox.setChecked(False)
        self.settings_profile_combo.setEnabled(bool(
            self.settings_document and self.settings_document.get("profiles")
        ))
        self.browse_settings_button.setEnabled(True)
        self._extra_info_device_status_cache.clear()
        self._refresh_session_controls()
        self._refresh_mousepad_analysis(session_dir)
        self._refresh_motion_analysis(session_dir)
        self.overlay.update_metrics(
            False, self.foreground.name, 0, 0, None, self._last_duration_s
        )

    def _toggle_overlay(self, force_show: bool = False) -> None:
        if force_show or not self.overlay.isVisible():
            self.overlay.move_to_position()
            self.overlay.show()
            self.overlay_button.setText("Hide Overlay")
        else:
            self.overlay.hide()
            self.overlay_button.setText("Show Overlay")

    def _toggle_graphs(self) -> None:
        self.graphs_visible = not self.graphs_visible
        self.graph_container.setVisible(self.graphs_visible)
        self.graph_button.setText("Hide Graph" if self.graphs_visible else "Show Graph")
        if self.graphs_visible:
            self._refresh_graphs()

    def _refresh_metrics(self) -> None:
        self._refresh_session_controls()
        self._refresh_mouse_distance_metrics()
        samples = self.recorder.snapshot()
        if samples:
            sample = samples[-1]
            if sample.timing_valid:
                self.speed_value.setText(f"{sample.speed_counts_ms:.2f}")
                self.accel_value.setText(f"{sample.acceleration_counts_ms2:.2f}")
                self.jerk_value.setText(f"{sample.jerk_counts_ms3:.2f}")
                self.input_speed_value.setText(
                    f"{sample.input_speed_counts_ms:.2f}"
                    if sample.input_speed_counts_ms is not None else "—"
                )
            else:
                self.speed_value.setText("—")
                self.accel_value.setText("—")
                self.jerk_value.setText("—")
                self.input_speed_value.setText("—")
        self.samples_value.setText(str(self.recorder.total_sample_count))

        if self.recorder.recording:
            elapsed = (
                time.monotonic() - self._recording_started_monotonic
                if self._recording_started_monotonic is not None
                else 0.0
            )
            current = samples[-1] if samples else None
            self.overlay.update_metrics(
                True,
                self.foreground.name,
                current.speed_counts_ms if current and current.timing_valid else 0.0,
                current.acceleration_counts_ms2 if current and current.timing_valid else 0.0,
                current.direction_change_deg if current else None,
                elapsed,
            )

    def _refresh_graphs(self) -> None:
        if not self.graphs_visible:
            return
        samples = self.recorder.snapshot()
        if not samples:
            return
        recent = samples[-3000:]
        t = np.asarray([s.elapsed_s for s in recent], dtype=float)
        speed = np.asarray(
            [s.speed_counts_ms if s.timing_valid else np.nan for s in recent],
            dtype=float,
        )
        acceleration = np.asarray(
            [s.acceleration_counts_ms2 if s.timing_valid else np.nan for s in recent],
            dtype=float,
        )
        dx = np.asarray([s.dx for s in recent], dtype=float)
        dy = np.asarray([s.dy for s in recent], dtype=float)
        self.speed_curve.setData(t, speed)
        self.accel_curve.setData(t, acceleration)
        self.dx_curve.setData(t, dx)
        self.dy_curve.setData(t, dy)
        finite_speed = speed[np.isfinite(speed)]
        if len(finite_speed) > 1:
            max_speed = max(float(np.max(finite_speed)), 0.1)
            counts, edges = np.histogram(finite_speed, bins=32, range=(0, max_speed))
            bin_centers = (edges[:-1] + edges[1:]) / 2.0
            self.hist_curve.setData(bin_centers, counts)
        else:
            self.hist_curve.setData([], [])

    def closeEvent(self, event) -> None:  # noqa: N802 - Qt API name
        self.focus_timer.stop()
        self.environment_bridge.stop()
        self.raw_filter.set_capture_enabled(False)
        self.raw_filter.unregister()
        if self.recorder.recording:
            self.recorder.stop()
        self.overlay.close()
        super().closeEvent(event)

class MousepadHeatmapDialog(QDialog):
    """Render the saved physical mousepad path-density grid."""

    def __init__(self, analysis: dict, parent=None) -> None:
        super().__init__(parent)
        self.setWindowTitle("AccelCalibrator · Mousepad Usage Heatmap")
        self.resize(920, 680)
        layout = QVBoxLayout(self)

        width = float(analysis.get("pad_width_cm", 0.0))
        height = float(analysis.get("pad_height_cm", 0.0))
        heatmap = analysis.get("heatmap") or {}
        grid = heatmap.get("grid_path_distance_cm")
        if not isinstance(grid, list) or not grid or not grid[0]:
            layout.addWidget(QLabel("No heatmap samples were recorded for this session."))
            return

        x_range = analysis.get("most_frequent_x_range_cm") or {}
        y_range = analysis.get("most_frequent_y_range_cm") or {}
        area = float(analysis.get("most_frequent_area_cm2", 0.0))
        header = QLabel(
            f"Pad: {width:.1f} × {height:.1f} cm    ·    "
            f"X active range: {x_range.get('min_cm', '—')}–{x_range.get('max_cm', '—')} cm    ·    "
            f"Y active range: {y_range.get('min_cm', '—')}–{y_range.get('max_cm', '—')} cm    ·    "
            f"Dense area: {area:.1f} cm²"
        )
        header.setWordWrap(True)
        layout.addWidget(header)

        plot = pg.PlotWidget()
        plot.setBackground("#0d1117")
        plot.setLabel("bottom", "X · cm from left edge")
        plot.setLabel("left", "Y · cm from top edge")
        plot.showGrid(x=True, y=True, alpha=0.18)
        plot.setTitle("Mouse movement density · path distance per cell", color="#e6edf3", size="10pt")

        image_item = pg.ImageItem(axisOrder="row-major")
        image_item.setImage(np.asarray(grid, dtype=float), autoLevels=True)
        image_item.setLookupTable(pg.colormap.get("inferno").getLookupTable(0.0, 1.0, 256))
        image_item.setRect(QRectF(0.0, 0.0, width, height))
        plot.addItem(image_item)
        view_box = plot.getViewBox()
        view_box.setAspectLocked(True, ratio=1.0)
        view_box.invertY(True)
        plot.setXRange(0.0, width, padding=0)
        plot.setYRange(0.0, height, padding=0)
        layout.addWidget(plot, 1)

        note = QLabel(
            "Brighter cells represent more physical mouse travel through that part of the pad. "
            "This is movement-path density, not time spent motionless; the map is anchored to "
            "the start X/Y coordinate entered before recording."
        )
        note.setWordWrap(True)
        note.setObjectName("muted")
        layout.addWidget(note)

