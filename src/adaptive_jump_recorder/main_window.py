from __future__ import annotations

import os
import sys
import time
import uuid
from collections import deque
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
import pyqtgraph as pg
from PySide6.QtCore import QSettings, QTimer, Qt, QUrl
from PySide6.QtGui import QDesktopServices
from PySide6.QtWidgets import (
    QDialog,
    QDialogButtonBox,
    QFormLayout,
    QSlider,
    QComboBox,
    QCheckBox,
    QDoubleSpinBox,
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
from .system_probe import (
    SystemProbe,
    read_rawaccel_settings,
    select_rawaccel_profile,
)
from .calibration_math import calculate_cm_per_360
from .screen_capture import ScreenFrameRecorder
from .session_export import export_analysis_bundle
from .telemetry import SessionMetadata, SessionRecorder
from .windows_capture import IS_WINDOWS, RawMouseInputFilter


APP_ROOT = Path(__file__).resolve().parents[2]
SESSIONS_ROOT = APP_ROOT / "data" / "sessions"


class MainWindow(QMainWindow):
    def __init__(self) -> None:
        super().__init__()
        self.setWindowTitle(f"Adaptive Jump Recorder v{__version__}")
        self.resize(1120, 790)
        self.setMinimumSize(920, 660)

        self.settings_store = QSettings("larnzs", "AccelCalibrator")
        self.probe = SystemProbe()
        self.recorder = SessionRecorder(SESSIONS_ROOT)
        self.screen_recorder = ScreenFrameRecorder()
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
        self.settings_path: str | None = None
        self.settings_path_manual = False
        self.settings_document: dict | None = None
        self.current_rawaccel_snapshot: dict | None = None
        self._settings_file_signature: tuple[int, int] | None = None
        self._last_settings_scan = 0.0
        self.foreground = self.probe.foreground_application()
        self.latest_sample = None
        self.latest_sample_time = 0.0
        self.graph_window_s = 12.0
        self.graphs_visible = False

        self._build_ui()
        self._install_capture()

        self.probe_timer = QTimer(self)
        self.probe_timer.timeout.connect(self._refresh_system_status)
        self.probe_timer.start(1000)

        self.graph_timer = QTimer(self)
        self.graph_timer.timeout.connect(self._refresh_graphs)
        self.graph_timer.start(50)

        self.metric_timer = QTimer(self)
        self.metric_timer.timeout.connect(self._refresh_metrics)
        self.metric_timer.start(100)

        self._refresh_system_status()
        self._refresh_rawaccel_settings(force=True)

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
        header.addWidget(self.driver_badge)
        header.addWidget(self.capture_badge)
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
        info_grid.addWidget(self.config_path_edit, 2, 0, 1, 3)
        info_grid.addWidget(browse_button, 2, 3)
        main_layout.addLayout(info_grid)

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
        current_settings_layout.addLayout(settings_header)

        self.current_setting_labels: dict[str, QLabel] = {}
        self.current_setting_fields = [
            ("Profile", "profile_name"),
            ("File version", "file_version"),
            ("H mode", "horizontal.mode"),
            ("H gain", "horizontal.gain_enabled"),
            ("Jump input", "horizontal.jump_input"),
            ("Jump output", "horizontal.jump_output"),
            ("H cap mode", "horizontal.cap_mode"),
            ("H smooth", "horizontal.smooth"),
            ("H input offset", "horizontal.input_offset"),
            ("H output offset", "horizontal.output_offset"),
            ("V mode", "vertical.mode"),
            ("V gain", "vertical.gain_enabled"),
            ("V jump input", "vertical.jump_input"),
            ("V jump output", "vertical.jump_output"),
            ("V smooth", "vertical.smooth"),
            ("V input offset", "vertical.input_offset"),
            ("V output offset", "vertical.output_offset"),
            ("Output DPI", "output_dpi"),
            ("Y/X ratio", "yx_output_dpi_ratio"),
            ("L/R ratio", "lr_output_dpi_ratio"),
            ("U/D ratio", "ud_output_dpi_ratio"),
            ("Rotation", "rotation_degrees"),
            ("Angle snap", "angle_snapping_degrees"),
            ("Input speed cap", "input_speed_cap"),
            ("Speed calculation", "input_speed.combined"),
            ("LpNorm", "input_speed.lp_norm"),
            ("Input half-life", "input_speed.input_half_life_ms"),
            ("Scale half-life", "input_speed.scale_half_life_ms"),
            ("Output half-life", "input_speed.output_half_life_ms"),
            ("Device disabled", "default_device_config.disable"),
            ("Raw Accel DPI", "default_device_config.dpi"),
            ("Raw Accel polling", "default_device_config.polling_rate_hz"),
            ("Fixed polling interval", "default_device_config.constant_time_interval"),
            ("Device mappings", "devices_count"),
        ]
        basic_keys = {
            "profile_name",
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
        main_layout.addWidget(self.current_settings_group)

        # Physical calibration inputs and optional synchronized visual sampling.
        calibration_group = QGroupBox("CALIBRATION  ·  PHYSICAL SCALE & TRIALS")
        calibration_grid = QGridLayout(calibration_group)
        calibration_grid.setContentsMargins(8, 6, 8, 6)
        calibration_grid.setHorizontalSpacing(8)
        calibration_grid.setVerticalSpacing(4)

        self.game_sensitivity_spin = QDoubleSpinBox()
        self.game_sensitivity_spin.setDecimals(3)
        self.game_sensitivity_spin.setRange(0.001, 100.0)
        self.game_sensitivity_spin.setSingleStep(0.01)
        self.game_sensitivity_spin.setValue(0.75)
        self.yaw_factor_spin = QDoubleSpinBox()
        self.yaw_factor_spin.setDecimals(4)
        self.yaw_factor_spin.setRange(0.0001, 10.0)
        self.yaw_factor_spin.setSingleStep(0.001)
        self.yaw_factor_spin.setValue(0.022)
        self.cm360_value_label = QLabel("—")
        self.cm360_value_label.setObjectName("sessionStats")
        calibration_grid.addWidget(QLabel("Game sensitivity"), 0, 0)
        calibration_grid.addWidget(self.game_sensitivity_spin, 0, 1)
        calibration_grid.addWidget(QLabel("Yaw factor (deg/count)"), 0, 2)
        calibration_grid.addWidget(self.yaw_factor_spin, 0, 3)
        calibration_grid.addWidget(QLabel("Base turn distance"), 0, 4)
        calibration_grid.addWidget(self.cm360_value_label, 0, 5)

        self.target_distance_spin = QDoubleSpinBox()
        self.target_distance_spin.setDecimals(2)
        self.target_distance_spin.setRange(1.0, 100.0)
        self.target_distance_spin.setSingleStep(1.0)
        self.target_distance_spin.setValue(1.0)
        self.target_distance_value_label = QLabel("100.00 cm  ·  1000.00 mm")
        self.target_distance_value_label.setObjectName("sessionStats")
        self.start_trial_button = QPushButton("Start Trial")
        self.start_trial_button.setEnabled(False)
        self.start_trial_button.clicked.connect(self._start_trial)
        self.end_trial_button = QPushButton("End Trial")
        self.end_trial_button.setEnabled(False)
        self.end_trial_button.clicked.connect(self._end_trial)
        self.trial_status_label = QLabel("No active trial")
        self.trial_status_label.setObjectName("muted")
        calibration_grid.addWidget(QLabel("Target distance (m)"), 1, 0)
        calibration_grid.addWidget(self.target_distance_spin, 1, 1)
        calibration_grid.addWidget(self.target_distance_value_label, 1, 2, 1, 2)
        calibration_grid.addWidget(self.start_trial_button, 1, 4)
        calibration_grid.addWidget(self.end_trial_button, 1, 5)
        calibration_grid.addWidget(self.trial_status_label, 2, 0, 1, 6)

        self.capture_frames_checkbox = QCheckBox("Capture visual frames (optional)")
        self.capture_frames_checkbox.setChecked(False)
        self.capture_fps_combo = QComboBox()
        self.capture_fps_combo.addItems(["5 FPS", "10 FPS", "15 FPS", "30 FPS"])
        self.capture_fps_combo.setCurrentText("15 FPS")
        self.visual_capture_note = QLabel(
            "Primary monitor · JPEG samples · saved locally and time-synced with mouse input"
        )
        self.visual_capture_note.setObjectName("muted")
        calibration_grid.addWidget(self.capture_frames_checkbox, 3, 0, 1, 2)
        calibration_grid.addWidget(QLabel("Sampling"), 3, 2)
        calibration_grid.addWidget(self.capture_fps_combo, 3, 3)
        calibration_grid.addWidget(self.visual_capture_note, 3, 4, 1, 2)
        main_layout.addWidget(calibration_group)

        self.dpi_spin.valueChanged.connect(self._refresh_calibration_labels)
        self.game_sensitivity_spin.valueChanged.connect(self._refresh_calibration_labels)
        self.yaw_factor_spin.valueChanged.connect(self._refresh_calibration_labels)
        self.target_distance_spin.valueChanged.connect(self._refresh_calibration_labels)
        self._refresh_calibration_labels()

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
        self.speed_value = self._stat_card(stats, 0, "VELOCITY", "0.00", "counts/ms")
        self.accel_value = self._stat_card(stats, 1, "ACCELERATION", "0.00", "counts/ms²")
        self.jerk_value = self._stat_card(stats, 2, "JERK", "0.00", "counts/ms³")
        self.samples_value = self._stat_card(stats, 3, "SAMPLES", "0", "recorded packets")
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
            "Capture scope: relative mouse movement only. No keyboard, button clicks, screenshots, or game-memory access."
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
        status = self.raw_filter.register(hwnd)
        self.capture_badge.setText("RAW INPUT: READY" if status.available else "RAW INPUT: ERROR")
        if not status.available:
            self.record_button.setEnabled(False)
            QMessageBox.warning(self, "Raw Input registration failed", status.message)

    @staticmethod
    def _app_instance():
        from PySide6.QtWidgets import QApplication
        return QApplication.instance()

    def _on_raw_mouse_motion(
        self, dx: int, dy: int, timestamp_ns: int, device_handle: int | None = None
    ) -> None:
        if not self.recorder.recording:
            return
        sample = self.recorder.add_raw_motion(dx, dy, timestamp_ns, device_handle)
        if sample is not None:
            self.latest_sample = sample

    def _refresh_system_status(self) -> None:
        self.foreground = self.probe.foreground_application()
        app_name = self.foreground.name or "Unknown"
        self.game_label.setText(
            f"Foreground application: {app_name}  |  PID: {self.foreground.process_id or '—'}"
        )
        raw = self.probe.rawaccel_status()
        if raw.detected:
            self.driver_badge.setText(f"RAW ACCEL: RESPONDING {raw.version or ''}".strip())
            self.driver_badge.setStyleSheet("color: #34d399; border: 1px solid #275d45; border-radius: 8px; padding: 6px 9px;")
        else:
            self.driver_badge.setText("RAW ACCEL: NOT DETECTED")
            self.driver_badge.setStyleSheet("color: #f6ad55; border: 1px solid #8a5a25; border-radius: 8px; padding: 6px 9px;")
        self.driver_detail.setText(raw.detail + "  A responding driver does not prove a specific profile is assigned to this mouse.")
        self._refresh_rawaccel_settings()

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

    def _toggle_advanced_settings(self) -> None:
        visible = not self.advanced_settings_container.isVisible()
        self.advanced_settings_container.setVisible(visible)
        self.advanced_settings_button.setText(
            "Hide Advanced" if visible else "Show Advanced"
        )

    def _on_settings_profile_changed(self, index: int) -> None:
        if not self.settings_document or index < 0:
            self.current_rawaccel_snapshot = None
            self._show_current_settings(None)
            return
        self.current_rawaccel_snapshot = select_rawaccel_profile(self.settings_document, index)
        self._show_current_settings(self.current_rawaccel_snapshot)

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
        else:
            error = self.settings_document.get("error") or parse_status or "unknown error"
            self.settings_status_label.setText(f"Could not parse settings.json: {error}")
            self.current_rawaccel_snapshot = self.settings_document
            self._show_current_settings(None)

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

    def _refresh_calibration_labels(self) -> None:
        try:
            cm360 = calculate_cm_per_360(
                self.dpi_spin.value(),
                self.game_sensitivity_spin.value(),
                self.yaw_factor_spin.value(),
            )
            self.cm360_value_label.setText(f"{cm360:.2f} cm/360  (baseline)")
        except ValueError:
            self.cm360_value_label.setText("Invalid input")

        distance_m = self.target_distance_spin.value()
        self.target_distance_value_label.setText(
            f"{distance_m * 100.0:.2f} cm  ·  {distance_m * 1000.0:.2f} mm"
        )

    def _start_trial(self) -> None:
        if not self.recorder.recording:
            QMessageBox.information(
                self, "Start a session first", "Start recording before beginning a distance trial."
            )
            return
        try:
            trial = self.recorder.begin_trial(self.target_distance_spin.value())
        except (RuntimeError, ValueError) as exc:
            QMessageBox.warning(self, "Could not start trial", str(exc))
            return
        self.start_trial_button.setEnabled(False)
        self.end_trial_button.setEnabled(True)
        self.target_distance_spin.setEnabled(False)
        self.trial_status_label.setText(
            f"Trial active  ·  {trial['target_distance_m']:.2f} m  ·  "
            f"{trial['target_distance_cm']:.2f} cm  ·  "
            f"{trial['target_distance_mm']:.2f} mm"
        )

    def _end_trial(self) -> None:
        completed = self.recorder.end_trial()
        if completed is None:
            return
        self.start_trial_button.setEnabled(self.recorder.recording)
        self.end_trial_button.setEnabled(False)
        self.target_distance_spin.setEnabled(True)
        self.trial_status_label.setText(
            f"Last trial  ·  {completed['target_distance_m']:.2f} m  ·  "
            f"{completed['sample_count']:,} samples  ·  "
            f"{completed['path_distance_cm']:.2f} cm mouse path"
        )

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
            f"Saved compact bundle to:\n{destination}\n\nRaw telemetry.jsonl is excluded; synchronized visual frames are included when available.",
        )

    def _refresh_session_controls(self) -> None:
        elapsed = self._last_duration_s
        if self.recorder.recording and self._recording_started_monotonic is not None:
            elapsed = time.monotonic() - self._recording_started_monotonic
        self.session_stats_label.setText(
            f"{self._format_elapsed(elapsed)} elapsed  ·  "
            f"{self.recorder.total_sample_count:,} samples  ·  "
            f"{self.recorder.dropped_samples:,} dropped"
        )
        active_trial = self.recorder.current_trial
        if active_trial is not None:
            self.trial_status_label.setText(
                f"Trial active  ·  {active_trial['target_distance_m']:.2f} m  ·  "
                f"{active_trial['sample_count']:,} samples"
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
        config_snapshot = dict(self.current_rawaccel_snapshot) if self.current_rawaccel_snapshot else None
        app = self.foreground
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
            game_sensitivity=self.game_sensitivity_spin.value(),
            yaw_degrees_per_count=self.yaw_factor_spin.value(),
            cm_per_360_base=calculate_cm_per_360(
                self.dpi_spin.value(),
                self.game_sensitivity_spin.value(),
                self.yaw_factor_spin.value(),
            ),
            visual_capture={
                "enabled": self.capture_frames_checkbox.isChecked(),
                "fps": int(self.capture_fps_combo.currentText().split()[0]),
                "monitor": "primary",
                "max_width": 1280,
                "jpeg_quality": 62,
                "note": "Opt-in screen frames; no game-memory access.",
            },
        )
        try:
            session_dir = self.recorder.start(metadata)
        except Exception as exc:
            QMessageBox.critical(self, "Could not start recording", str(exc))
            return
        self.last_session_dir = session_dir
        self.settings_store.setValue("session/last_directory", str(session_dir))
        self.open_session_button.setEnabled(True)
        self.export_bundle_button.setEnabled(False)
        self.start_trial_button.setEnabled(True)
        self.end_trial_button.setEnabled(False)
        self.target_distance_spin.setEnabled(True)
        self.capture_frames_checkbox.setEnabled(False)
        self.capture_fps_combo.setEnabled(False)
        if self.capture_frames_checkbox.isChecked():
            try:
                self.screen_recorder.start(
                    session_dir,
                    session_started_ns=self.recorder.started_ns,
                    fps=int(self.capture_fps_combo.currentText().split()[0]),
                )
            except Exception as exc:
                QMessageBox.warning(
                    self,
                    "Visual capture unavailable",
                    f"Mouse recording is active, but visual capture could not start:\n{exc}",
                )
        self._recording_started_monotonic = time.monotonic()
        self._last_duration_s = 0.0
        self.record_button.setEnabled(False)
        self.stop_button.setEnabled(True)
        self.session_label.setText(f"Recording: {session_dir.name}")
        self._refresh_session_controls()
        self.overlay.update_metrics(True, app.name, 0.0, 0.0, None, 0.0)
        self._toggle_overlay(force_show=True)

    def _stop_recording(self) -> None:
        if self.recorder.current_trial is not None:
            self._end_trial()
        self.screen_recorder.stop()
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
        self.start_trial_button.setEnabled(False)
        self.end_trial_button.setEnabled(False)
        self.target_distance_spin.setEnabled(True)
        self.capture_frames_checkbox.setEnabled(True)
        self.capture_fps_combo.setEnabled(True)
        self.export_bundle_button.setEnabled(session_dir is not None and session_dir.is_dir())
        self.session_label.setText(
            f"Saved: {session_dir.name}" if session_dir else "No active session"
        )
        self._refresh_session_controls()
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
        samples = self.recorder.snapshot()
        if samples:
            sample = samples[-1]
            self.speed_value.setText(f"{sample.speed_counts_ms:.2f}")
            self.accel_value.setText(f"{sample.acceleration_counts_ms2:.2f}")
            self.jerk_value.setText(f"{sample.jerk_counts_ms3:.2f}")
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
                current.speed_counts_ms if current else 0.0,
                current.acceleration_counts_ms2 if current else 0.0,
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
        speed = np.asarray([s.speed_counts_ms for s in recent], dtype=float)
        acceleration = np.asarray([s.acceleration_counts_ms2 for s in recent], dtype=float)
        dx = np.asarray([s.dx for s in recent], dtype=float)
        dy = np.asarray([s.dy for s in recent], dtype=float)
        self.speed_curve.setData(t, speed)
        self.accel_curve.setData(t, acceleration)
        self.dx_curve.setData(t, dx)
        self.dy_curve.setData(t, dy)
        if len(speed) > 1:
            max_speed = max(float(np.max(speed)), 0.1)
            counts, edges = np.histogram(speed, bins=32, range=(0, max_speed))
            bin_centers = (edges[:-1] + edges[1:]) / 2.0
            self.hist_curve.setData(bin_centers, counts)

    def closeEvent(self, event) -> None:  # noqa: N802 - Qt API name
        self.screen_recorder.stop()
        if self.recorder.recording:
            self.recorder.stop()
        self.raw_filter.unregister()
        self.overlay.close()
        super().closeEvent(event)
