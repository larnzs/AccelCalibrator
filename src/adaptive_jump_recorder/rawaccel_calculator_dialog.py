from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QCheckBox,
    QDialog,
    QDialogButtonBox,
    QDoubleSpinBox,
    QFormLayout,
    QGridLayout,
    QGroupBox,
    QLabel,
    QVBoxLayout,
)

from .rawaccel_calculator import calculate_y_axis_comparison


class RawAccelCalculatorDialog(QDialog):
    """Small what-if calculator for Raw Accel's vertical Jump curve."""

    def __init__(self, profile: dict, parent=None) -> None:
        super().__init__(parent)
        self.profile = profile
        self.setWindowTitle("AccelCalibrator · Raw Accel Y-Axis Calculator")
        self.resize(980, 650)

        horizontal = profile.get("horizontal") or {}
        vertical = profile.get("vertical") or {}
        if not vertical.get("mode"):
            vertical = dict(horizontal)
        self.vertical_defaults = vertical

        root = QVBoxLayout(self)
        intro = QLabel(
            f"Profile snapshot: {profile.get('profile_name') or '(unnamed)'}  ·  "
            f"Base sensitivity: {float(profile.get('output_dpi') or 0.0) / 1000.0:.3f}×"
        )
        intro.setObjectName("settingValue")
        intro.setWordWrap(True)
        root.addWidget(intro)

        parameters = QGroupBox("VERTICAL INPUT · WHAT-IF PARAMETERS")
        form = QFormLayout(parameters)

        self.input_speed = self._spin(0.0, 1000.0, 60.0, 2, 1.0, " counts/ms")
        self.domain_y = self._spin(
            0.001, 1000.0,
            self._profile_number("domain_xy", "y", 1.0),
            3, 0.1
        )
        self.range_y = self._spin(
            0.0, 1000.0,
            self._profile_number("range_xy", "y", 1.0),
            3, 0.1
        )
        self.yx_ratio = self._spin(
            0.001, 1000.0,
            float(profile.get("yx_output_dpi_ratio") or 1.0),
            3, 0.1
        )
        self.jump_input = self._spin(
            0.001, 10000.0,
            float(vertical.get("jump_input") or horizontal.get("jump_input") or 5.0),
            3, 0.5
        )
        self.jump_output = self._spin(
            0.0, 1000.0,
            float(vertical.get("jump_output") or horizontal.get("jump_output") or 2.0),
            3, 0.1
        )
        self.smooth = self._spin(
            0.0, 1.0, float(vertical.get("smooth") or 0.0), 3, 0.05
        )
        self.gain_mode = QCheckBox("Gain curve (unchecked = Sensitivity curve)")
        self.gain_mode.setChecked(bool(vertical.get("gain_enabled", horizontal.get("gain_enabled", True))))

        form.addRow("Vertical input speed", self.input_speed)
        form.addRow("Y Domain", self.domain_y)
        form.addRow("Y Range", self.range_y)
        form.addRow("Y/X Ratio", self.yx_ratio)
        form.addRow(QLabel("Independent Y Jump curve"), QLabel(""))
        form.addRow("Jump Input", self.jump_input)
        form.addRow("Jump Output", self.jump_output)
        form.addRow("Smooth", self.smooth)
        form.addRow("", self.gain_mode)
        root.addWidget(parameters)

        horizontal_info = QLabel(
            "Whole mode uses the horizontal/X acceleration curve for its shared speed. "
            f"Loaded X curve: {horizontal.get('mode', 'unknown')} / "
            f"{'Gain' if horizontal.get('gain_enabled') else 'Sensitivity'} · "
            f"Jump {horizontal.get('jump_input', '—')} → {horizontal.get('jump_output', '—')} · "
            f"Smooth {horizontal.get('smooth', '—')}. "
            "Edit the Y values above to model a separate vertical curve in By Component mode."
        )
        horizontal_info.setWordWrap(True)
        horizontal_info.setObjectName("muted")
        root.addWidget(horizontal_info)

        results_group = QGroupBox("VERTICAL OUTPUT COMPARISON")
        results = QGridLayout(results_group)
        results.setHorizontalSpacing(12)
        results.setVerticalSpacing(7)
        headers = (
            "Scenario",
            "Curve × Range",
            "Sensitivity at speed",
            "High-speed plateau",
            "Output Y speed",
        )
        for column, header in enumerate(headers):
            label = QLabel(header)
            label.setObjectName("settingCaption")
            results.addWidget(label, 0, column)

        self.result_labels: dict[str, tuple[QLabel, QLabel, QLabel, QLabel]] = {}
        rows = (
            ("x_reference", "X reference"),
            ("current", "Current selected profile"),
            ("whole_range_y", "Whole · Range Y only (Y/X = 1)"),
            ("whole_yx_ratio", "Whole · Y/X Ratio only (Range Y = 1)"),
            ("by_component_y", "By Component · separate Y curve (Y/X = 1)"),
        )
        for row_index, (key, title) in enumerate(rows, start=1):
            title_label = QLabel(title)
            title_label.setWordWrap(True)
            curve_label = QLabel("—")
            sensitivity_label = QLabel("—")
            plateau_label = QLabel("—")
            output_label = QLabel("—")
            for label in (curve_label, sensitivity_label, plateau_label, output_label):
                label.setTextInteractionFlags(Qt.TextInteractionFlag.TextSelectableByMouse)
            results.addWidget(title_label, row_index, 0)
            results.addWidget(curve_label, row_index, 1)
            results.addWidget(sensitivity_label, row_index, 2)
            results.addWidget(plateau_label, row_index, 3)
            results.addWidget(output_label, row_index, 4)
            self.result_labels[key] = (
                curve_label, sensitivity_label, plateau_label, output_label
            )
        root.addWidget(results_group)

        self.formula_note = QLabel(
            "Key difference: Range applies 1 + (curve − 1) × Range. "
            "Y/X Ratio is applied after the acceleration calculation, multiplying the complete Y output."
        )
        self.formula_note.setWordWrap(True)
        self.formula_note.setObjectName("sessionStats")
        root.addWidget(self.formula_note)

        self.limitations_label = QLabel(
            "Exact for the Raw Accel Jump curve and pure vertical movement. "
            "It does not simulate time smoothing, rotation, angle snapping, input-speed caps, "
            "or device-specific DPI normalization. The selected settings.json profile is a file snapshot, "
            "not proof that this profile is assigned to the physical mouse."
        )
        self.limitations_label.setWordWrap(True)
        self.limitations_label.setObjectName("muted")
        root.addWidget(self.limitations_label)

        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Close)
        buttons.rejected.connect(self.reject)
        buttons.accepted.connect(self.accept)
        root.addWidget(buttons)

        for control in (
            self.input_speed, self.domain_y, self.range_y, self.yx_ratio,
            self.jump_input, self.jump_output, self.smooth
        ):
            control.valueChanged.connect(self._refresh_results)
        self.gain_mode.toggled.connect(self._refresh_results)
        self._refresh_results()

    @staticmethod
    def _spin(
        minimum: float,
        maximum: float,
        value: float,
        decimals: int,
        step: float,
        suffix: str = "",
    ) -> QDoubleSpinBox:
        control = QDoubleSpinBox()
        control.setRange(minimum, maximum)
        control.setDecimals(decimals)
        control.setSingleStep(step)
        control.setValue(min(maximum, max(minimum, value)))
        control.setSuffix(suffix)
        return control

    def _profile_number(self, section: str, key: str, default: float) -> float:
        values = self.profile.get(section) or {}
        try:
            return float(values.get(key, default))
        except (TypeError, ValueError):
            return default

    def _refresh_results(self, *_args) -> None:
        horizontal = self.profile.get("horizontal") or {}
        vertical_curve = {
            "mode": "jump",
            "gain_enabled": self.gain_mode.isChecked(),
            "jump_input": self.jump_input.value(),
            "jump_output": self.jump_output.value(),
            "smooth": self.smooth.value(),
        }
        try:
            comparison = calculate_y_axis_comparison(
                self.profile,
                self.input_speed.value(),
                domain_y=self.domain_y.value(),
                range_y=self.range_y.value(),
                yx_ratio=self.yx_ratio.value(),
                vertical_curve_override=vertical_curve,
            )
        except (ValueError, TypeError, OverflowError) as exc:
            self.formula_note.setText(f"Cannot calculate this profile: {exc}")
            for labels in self.result_labels.values():
                for label in labels:
                    label.setText("—")
            return

        self.formula_note.setText(
            "Range applies 1 + (curve − 1) × Range. "
            "Y/X Ratio multiplies the complete post-acceleration Y result. "
            f"Current profile mode: {comparison['current_mode']}. "
            "High-speed plateau is the asymptotic sensitivity once the Jump curve reaches its output."
        )
        for key, labels in self.result_labels.items():
            row = comparison[key]
            labels[0].setText(f"{row['range_adjusted_multiplier']:.3f}×")
            labels[1].setText(f"{row['final_sensitivity']:.3f}×")
            labels[2].setText(f"{row['plateau_sensitivity']:.3f}×")
            labels[3].setText(f"{row['output_velocity']:.2f} counts/ms")
