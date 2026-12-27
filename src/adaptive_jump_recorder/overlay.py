from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QGuiApplication
from PySide6.QtWidgets import QLabel, QVBoxLayout, QWidget


class TelemetryOverlay(QWidget):
    def __init__(self) -> None:
        flags = (
            Qt.WindowType.Tool
            | Qt.WindowType.FramelessWindowHint
            | Qt.WindowType.WindowStaysOnTopHint
            | Qt.WindowType.WindowTransparentForInput
        )
        super().__init__(None, flags)
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setWindowTitle("Adaptive Jump Telemetry")
        self.setFixedWidth(270)

        self.status_label = QLabel("● IDLE")
        self.game_label = QLabel("Application: —")
        self.speed_label = QLabel("Velocity: 0.00 counts/ms")
        self.accel_label = QLabel("Acceleration: 0.00 counts/ms²")
        self.direction_label = QLabel("Direction change: —")
        self.elapsed_label = QLabel("Session: 00:00")

        layout = QVBoxLayout(self)
        layout.setContentsMargins(14, 12, 14, 12)
        layout.setSpacing(5)
        for label in (
            self.status_label,
            self.game_label,
            self.speed_label,
            self.accel_label,
            self.direction_label,
            self.elapsed_label,
        ):
            label.setWordWrap(True)
            layout.addWidget(label)

        self.setStyleSheet("""
            QWidget {
                background: rgba(15, 18, 24, 225);
                color: #E8EDF4;
                border: 1px solid rgba(148, 163, 184, 110);
                border-radius: 12px;
                font-family: Segoe UI;
                font-size: 11pt;
            }
            QLabel { border: none; background: transparent; }
        """)
        self.hide()

    def update_metrics(
        self,
        recording: bool,
        app_name: str | None,
        speed: float,
        acceleration: float,
        direction_change: float | None,
        elapsed_s: float,
    ) -> None:
        self.status_label.setText("● RECORDING" if recording else "● READY")
        self.status_label.setStyleSheet("color: #fb7185; font-weight: 700;" if recording else "color: #34d399;")
        self.game_label.setText(f"Application: {app_name or 'Unknown'}")
        self.speed_label.setText(f"Velocity: {speed:.2f} counts/ms")
        self.accel_label.setText(f"Acceleration: {acceleration:.2f} counts/ms²")
        direction_text = "—" if direction_change is None else f"{direction_change:.1f}°"
        self.direction_label.setText(f"Direction change: {direction_text}")
        minutes, seconds = divmod(int(elapsed_s), 60)
        self.elapsed_label.setText(f"Session: {minutes:02d}:{seconds:02d}")

    def move_to_top_right(self) -> None:
        screen = self.screen() or QGuiApplication.primaryScreen()
        if screen is None:
            return
        area = screen.availableGeometry()
        self.move(area.right() - self.width() - 24, area.top() + 40)
