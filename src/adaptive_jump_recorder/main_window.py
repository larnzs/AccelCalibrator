from __future__ import annotations

import os
import sys
import uuid
from collections import deque
from datetime import datetime, timezone
from pathlib import Path

import numpy as np
import pyqtgraph as pg
from PySide6.QtCore import QTimer, Qt
from PySide6.QtWidgets import (
    QComboBox,
    QFileDialog,
    QGridLayout,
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
from .system_probe import SystemProbe, summarize_rawaccel_settings
from .telemetry import SessionMetadata, SessionRecorder
from .windows_capture import IS_WINDOWS, RawMouseInputFilter


APP_ROOT = Path(__file__).resolve().parents[2]
SESSIONS_ROOT = APP_ROOT / "data" / "sessions"


class MainWindow(QMainWindow):
    def __init__(self) -> None:
        super().__init__()
        self.setWindowTitle(f"Adaptive Jump Recorder v{__version__}")
        self.resize(1360, 900)
        self.setMinimumSize(1000, 700)

        self.probe = SystemProbe()
        self.recorder = SessionRecorder(SESSIONS_ROOT)
        self.overlay = TelemetryOverlay()
        self.raw_filter = RawMouseInputFilter(self._on_raw_mouse_motion)
        self.settings_path: str | None = None
        self.foreground = self.probe.foreground_application()
        self.latest_sample = None
        self.latest_sample_time = 0.0
        self.graph_window_s = 12.0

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

    def _build_ui(self) -> None:
        pg.setConfigOptions(antialias=True, background="#0d1117", foreground="#d7dee8")

        root = QWidget()
        main_layout = QVBoxLayout(root)
        main_layout.setContentsMargins(18, 16, 18, 16)
        main_layout.setSpacing(12)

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
        info_grid.setHorizontalSpacing(12)
        info_grid.setVerticalSpacing(8)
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
        self.config_path_edit.setPlaceholderText("Optional: select Raw Accel settings.json snapshot")
        self.config_path_edit.setReadOnly(True)
        browse_button = QPushButton("Browse settings.json")
        browse_button.clicked.connect(self._browse_settings)
        info_grid.addWidget(self.config_path_edit, 2, 0, 1, 3)
        info_grid.addWidget(browse_button, 2, 3)
        main_layout.addLayout(info_grid)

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
        self.session_label = QLabel("No active session")
        self.session_label.setObjectName("muted")
        controls.addWidget(self.record_button)
        controls.addWidget(self.stop_button)
        controls.addWidget(self.overlay_button)
        controls.addStretch(1)
        controls.addWidget(self.session_label)
        main_layout.addLayout(controls)

        stats = QGridLayout()
        self.speed_value = self._stat_card(stats, 0, "VELOCITY", "0.00", "counts/ms")
        self.accel_value = self._stat_card(stats, 1, "ACCELERATION", "0.00", "counts/ms²")
        self.jerk_value = self._stat_card(stats, 2, "JERK", "0.00", "counts/ms³")
        self.samples_value = self._stat_card(stats, 3, "SAMPLES", "0", "recorded packets")
        main_layout.addLayout(stats)

        chart_grid = QGridLayout()
        chart_grid.setSpacing(10)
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
        main_layout.addLayout(chart_grid, stretch=1)

        footer = QLabel(
            "Capture scope: relative mouse movement only. No keyboard, button clicks, screenshots, or game-memory access."
        )
        footer.setObjectName("muted")
        main_layout.addWidget(footer)

        self.setCentralWidget(root)
        self.setStyleSheet("""
            QMainWindow, QWidget { background: #0d1117; color: #e6edf3; font-family: Segoe UI; font-size: 10pt; }
            QLabel#brand { font-size: 16pt; font-weight: 800; letter-spacing: 1px; color: #f0f6fc; padding: 5px 0; }
            QLabel#badge { border: 1px solid #30363d; border-radius: 8px; padding: 6px 9px; color: #9da7b3; }
            QLabel#info { font-size: 12pt; font-weight: 650; color: #e6edf3; }
            QLabel#muted { color: #8b949e; }
            QPushButton { background: #21262d; border: 1px solid #30363d; border-radius: 8px; padding: 9px 13px; font-weight: 650; }
            QPushButton:hover { background: #30363d; }
            QPushButton:disabled { color: #6e7681; background: #161b22; }
            QPushButton#record { background: #7f1d1d; border-color: #b91c1c; color: white; min-width: 130px; }
            QPushButton#record:hover { background: #991b1b; }
            QPushButton#stop { background: #263341; color: #e6edf3; min-width: 100px; }
            QSpinBox, QComboBox, QLineEdit { background: #161b22; border: 1px solid #30363d; border-radius: 6px; padding: 6px; }
        """)

    def _stat_card(self, grid: QGridLayout, column: int, title: str, value: str, unit: str) -> QLabel:
        card = QWidget()
        layout = QVBoxLayout(card)
        layout.setContentsMargins(12, 8, 12, 8)
        layout.setSpacing(2)
        title_label = QLabel(title)
        title_label.setStyleSheet("color: #8b949e; font-size: 8pt; font-weight: 700;")
        value_label = QLabel(value)
        value_label.setStyleSheet("font-size: 19pt; font-weight: 750; color: #f0f6fc;")
        unit_label = QLabel(unit)
        unit_label.setStyleSheet("color: #8b949e; font-size: 8pt;")
        layout.addWidget(title_label)
        layout.addWidget(value_label)
        layout.addWidget(unit_label)
        card.setStyleSheet("background: #161b22; border: 1px solid #30363d; border-radius: 10px;")
        grid.addWidget(card, 0, column)
        return value_label

    def _make_plot(self, title: str, y_label: str) -> pg.PlotWidget:
        plot = pg.PlotWidget(title=title)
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

    def _browse_settings(self) -> None:
        path, _ = QFileDialog.getOpenFileName(
            self, "Select Raw Accel settings.json", "", "JSON files (*.json);;All files (*.*)"
        )
        if path:
            self.settings_path = path
            self.config_path_edit.setText(path)

    def _selected_poll_rate(self) -> int | None:
        text = self.poll_combo.currentText()
        if text.startswith("Unknown"):
            return None
        return int(text.split()[0])

    def _start_recording(self) -> None:
        if not IS_WINDOWS:
            QMessageBox.warning(self, "Unsupported platform", "Raw mouse capture currently requires Windows 10/11.")
            return
        raw_status = self.probe.rawaccel_status()
        config_snapshot = summarize_rawaccel_settings(self.settings_path)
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
        )
        try:
            session_dir = self.recorder.start(metadata)
        except Exception as exc:
            QMessageBox.critical(self, "Could not start recording", str(exc))
            return
        self.record_button.setEnabled(False)
        self.stop_button.setEnabled(True)
        self.session_label.setText(f"Recording: {session_dir.name}")
        self.overlay.update_metrics(True, app.name, 0.0, 0.0, None, 0.0)
        self._toggle_overlay(force_show=True)

    def _stop_recording(self) -> None:
        session_dir = self.recorder.stop()
        self.record_button.setEnabled(True)
        self.stop_button.setEnabled(False)
        self.session_label.setText(f"Saved: {session_dir}" if session_dir else "No active session")
        self.overlay.update_metrics(False, self.foreground.name, 0, 0, None, 0)

    def _toggle_overlay(self, force_show: bool = False) -> None:
        if force_show or not self.overlay.isVisible():
            self.overlay.move_to_top_right()
            self.overlay.show()
            self.overlay_button.setText("Hide Overlay")
        else:
            self.overlay.hide()
            self.overlay_button.setText("Show Overlay")

    def _refresh_metrics(self) -> None:
        samples = self.recorder.snapshot()
        if samples:
            sample = samples[-1]
            self.speed_value.setText(f"{sample.speed_counts_ms:.2f}")
            self.accel_value.setText(f"{sample.acceleration_counts_ms2:.2f}")
            self.jerk_value.setText(f"{sample.jerk_counts_ms3:.2f}")
        self.samples_value.setText(str(self.recorder.total_sample_count))

        if self.recorder.recording and samples:
            elapsed = samples[-1].elapsed_s
            current = samples[-1]
            self.overlay.update_metrics(
                True,
                self.foreground.name,
                current.speed_counts_ms,
                current.acceleration_counts_ms2,
                current.direction_change_deg,
                elapsed,
            )

    def _refresh_graphs(self) -> None:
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
        if self.recorder.recording:
            self.recorder.stop()
        self.raw_filter.unregister()
        self.overlay.close()
        super().closeEvent(event)
