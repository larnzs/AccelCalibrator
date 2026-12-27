from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtGui import QGuiApplication
from PySide6.QtWidgets import (
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QLabel,
    QVBoxLayout,
    QWidget,
)


class TelemetryOverlay(QWidget):
    """Configurable, click-through HUD for live mouse telemetry."""

    _MODE_SIZES = {
        "compact": (258, 8, 7, 5, 5, 12, 7),
        "normal": (312, 13, 11, 8, 7, 14, 8),
        "detailed": (380, 16, 14, 10, 10, 17, 9),
    }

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
        self.setWindowTitle("AccelCalibrator Telemetry")
        self.setObjectName("overlayRoot")

        self._mode = "normal"
        self._opacity = 92
        self._position = "top_right"

        root_layout = QVBoxLayout(self)
        root_layout.setContentsMargins(0, 0, 0, 0)
        root_layout.setSpacing(0)

        self.panel = QWidget(self)
        self.panel.setObjectName("overlayPanel")
        root_layout.addWidget(self.panel)
        self.panel_layout = QVBoxLayout(self.panel)

        header = QHBoxLayout()
        self.accent_label = QLabel("●")
        self.accent_label.setObjectName("accentDot")
        brand = QLabel("ACCEL CALIBRATOR")
        brand.setObjectName("brand")
        self.status_label = QLabel("STANDBY")
        self.status_label.setObjectName("status")
        self.status_label.setAlignment(Qt.AlignmentFlag.AlignCenter)
        header.addWidget(self.accent_label)
        header.addWidget(brand)
        header.addStretch(1)
        header.addWidget(self.status_label)
        self.panel_layout.addLayout(header)

        self.game_label = QLabel("Application  ·  —")
        self.game_label.setObjectName("application")
        self.panel_layout.addWidget(self.game_label)

        separator = QFrame()
        separator.setFrameShape(QFrame.Shape.HLine)
        separator.setObjectName("separator")
        self.panel_layout.addWidget(separator)

        self.metrics_layout = QGridLayout()
        self.speed_label = self._metric_tile(
            self.metrics_layout, 0, 0, "VELOCITY", "0.00", "counts / ms"
        )
        self.accel_label = self._metric_tile(
            self.metrics_layout, 0, 1, "ACCELERATION", "0.00", "counts / ms²"
        )
        self.direction_label = self._metric_tile(
            self.metrics_layout, 1, 0, "DIRECTION SHIFT", "—", "degrees"
        )
        self.elapsed_label = self._metric_tile(
            self.metrics_layout, 1, 1, "SESSION TIME", "00:00", "elapsed"
        )
        self.panel_layout.addLayout(self.metrics_layout)

        footer = QHBoxLayout()
        footer_label = QLabel("RAW INPUT  /  MOUSE TELEMETRY")
        footer_label.setObjectName("footer")
        footer.addWidget(footer_label)
        footer.addStretch(1)
        self.panel_layout.addLayout(footer)

        self.panel.setStyleSheet(
            """
            QWidget#overlayPanel {
                background: rgba(13, 17, 23, 242);
                border: 1px solid rgba(148, 163, 184, 105);
                border-radius: 12px;
                color: #e6edf3;
                font-family: Segoe UI;
            }
            QLabel { border: none; background: transparent; }
            QLabel#accentDot { color: #f97316; font-size: 10pt; }
            QLabel#brand {
                color: #f0f6fc; font-size: 8pt; font-weight: 800;
                letter-spacing: 1px;
            }
            QLabel#status {
                color: #9ca3af; background: rgba(148, 163, 184, 22);
                border: 1px solid rgba(148, 163, 184, 65);
                border-radius: 7px; padding: 3px 7px;
                font-size: 7pt; font-weight: 800; letter-spacing: 0.6px;
            }
            QLabel#application { color: #9da7b3; font-size: 8pt; }
            QFrame#separator { color: rgba(148, 163, 184, 55); max-height: 1px; }
            QWidget#metricTile {
                background: rgba(31, 41, 55, 150);
                border: 1px solid rgba(148, 163, 184, 42);
                border-radius: 8px;
            }
            QLabel#metricCaption {
                color: #8b949e; font-size: 6.5pt; font-weight: 800;
                letter-spacing: 0.6px;
            }
            QLabel#metricValue { color: #f0f6fc; font-size: 14pt; font-weight: 750; }
            QLabel#metricUnit { color: #8b949e; font-size: 6.5pt; }
            QLabel#footer {
                color: #6e7781; font-size: 6pt; font-weight: 700;
                letter-spacing: 0.5px;
            }
            """
        )
        self._base_panel_stylesheet = self.panel.styleSheet()
        self.apply_preferences()
        self.hide()

    @staticmethod
    def _metric_tile(
        grid: QGridLayout,
        row: int,
        column: int,
        caption: str,
        value: str,
        unit: str,
    ) -> QLabel:
        tile = QWidget()
        tile.setObjectName("metricTile")
        layout = QVBoxLayout(tile)
        layout.setContentsMargins(9, 7, 9, 7)
        layout.setSpacing(1)

        caption_label = QLabel(caption)
        caption_label.setObjectName("metricCaption")
        value_label = QLabel(value)
        value_label.setObjectName("metricValue")
        unit_label = QLabel(unit)
        unit_label.setObjectName("metricUnit")

        layout.addWidget(caption_label)
        layout.addWidget(value_label)
        layout.addWidget(unit_label)
        grid.addWidget(tile, row, column)
        return value_label

    def apply_preferences(
        self,
        mode: str | None = None,
        opacity: int | None = None,
        position: str | None = None,
    ) -> None:
        if mode in self._MODE_SIZES:
            self._mode = mode
        if opacity is not None:
            self._opacity = max(55, min(100, int(opacity)))
        if position in {"top_left", "top_right", "bottom_left", "bottom_right"}:
            self._position = position

        width, horizontal, vertical, spacing, grid_spacing, value_font, app_font = (
            self._MODE_SIZES[self._mode]
        )
        self.setFixedWidth(width)
        self.panel_layout.setContentsMargins(horizontal, vertical, horizontal, vertical)
        self.panel_layout.setSpacing(spacing)
        self.metrics_layout.setContentsMargins(0, 0, 0, 0)
        self.metrics_layout.setHorizontalSpacing(grid_spacing)
        self.metrics_layout.setVerticalSpacing(grid_spacing)
        self.game_label.setMaximumWidth(width - (horizontal * 2) - 6)
        self.setWindowOpacity(self._opacity / 100.0)
        self.panel.setStyleSheet(
            self._base_panel_stylesheet
            + f"\nQLabel#metricValue {{ font-size: {value_font}pt; }}"
            + f"\nQLabel#application {{ font-size: {app_font}pt; }}"
        )
        self.move_to_position()

    def update_metrics(
        self,
        recording: bool,
        app_name: str | None,
        speed: float,
        acceleration: float,
        direction_change: float | None,
        elapsed_s: float,
    ) -> None:
        self.status_label.setText("RECORDING" if recording else "STANDBY")
        if recording:
            self.status_label.setStyleSheet(
                "color: #fb7185; background: rgba(190, 24, 93, 35); "
                "border: 1px solid rgba(251, 113, 133, 100); "
                "border-radius: 7px; padding: 3px 7px; "
                "font-size: 7pt; font-weight: 800;"
            )
        else:
            self.status_label.setStyleSheet(
                "color: #34d399; background: rgba(16, 185, 129, 22); "
                "border: 1px solid rgba(52, 211, 153, 85); "
                "border-radius: 7px; padding: 3px 7px; "
                "font-size: 7pt; font-weight: 800;"
            )

        self.game_label.setText(f"Application  ·  {app_name or 'Unknown'}")
        self.speed_label.setText(f"{speed:.2f}")
        self.accel_label.setText(f"{acceleration:.2f}")
        self.direction_label.setText(
            "—" if direction_change is None else f"{direction_change:.1f}"
        )
        minutes, seconds = divmod(int(elapsed_s), 60)
        self.elapsed_label.setText(f"{minutes:02d}:{seconds:02d}")

    def move_to_position(self) -> None:
        screen = self.screen() or QGuiApplication.primaryScreen()
        if screen is None:
            return
        area = screen.availableGeometry()
        margin = 20
        x = area.left() + margin if self._position.endswith("left") else area.right() - self.width() - margin
        y = area.top() + margin if self._position.startswith("top") else area.bottom() - self.height() - margin
        self.move(x, y)

    def move_to_top_right(self) -> None:
        self._position = "top_right"
        self.move_to_position()
