from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QDoubleSpinBox,
    QFormLayout,
    QPushButton,
    QGridLayout,
    QGroupBox,
    QLabel,
    QTabWidget,
    QTextBrowser,
    QVBoxLayout,
    QWidget,
)

from .rawaccel_calculator import (
    calculate_axis_comparison,
    calculate_synchronous_limits,
    calculate_xy_response,
    solve_synchronous_motivity_for_minimum,
    synchronous_effective_multiplier,
    solve_synchronous_parameters_for_limits,
)


class RawAccelCalculatorDialog(QDialog):
    """Interactive Raw Accel X/Y and Synchronous calculators with in-app guides."""

    def __init__(self, profile: dict, parent=None) -> None:
        super().__init__(parent)
        self.profile = profile
        self.setWindowTitle("AccelCalibrator · Raw Accel Curve Calculator & Guide")
        self.resize(1120, 900)
        self.setMinimumSize(900, 720)

        self.horizontal = dict(profile.get("horizontal") or {})
        self.vertical = dict(profile.get("vertical") or {})
        if not self.vertical.get("mode"):
            self.vertical = dict(self.horizontal)

        root = QVBoxLayout(self)
        self.tabs = QTabWidget()
        root.addWidget(self.tabs, 1)

        self.calculator_tab = QWidget()
        self._build_calculator_tab()
        self.tabs.addTab(self.calculator_tab, "X/Y Calculator")

        self.synchronous_tab = QWidget()
        self._build_synchronous_tab()
        self.tabs.addTab(self.synchronous_tab, "Synchronous Min/Max")

        self.xy_guide = QTextBrowser()
        self.xy_guide.setOpenExternalLinks(True)
        self.xy_guide.setHtml(self._xy_guide_html())
        self.tabs.addTab(self.xy_guide, "How X / Y Works")

        self.anisotropy_guide = QTextBrowser()
        self.anisotropy_guide.setOpenExternalLinks(True)
        self.anisotropy_guide.setHtml(self._anisotropy_guide_html())
        self.tabs.addTab(self.anisotropy_guide, "Anisotropy Guide")

        self.limitations_guide = QTextBrowser()
        self.limitations_guide.setOpenExternalLinks(True)
        self.limitations_guide.setHtml(self._limitations_guide_html())
        self.tabs.addTab(self.limitations_guide, "Formulas & Limits")

        buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Close)
        buttons.rejected.connect(self.reject)
        root.addWidget(buttons)

        self._refresh_results()

    @staticmethod
    def _value(axis: dict, key: str, default: float) -> float:
        try:
            value = axis.get(key)
            return default if value is None else float(value)
        except (TypeError, ValueError):
            return default

    @staticmethod
    def _spin(
        minimum: float,
        maximum: float,
        value: float,
        decimals: int = 3,
        step: float = 0.1,
        suffix: str = "",
    ) -> QDoubleSpinBox:
        control = QDoubleSpinBox()
        control.setRange(minimum, maximum)
        control.setDecimals(decimals)
        control.setSingleStep(step)
        control.setValue(min(maximum, max(minimum, value)))
        control.setSuffix(suffix)
        return control

    def _build_calculator_tab(self) -> None:
        layout = QVBoxLayout(self.calculator_tab)
        layout.setContentsMargins(10, 10, 10, 10)
        layout.setSpacing(8)

        base_sens = self._value(self.profile, "output_dpi", 1000.0) / 1000.0
        self.profile_header = QLabel(
            f"<b>Profile snapshot:</b> {self.profile.get('profile_name') or '(unnamed)'}"
            f" &nbsp; | &nbsp; <b>Output DPI:</b> {self._value(self.profile, 'output_dpi', 1000.0):g}"
            f" &nbsp; | &nbsp; <b>Base multiplier:</b> {base_sens:.3f}×"
        )
        self.profile_header.setWordWrap(True)
        self.profile_header.setObjectName("settingValue")
        layout.addWidget(self.profile_header)

        mode_group = QGroupBox("APPLICATION MODE & INPUT")
        mode_grid = QGridLayout(mode_group)
        self.mode_combo = QComboBox()
        self.mode_combo.addItem("Follow selected settings.json profile", "profile")
        self.mode_combo.addItem("Whole · one shared X acceleration curve", "whole")
        self.mode_combo.addItem("By Component · independent X and Y curves", "by_component")
        self.mode_combo.setCurrentIndex(0)

        combined = bool((self.profile.get("input_speed") or {}).get("combined", True))
        current_mode = "profile"
        self.mode_hint = QLabel(
            "The calculator follows the selected profile by default. "
            f"Detected file setting: {'Whole' if combined else 'By Component'}."
        )
        self.mode_hint.setWordWrap(True)
        self.mode_hint.setObjectName("muted")

        self.axis_test_speed = self._spin(0.0, 1000.0, 60.0, 2, 1.0, " counts/ms")
        self.vector_x = self._spin(-1000.0, 1000.0, 30.0, 2, 1.0, " counts/ms")
        self.vector_y = self._spin(-1000.0, 1000.0, 40.0, 2, 1.0, " counts/ms")

        mode_grid.addWidget(QLabel("Application mode"), 0, 0)
        mode_grid.addWidget(self.mode_combo, 0, 1, 1, 3)
        mode_grid.addWidget(self.mode_hint, 1, 0, 1, 4)
        mode_grid.addWidget(QLabel("Pure X/Y test speed"), 2, 0)
        mode_grid.addWidget(self.axis_test_speed, 2, 1)
        mode_grid.addWidget(QLabel("Vector input X"), 2, 2)
        mode_grid.addWidget(self.vector_x, 2, 3)
        mode_grid.addWidget(QLabel("Vector input Y"), 3, 2)
        mode_grid.addWidget(self.vector_y, 3, 3)
        layout.addWidget(mode_group)

        curves_group = QGroupBox("INDEPENDENT JUMP CURVES · WHAT-IF EDITORS")
        curves_grid = QGridLayout(curves_group)
        curves_grid.addWidget(QLabel("<b>X / Horizontal curve</b>"), 0, 0)
        curves_grid.addWidget(QLabel("<b>Y / Vertical curve</b>"), 0, 1)
        self.x_jump_input = self._spin(
            0.001, 10000.0, self._value(self.horizontal, "jump_input", 5.0), 3, 0.5
        )
        self.x_jump_output = self._spin(
            0.0, 1000.0, self._value(self.horizontal, "jump_output", 2.0), 3, 0.1
        )
        self.x_smooth = self._spin(
            0.0, 1.0, self._value(self.horizontal, "smooth", 0.0), 3, 0.05
        )
        self.x_gain = QCheckBox("Gain curve (off = Sensitivity curve)")
        self.x_gain.setChecked(bool(self.horizontal.get("gain_enabled", True)))
        self.y_jump_input = self._spin(
            0.001, 10000.0, self._value(self.vertical, "jump_input", self._value(self.horizontal, "jump_input", 5.0)), 3, 0.5
        )
        self.y_jump_output = self._spin(
            0.0, 1000.0, self._value(self.vertical, "jump_output", self._value(self.horizontal, "jump_output", 2.0)), 3, 0.1
        )
        self.y_smooth = self._spin(
            0.0, 1.0, self._value(self.vertical, "smooth", self._value(self.horizontal, "smooth", 0.0)), 3, 0.05
        )
        self.y_gain = QCheckBox("Gain curve (off = Sensitivity curve)")
        self.y_gain.setChecked(bool(self.vertical.get("gain_enabled", self.horizontal.get("gain_enabled", True))))

        x_form = QFormLayout()
        x_form.addRow("Jump Input", self.x_jump_input)
        x_form.addRow("Jump Output", self.x_jump_output)
        x_form.addRow("Smooth", self.x_smooth)
        x_form.addRow("", self.x_gain)
        y_form = QFormLayout()
        y_form.addRow("Jump Input", self.y_jump_input)
        y_form.addRow("Jump Output", self.y_jump_output)
        y_form.addRow("Smooth", self.y_smooth)
        y_form.addRow("", self.y_gain)
        curves_grid.addLayout(x_form, 1, 0)
        curves_grid.addLayout(y_form, 1, 1)
        self.curve_mode_note = QLabel(
            "In Whole mode the Y editor is intentionally ignored: the X curve is shared by the vector. "
            "In By Component mode each axis uses its own curve. The X/Y lock in Raw Accel's main window "
            "must be off when editing separate live profiles."
        )
        self.curve_mode_note.setWordWrap(True)
        self.curve_mode_note.setObjectName("muted")
        curves_grid.addWidget(self.curve_mode_note, 2, 0, 1, 2)
        layout.addWidget(curves_group)

        anisotropy_group = QGroupBox("ANISOTROPY & OUTPUT SCALING")
        anisotropy_grid = QGridLayout(anisotropy_group)
        self.domain_x = self._spin(0.001, 1000.0, self._profile_number("domain_xy", "x", 1.0), 3, 0.1)
        self.domain_y = self._spin(0.001, 1000.0, self._profile_number("domain_xy", "y", 1.0), 3, 0.1)
        self.range_x = self._spin(0.0, 1000.0, self._profile_number("range_xy", "x", 1.0), 3, 0.1)
        self.range_y = self._spin(0.0, 1000.0, self._profile_number("range_xy", "y", 1.0), 3, 0.1)
        self.lp_norm = self._spin(0.001, 128.0, self._profile_number("input_speed", "lp_norm", 2.0), 3, 0.25)
        self.yx_ratio = self._spin(0.001, 1000.0, self._value(self.profile, "yx_output_dpi_ratio", 1.0), 3, 0.1)
        anisotropy_grid.addWidget(QLabel("Domain X"), 0, 0)
        anisotropy_grid.addWidget(self.domain_x, 0, 1)
        anisotropy_grid.addWidget(QLabel("Domain Y"), 0, 2)
        anisotropy_grid.addWidget(self.domain_y, 0, 3)
        anisotropy_grid.addWidget(QLabel("Range X"), 1, 0)
        anisotropy_grid.addWidget(self.range_x, 1, 1)
        anisotropy_grid.addWidget(QLabel("Range Y"), 1, 2)
        anisotropy_grid.addWidget(self.range_y, 1, 3)
        anisotropy_grid.addWidget(QLabel("Lp Norm (Whole only)"), 2, 0)
        anisotropy_grid.addWidget(self.lp_norm, 2, 1)
        anisotropy_grid.addWidget(QLabel("Y/X Ratio (post-acceleration)"), 2, 2)
        anisotropy_grid.addWidget(self.yx_ratio, 2, 3)
        self.anisotropy_hint = QLabel(
            "Domain moves the curve's effective speed threshold. Range changes only the acceleration "
            "delta around 1. Y/X Ratio is a separate multiplier applied to the complete Y result."
        )
        self.anisotropy_hint.setWordWrap(True)
        self.anisotropy_hint.setObjectName("muted")
        anisotropy_grid.addWidget(self.anisotropy_hint, 3, 0, 1, 4)
        layout.addWidget(anisotropy_group)

        results_group = QGroupBox("OUTPUT COMPARISON")
        results = QGridLayout(results_group)
        results.setHorizontalSpacing(8)
        results.setVerticalSpacing(5)
        headers = (
            "Scenario",
            "Curve speed",
            "Curve × Range",
            "Final sensitivity",
            "Output velocity",
            "High-speed plateau",
        )
        for column, header in enumerate(headers):
            label = QLabel(f"<b>{header}</b>")
            label.setObjectName("settingCaption")
            results.addWidget(label, 0, column)
        self.result_labels: dict[str, tuple[QLabel, QLabel, QLabel, QLabel, QLabel]] = {}
        row_specs = (
            ("pure_x", "Pure horizontal X at test speed"),
            ("pure_y", "Pure vertical Y at test speed"),
            ("vector_x", "Current vector · X output"),
            ("vector_y", "Current vector · Y output"),
        )
        for row_index, (key, title) in enumerate(row_specs, start=1):
            title_label = QLabel(title)
            title_label.setWordWrap(True)
            values = tuple(QLabel("—") for _ in range(5))
            for value_label in values:
                value_label.setTextInteractionFlags(Qt.TextInteractionFlag.TextSelectableByMouse)
            results.addWidget(title_label, row_index, 0)
            for column, value_label in enumerate(values, start=1):
                results.addWidget(value_label, row_index, column)
            self.result_labels[key] = values
        self.vector_summary = QLabel("—")
        self.vector_summary.setWordWrap(True)
        self.vector_summary.setObjectName("sessionStats")
        results.addWidget(self.vector_summary, 5, 0, 1, 6)
        layout.addWidget(results_group)

        self.formula_note = QLabel()
        self.formula_note.setWordWrap(True)
        self.formula_note.setObjectName("sessionStats")
        layout.addWidget(self.formula_note)

        warning = QLabel(
            "X/Y tab scope: Raw Accel Jump curves only. Use the Synchronous Min/Max tab for Synchronous formulas. "
            "The Jump tab models Output DPI, Y/X Ratio, and negative-direction L/R or U/D output ratios. It does not simulate "
            "time-based EMA smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization."
        )
        warning.setWordWrap(True)
        warning.setObjectName("muted")
        layout.addWidget(warning)

        for control in (
            self.mode_combo, self.axis_test_speed, self.vector_x, self.vector_y,
            self.x_jump_input, self.x_jump_output, self.x_smooth,
            self.y_jump_input, self.y_jump_output, self.y_smooth,
            self.domain_x, self.domain_y, self.range_x, self.range_y,
            self.lp_norm, self.yx_ratio,
        ):
            if isinstance(control, QComboBox):
                control.currentIndexChanged.connect(self._refresh_results)
            else:
                control.valueChanged.connect(self._refresh_results)
        self.x_gain.toggled.connect(self._refresh_results)
        self.y_gain.toggled.connect(self._refresh_results)

    def _profile_number(self, section: str, key: str, default: float) -> float:
        values = self.profile.get(section) or {}
        try:
            value = values.get(key)
            return default if value is None else float(value)
        except (TypeError, ValueError):
            return default

    def _selected_mode(self) -> str | None:
        value = self.mode_combo.currentData()
        return None if value == "profile" else str(value)

    def _curve_overrides(self) -> tuple[dict, dict]:
        x_curve = {
            "gain_enabled": self.x_gain.isChecked(),
            "jump_input": self.x_jump_input.value(),
            "jump_output": self.x_jump_output.value(),
            "smooth": self.x_smooth.value(),
        }
        y_curve = {
            "gain_enabled": self.y_gain.isChecked(),
            "jump_input": self.y_jump_input.value(),
            "jump_output": self.y_jump_output.value(),
            "smooth": self.y_smooth.value(),
        }
        return x_curve, y_curve

    def _row_values(self, result: dict, axis: str, whole_mode: bool) -> tuple[str, str, str, str, str]:
        row = result[axis]
        if whole_mode:
            curve_speed = result["whole_shared_curve"]["curve_input_speed"]
            curve_multiplier = result["whole_shared_curve"]["curve_multiplier"]
        else:
            curve_speed = row["curve_input_speed"]
            curve_multiplier = row["curve_multiplier"]
        return (
            f"{curve_speed:.2f}",
            f"{row['range_adjusted_multiplier']:.3f}×",
            f"{row['final_sensitivity']:.3f}×",
            f"{row['output_velocity']:.2f} counts/ms",
            f"{row['plateau_sensitivity']:.3f}×",
        )

    def _set_row(self, key: str, result: dict, axis: str, whole_mode: bool) -> None:
        values = self._row_values(result, axis, whole_mode)
        for label, value in zip(self.result_labels[key], values):
            label.setText(value)

    def _refresh_results(self, *_args) -> None:
        x_curve, y_curve = self._curve_overrides()
        mode = self._selected_mode()
        kwargs = {
            "application_mode": mode,
            "x_curve_override": x_curve,
            "y_curve_override": y_curve,
            "domain_x": self.domain_x.value(),
            "domain_y": self.domain_y.value(),
            "range_x": self.range_x.value(),
            "range_y": self.range_y.value(),
            "yx_ratio": self.yx_ratio.value(),
            "lp_norm": self.lp_norm.value(),
        }
        try:
            axes = calculate_axis_comparison(
                self.profile, self.axis_test_speed.value(), **kwargs
            )
            vector = calculate_xy_response(
                self.profile, self.vector_x.value(), self.vector_y.value(), **kwargs
            )
        except (ValueError, TypeError, OverflowError) as exc:
            self.formula_note.setText(f"Cannot calculate this profile: {exc}")
            for labels in self.result_labels.values():
                for label in labels:
                    label.setText("—")
            self.vector_summary.setText("Unsupported profile or invalid parameter.")
            return

        horizontal = axes["horizontal"]
        vertical = axes["vertical"]
        whole_mode = vector["application_mode"] == "whole"
        self._set_row("pure_x", horizontal, "x", whole_mode)
        self._set_row("pure_y", vertical, "y", whole_mode)
        self._set_row("vector_x", vector, "x", whole_mode)
        self._set_row("vector_y", vector, "y", whole_mode)

        detected = "Whole" if bool((self.profile.get("input_speed") or {}).get("combined", True)) else "By Component"
        actual_mode = vector["application_mode"].replace("_", " ").title()
        self.mode_hint.setText(
            f"Selected calculation: <b>{actual_mode}</b> · settings.json profile mode: {detected}. "
            "Choose Whole or By Component above to compare without changing the saved Raw Accel profile."
        )
        self.vector_summary.setText(
            f"Vector input: ({vector['input_x']:.2f}, {vector['input_y']:.2f}) counts/ms  ·  "
            f"Input L2 speed: {vector['input_speed_l2']:.2f} counts/ms  ·  "
            f"Output: ({vector['output_x']:.2f}, {vector['output_y']:.2f}) counts/ms  ·  "
            f"Output speed: {vector['output_speed_l2']:.2f} counts/ms  ·  "
            f"Y/X ratio: {vector['yx_ratio']:.3f}×"
        )
        if whole_mode:
            self.formula_note.setText(
                "Whole mode: one X curve is shared by the vector. Domain-weighted Lp speed feeds that curve; "
                "Range X→Y is interpolated by movement direction. The Y/X Ratio is applied after the shared "
                "acceleration result, to all Y output."
            )
        else:
            self.formula_note.setText(
                "By Component mode: X and Y have independent speed inputs and acceleration curves. "
                "Domain/Range X/Y still scale each component; Y/X Ratio is then applied to the complete "
                "post-acceleration Y output. If Range X=Range Y=1 and Domain X=Domain Y=1, anisotropy "
                "is neutral and the separate X/Y Jump curves determine the axis-specific acceleration."
            )

    def _synchronous_axis_profile(self, axis: str) -> tuple[dict, str]:
        combined = bool((self.profile.get("input_speed") or {}).get("combined", True))
        if axis == "y" and not combined:
            return self.vertical, "By Component · independent Y curve"
        if axis == "y" and combined:
            return self.horizontal, "Whole · shared X curve on vertical movement"
        return self.horizontal, "Horizontal / X curve"

    def _build_synchronous_tab(self) -> None:
        layout = QVBoxLayout(self.synchronous_tab)
        layout.setContentsMargins(12, 12, 12, 12)
        layout.setSpacing(8)

        intro = QLabel(
            "Synchronous uses Motivity to set reciprocal low/high curve limits. "
            "This calculator reads the selected profile as a starting point, but it never edits "
            "settings.json or applies changes to the Raw Accel driver."
        )
        intro.setWordWrap(True)
        intro.setObjectName("muted")
        layout.addWidget(intro)

        parameters = QGroupBox("SYNCHRONOUS PARAMETERS")
        grid = QGridLayout(parameters)
        self.sync_axis_combo = QComboBox()
        self.sync_axis_combo.addItem("Horizontal / X", "x")
        self.sync_axis_combo.addItem("Vertical / Y", "y")
        self.sync_base_sensitivity = self._spin(
            0.001, 1000.0, self._value(self.profile, "output_dpi", 1000.0) / 1000.0,
            5, 0.01
        )
        self.sync_motivity = self._spin(
            1.0, 1000.0, 1.5, 4, 0.05
        )
        self.sync_target_minimum = self._spin(
            0.001, 1000.0, 0.5, 5, 0.01
        )
        self.sync_target_maximum = self._spin(
            0.001, 1000.0, 1.5, 5, 0.01
        )
        self.sync_range = self._spin(0.0, 1000.0, 1.0, 4, 0.05)
        self.sync_post_multiplier = self._spin(0.001, 1000.0, 1.0, 4, 0.05)
        self.sync_domain = self._spin(0.001, 1000.0, 1.0, 4, 0.05)
        self.sync_speed = self._spin(0.001, 10000.0, 5.0, 4, 0.1)
        self.sync_gamma = self._spin(0.0, 1000.0, 1.0, 4, 0.05)
        self.sync_smooth = self._spin(0.0, 1.0, 0.5, 4, 0.05)
        self.sync_test_speed = self._spin(0.0, 1000.0, 5.0, 3, 0.5, " counts/ms")
        self.sync_gain = QCheckBox("Gain / Velocity mode (integrate the gain curve)")
        self.sync_curve_source = QLabel("—")
        self.sync_curve_source.setWordWrap(True)
        self.sync_curve_source.setObjectName("muted")

        grid.addWidget(QLabel("Axis to calculate"), 0, 0)
        grid.addWidget(self.sync_axis_combo, 0, 1)
        grid.addWidget(QLabel("Profile curve source"), 0, 2)
        grid.addWidget(self.sync_curve_source, 0, 3)
        grid.addWidget(QLabel("Base sensitivity · Output DPI / 1000"), 1, 0)
        grid.addWidget(self.sync_base_sensitivity, 1, 1)
        grid.addWidget(QLabel("Motivity"), 1, 2)
        grid.addWidget(self.sync_motivity, 1, 3)
        grid.addWidget(QLabel("Target final minimum sensitivity"), 2, 0)
        grid.addWidget(self.sync_target_minimum, 2, 1)
        grid.addWidget(QLabel("Range"), 2, 2)
        grid.addWidget(self.sync_range, 2, 3)
        grid.addWidget(QLabel("Target final maximum sensitivity"), 7, 0)
        grid.addWidget(self.sync_target_maximum, 7, 1)
        grid.addWidget(QLabel("Post multiplier · Y/X for Y"), 3, 0)
        grid.addWidget(self.sync_post_multiplier, 3, 1)
        grid.addWidget(QLabel("Domain"), 3, 2)
        grid.addWidget(self.sync_domain, 3, 3)
        grid.addWidget(QLabel("Synchronous speed"), 4, 0)
        grid.addWidget(self.sync_speed, 4, 1)
        grid.addWidget(QLabel("Gamma"), 4, 2)
        grid.addWidget(self.sync_gamma, 4, 3)
        grid.addWidget(QLabel("Smooth"), 5, 0)
        grid.addWidget(self.sync_smooth, 5, 1)
        grid.addWidget(QLabel("Test hand speed"), 5, 2)
        grid.addWidget(self.sync_test_speed, 5, 3)
        grid.addWidget(self.sync_gain, 6, 0, 1, 4)
        layout.addWidget(parameters)

        results_group = QGroupBox("CALCULATED RESULTS")
        results = QGridLayout(results_group)
        self.sync_min_curve_label = QLabel("—")
        self.sync_max_curve_label = QLabel("—")
        self.sync_min_final_label = QLabel("—")
        self.sync_max_final_label = QLabel("—")
        self.sync_required_motivity_label = QLabel("—")
        self.sync_test_result_label = QLabel("—")
        self.sync_formula_label = QLabel("—")
        for label in (
            self.sync_min_curve_label, self.sync_max_curve_label,
            self.sync_min_final_label, self.sync_max_final_label,
            self.sync_required_motivity_label, self.sync_test_result_label,
            self.sync_formula_label,
        ):
            label.setWordWrap(True)
            label.setTextInteractionFlags(Qt.TextInteractionFlag.TextSelectableByMouse)
        self.sync_min_final_label.setObjectName("sessionStats")
        self.sync_required_motivity_label.setObjectName("sessionStats")
        results.addWidget(QLabel("<b>Raw curve minimum · 1 / Motivity</b>"), 0, 0)
        results.addWidget(self.sync_min_curve_label, 0, 1)
        results.addWidget(QLabel("<b>Raw curve maximum · Motivity</b>"), 0, 2)
        results.addWidget(self.sync_max_curve_label, 0, 3)
        results.addWidget(QLabel("<b>Final minimum sensitivity</b>"), 1, 0)
        results.addWidget(self.sync_min_final_label, 1, 1)
        results.addWidget(QLabel("<b>Final maximum sensitivity</b>"), 1, 2)
        results.addWidget(self.sync_max_final_label, 1, 3)
        results.addWidget(QLabel("<b>Motivity required for target minimum</b>"), 2, 0)
        results.addWidget(self.sync_required_motivity_label, 2, 1, 1, 3)
        results.addWidget(QLabel("<b>Curve at test speed</b>"), 3, 0)
        results.addWidget(self.sync_test_result_label, 3, 1, 1, 3)
        results.addWidget(self.sync_formula_label, 4, 0, 1, 4)
        layout.addWidget(results_group)

        band_group = QGroupBox("FIT A REQUESTED MINIMUM–MAXIMUM SENSITIVITY BAND")
        band_grid = QGridLayout(band_group)
        self.sync_band_motivity_label = QLabel("—")
        self.sync_band_base_label = QLabel("—")
        self.sync_band_dpi_label = QLabel("—")
        self.sync_band_verified_label = QLabel("—")
        self.sync_band_shape_label = QLabel("—")
        self.sync_band_formula_label = QLabel("Enter a minimum and maximum, then review the solved settings.")
        for label in (
            self.sync_band_motivity_label,
            self.sync_band_base_label,
            self.sync_band_dpi_label,
            self.sync_band_verified_label,
            self.sync_band_shape_label,
            self.sync_band_formula_label,
        ):
            label.setWordWrap(True)
            label.setTextInteractionFlags(Qt.TextInteractionFlag.TextSelectableByMouse)
        self.sync_band_motivity_label.setObjectName("sessionStats")
        self.sync_band_dpi_label.setObjectName("sessionStats")
        self.sync_use_fit_button = QPushButton("Use fitted values in calculator above")
        self.sync_use_fit_button.clicked.connect(self._apply_synchronous_band_solution)
        band_grid.addWidget(QLabel("<b>Required Motivity</b>"), 0, 0)
        band_grid.addWidget(self.sync_band_motivity_label, 0, 1)
        band_grid.addWidget(QLabel("<b>Required Base sensitivity</b>"), 0, 2)
        band_grid.addWidget(self.sync_band_base_label, 0, 3)
        band_grid.addWidget(QLabel("<b>Required Output DPI</b>"), 1, 0)
        band_grid.addWidget(self.sync_band_dpi_label, 1, 1)
        band_grid.addWidget(QLabel("<b>Verification</b>"), 1, 2)
        band_grid.addWidget(self.sync_band_verified_label, 1, 3)
        band_grid.addWidget(self.sync_band_formula_label, 2, 0, 1, 4)
        band_grid.addWidget(QLabel("<b>Transition shape settings (not derived from end limits)</b>"), 3, 0)
        band_grid.addWidget(self.sync_band_shape_label, 3, 1, 1, 3)
        band_grid.addWidget(self.sync_use_fit_button, 4, 0, 1, 4)
        layout.addWidget(band_group)

        note = QLabel(
            "Base sensitivity here means Raw Accel's global multiplier (Output DPI / 1000), "
            "not the game's in-game sensitivity. Range scales the curve delta around 1; Y/X Ratio "
            "is applied afterward. Output DPI is global, so a fitted Y-axis Output DPI also changes X. "
            "In Gain mode, Motivity defines the gain curve limits and the displayed sensitivity is "
            "the integrated gain divided by input speed."
        )
        note.setWordWrap(True)
        note.setObjectName("muted")
        layout.addWidget(note)
        layout.addStretch(1)

        self.sync_axis_combo.currentIndexChanged.connect(self._load_synchronous_axis_defaults)
        for control in (
            self.sync_base_sensitivity, self.sync_motivity,
            self.sync_target_minimum, self.sync_target_maximum,
            self.sync_range, self.sync_post_multiplier, self.sync_domain,
            self.sync_speed, self.sync_gamma, self.sync_smooth,
            self.sync_test_speed,
        ):
            control.valueChanged.connect(self._refresh_synchronous)
        self.sync_gain.toggled.connect(self._refresh_synchronous)
        self._load_synchronous_axis_defaults()

    def _load_synchronous_axis_defaults(self, *_args) -> None:
        axis = str(self.sync_axis_combo.currentData() or "x")
        curve, source = self._synchronous_axis_profile(axis)
        stored_mode = str(curve.get("mode") or "unknown").lower()
        mode_status = (
            "Synchronous is active in this profile."
            if stored_mode == "synchronous"
            else f"Stored mode is {stored_mode}; this is a Synchronous preview only."
        )
        self.sync_curve_source.setText(f"{source} · {mode_status}")
        self.sync_motivity.setValue(max(1.0, self._value(curve, "motivity", 1.5)))
        self.sync_gamma.setValue(max(0.0, self._value(curve, "gamma", 1.0)))
        self.sync_speed.setValue(max(0.001, self._value(curve, "sync_speed", 5.0)))
        self.sync_smooth.setValue(min(1.0, max(0.0, self._value(curve, "smooth", 0.5))))
        range_xy = self.profile.get("range_xy") or {}
        domain_xy = self.profile.get("domain_xy") or {}
        key = "x" if axis == "x" else "y"
        self.sync_range.setValue(max(0.0, float(range_xy.get(key, 1.0) or 0.0)))
        self.sync_domain.setValue(max(0.001, float(domain_xy.get(key, 1.0) or 1.0)))
        ratio = 1.0 if axis == "x" else self._value(self.profile, "yx_output_dpi_ratio", 1.0)
        self.sync_post_multiplier.setValue(max(0.001, ratio))
        self.sync_gain.setChecked(bool(curve.get("gain_enabled", True)))
        self._refresh_synchronous()

    def _apply_synchronous_band_solution(self) -> None:
        solution = getattr(self, "_synchronous_band_solution", None)
        if not solution:
            return
        self.sync_motivity.setValue(solution["motivity"])
        self.sync_base_sensitivity.setValue(solution["base_sensitivity"])
        self._refresh_synchronous()

    def _refresh_synchronous(self, *_args) -> None:
        base = self.sync_base_sensitivity.value()
        motivity = self.sync_motivity.value()
        range_weight = self.sync_range.value()
        post = self.sync_post_multiplier.value()

        # Live profile calculator: current Base/Motivity -> theoretical limits.
        try:
            limits = calculate_synchronous_limits(
                base, motivity, range_weight, post
            )
            required = solve_synchronous_motivity_for_minimum(
                base,
                self.sync_target_minimum.value(),
                range_weight,
                post,
            )
            curve_speed = self.sync_test_speed.value() * self.sync_domain.value()
            curve_multiplier = synchronous_effective_multiplier(
                curve_speed,
                self.sync_speed.value(),
                motivity,
                self.sync_gamma.value(),
                self.sync_smooth.value(),
                self.sync_gain.isChecked(),
            )
            range_adjusted = 1.0 + (curve_multiplier - 1.0) * range_weight
            final_at_speed = base * post * range_adjusted

            self.sync_min_curve_label.setText(
                f"{limits['curve_minimum_multiplier']:.5f}×"
            )
            self.sync_max_curve_label.setText(
                f"{limits['curve_maximum_multiplier']:.5f}×"
            )
            self.sync_min_final_label.setText(
                f"{limits['minimum_sensitivity']:.5f}"
            )
            self.sync_max_final_label.setText(
                f"{limits['maximum_sensitivity']:.5f}"
            )
            self.sync_required_motivity_label.setText(
                f"{required:.5f}  ·  Motivity needed to reach "
                f"{self.sync_target_minimum.value():.5f}"
            )
            mode_text = "Gain-integrated" if self.sync_gain.isChecked() else "Sensitivity"
            self.sync_test_result_label.setText(
                f"{mode_text} curve multiplier = {curve_multiplier:.5f}×  ·  "
                f"Domain-adjusted speed = {curve_speed:.3f} counts/ms  ·  "
                f"Final sensitivity = {final_at_speed:.5f}"
            )
            self.sync_formula_label.setText(
                "Formulas: curve minimum = 1 / Motivity; curve maximum = Motivity; "
                "final minimum = Base × Post × [1 + (1 / Motivity − 1) × Range]; "
                "required Motivity = Range / (Target / (Base × Post) − 1 + Range). "
                "Sync Speed, Gamma and Smooth shape the transition, not its theoretical limits."
            )
        except (ValueError, TypeError, OverflowError) as exc:
            for label in (
                self.sync_min_curve_label, self.sync_max_curve_label,
                self.sync_min_final_label, self.sync_max_final_label,
                self.sync_required_motivity_label, self.sync_test_result_label,
            ):
                label.setText("—")
            self.sync_formula_label.setText(
                f"Cannot calculate this Synchronous profile: {exc}"
            )

        # Paired endpoint solver: fit Motivity and Output DPI together.
        try:
            band = solve_synchronous_parameters_for_limits(
                self.sync_target_minimum.value(),
                self.sync_target_maximum.value(),
                range_weight,
                post,
            )
            self._synchronous_band_solution = band
            self.sync_band_motivity_label.setText(f"{band['motivity']:.6f}")
            self.sync_band_base_label.setText(f"{band['base_sensitivity']:.6f}")
            self.sync_band_dpi_label.setText(
                f"{band['output_dpi']:.2f}  (nearest whole DPI: "
                f"{band['nearest_integer_output_dpi']:.0f})"
            )
            self.sync_band_verified_label.setText(
                f"Exact: {band['calculated_minimum_sensitivity']:.5f} → "
                f"{band['calculated_maximum_sensitivity']:.5f}  ·  "
                f"Rounded DPI: {band['nearest_integer_minimum_sensitivity']:.5f} → "
                f"{band['nearest_integer_maximum_sensitivity']:.5f}"
            )
            self.sync_band_shape_label.setText(
                f"Sync Speed={self.sync_speed.value():.4f} counts/ms · "
                f"Gamma={self.sync_gamma.value():.4f} · "
                f"Smooth={self.sync_smooth.value():.4f} · "
                f"Domain={self.sync_domain.value():.4f} · "
                f"Gain/Velocity={'ON' if self.sync_gain.isChecked() else 'OFF'}"
            )
            self.sync_band_formula_label.setText(
                "Both endpoints are matched together by solving Motivity and Output DPI. "
                "Sync Speed, Gamma and Smooth shape the transition; Domain changes its speed. "
                "Range and the selected axis post-multiplier are included."
            )
            self.sync_use_fit_button.setEnabled(True)
        except (ValueError, TypeError, OverflowError) as exc:
            self._synchronous_band_solution = None
            self.sync_band_motivity_label.setText("—")
            self.sync_band_base_label.setText("—")
            self.sync_band_dpi_label.setText("—")
            self.sync_band_verified_label.setText("—")
            self.sync_band_shape_label.setText("—")
            self.sync_band_formula_label.setText(
                f"Cannot fit this sensitivity band: {exc}"
            )
            self.sync_use_fit_button.setEnabled(False)

    @staticmethod
    def _xy_guide_html() -> str:
        return """
        <html><body>
        <h1>How Raw Accel processes X and Y</h1>
        <p>Raw Accel receives a two-dimensional relative mouse input: <b>(X, Y)</b>. The selected
        application mode determines whether those components share one acceleration curve or are
        accelerated independently. This is separate from the final Y/X Ratio.</p>

        <h2>1. Whole: one shared curve</h2>
        <p>Whole combines the X and Y input components into one speed (using the selected Lp norm),
        evaluates the <b>horizontal/X acceleration profile</b>, and applies the resulting scalar to
        both output components. The Y acceleration profile is not used as a second independent curve
        in this mode.</p>
        <p>For pure vertical movement, the shared curve is evaluated at
        <code>|Y| × Domain Y</code> and uses <code>Range Y</code>. For diagonal movement, the X and Y
        components combine into one domain-weighted speed and the Range weight transitions smoothly
        from X to Y according to the input direction.</p>

        <h2>2. By Component: separate X and Y curves</h2>
        <p>By Component treats the components independently. X uses the horizontal profile with
        <code>|X| × Domain X</code> and <code>Range X</code>; Y uses the vertical profile with
        <code>|Y| × Domain Y</code> and <code>Range Y</code>. This is the mode to use when you want
        different Jump Input, Jump Output, Smooth, or Gain/Sensitivity settings on X and Y.</p>
        <p>In Raw Accel's main window, select <b>By Component</b> and unlock <b>Lock X &amp; Y</b>
        so the Y profile can be edited independently. If X/Y are locked, the profile editor mirrors
        one axis configuration into the other.</p>

        <h2>3. What Jump Output means</h2>
        <p>With the <b>Gain</b> switch enabled, Jump Output is the high-speed plateau of the gain curve.
        The sensitivity curve is the integrated gain, so it starts near the base multiplier and
        gradually approaches that plateau. Jump Output = 4 does <b>not</b> mean that Y instantly
        starts at four times the base sensitivity. With base sensitivity 0.75, the low-speed
        sensitivity is approximately 0.75 and the high-speed plateau approaches 3.0.</p>
        <p>Example with Domain=1, Range=1 and Y/X Ratio=1: X Jump Output=2 and Y Jump Output=4
        gives high-speed plateaus of 2× and 4× the base multiplier. At 60 counts/ms with
        Jump Input=5 and Smooth=1, the curve values are still approximately X=1.9166 and
        Y=3.7499 (before the global base multiplier); the ratio is about 1.9565, approaching
        2 only as speed increases further. Both axes share the same low-speed baseline.</p>

        <h2>4. Y/X Ratio: a final vertical multiplier</h2>
        <p>Y/X Ratio is applied to the complete Y output after acceleration and the global
        Sensitivity Multiplier. It changes the low-speed baseline and the accelerated output together.
        For example, with base sensitivity 0.75, Y/X Ratio=2 makes the low-speed Y sensitivity
        approximately 1.5. If the Y curve reaches a sensitivity multiplier of 4, its high-speed
        result approaches 0.75 × 4 × 2 = 6.0.</p>
        <p>Use a different Y Jump curve when you want Y to accelerate differently from X while
        keeping the same baseline. Use Y/X Ratio when you want the complete Y response multiplied
        by a constant relative to X. They can be combined, but their effects multiply.</p>
        </body></html>
        """

    @staticmethod
    def _anisotropy_guide_html() -> str:
        return """
        <html><body>
        <h1>Anisotropy explained</h1>
        <p><b>Anisotropy</b> means that the response can depend on the direction of mouse movement.
        In Raw Accel, the Domain X/Y and Range X/Y values let the acceleration response differ
        between horizontal and vertical movement, including a smooth transition for diagonal input.</p>

        <h2>Domain X / Domain Y</h2>
        <p>Domain scales the input speed before it reaches the acceleration curve. It changes where
        the curve's threshold and transition happen in physical input-speed terms; it does not
        directly multiply the final output.</p>
        <ul>
          <li>Domain Y = 2 makes a vertical input of 5 counts/ms look like 10 counts/ms to the Y
          acceleration calculation. The curve's threshold is therefore reached at half the raw
          vertical speed.</li>
          <li>Domain Y = 0.5 makes the curve respond as though vertical input were half as fast,
          moving the same threshold to twice the raw speed.</li>
        </ul>

        <h2>Range X / Range Y</h2>
        <p>Range scales only the acceleration delta around 1. Raw Accel's driver applies
        <code>1 + (curve - 1) × Range</code>.</p>
        <ul>
          <li>Range = 1: use the full acceleration curve.</li>
          <li>Range = 2: double the part of the curve above the neutral multiplier 1.</li>
          <li>Range = 0.5: use half of that acceleration delta.</li>
          <li>Range = 0: remove acceleration while preserving the base multiplier.</li>
        </ul>
        <p>Range does not double the base sensitivity. That is why Range Y=2 is not equivalent
        to Y/X Ratio=2.</p>

        <h2>How anisotropy behaves in each mode</h2>
        <p><b>Whole:</b> Domain X/Y weight the combined Lp speed. Range X/Y are blended by the
        direction of the input vector, from the horizontal value for a pure X movement to the
        vertical value for a pure Y movement. The result is one shared scalar applied to X and Y.</p>
        <p><b>By Component:</b> Domain X/Range X are applied to the X curve, and Domain Y/Range Y
        to the independent Y curve. Lp Norm is not used because the axis speeds are no longer
        combined. The X and Y curves can already provide different acceleration shapes, so keeping
        Domain and Range at 1 is a clean starting point unless you deliberately want to stretch
        the threshold or scale the acceleration amount further.</p>

        <h2>Recommended neutral starting point for separate profiles</h2>
        <p>If you want independent X and Y Jump profiles, select <b>By Component</b>, unlock
        <b>Lock X &amp; Y</b>, and start with Domain X/Y = 1 and Range X/Y = 1. Tune the X and Y
        Jump curves independently. Leave Y/X Ratio = 1 unless you deliberately want the entire
        vertical response, including its baseline, multiplied by an additional constant.</p>
        </body></html>
        """

    @staticmethod
    def _limitations_guide_html() -> str:
        return """
        <html><body>
        <h1>Formulas, order of operations and supported scope</h1>
        <h2>Global base multiplier</h2>
        <p><code>Base sensitivity = Output DPI / 1000</code>. Raw Accel applies this after
        acceleration. The Y/X Ratio then scales the complete Y component.</p>

        <h2>Range adjustment</h2>
        <p><code>Range-adjusted curve = 1 + (Raw curve − 1) × Range</code>.</p>

        <h2>By Component</h2>
        <p><code>Speed X = |Input X| × Domain X</code><br>
        <code>Speed Y = |Input Y| × Domain Y</code><br>
        <code>Sensitivity X = Base × RangeAdjusted(X)</code><br>
        <code>Sensitivity Y = Base × RangeAdjusted(Y) × Y/X Ratio</code></p>

        <h2>Whole</h2>
        <p><code>Combined speed = ((|X|×DomainX)^p + (|Y|×DomainY)^p)^(1/p)</code><br>
        <code>Directional Range = RangeX + (2/π × atan(|Y/X|)) × (RangeY − RangeX)</code><br>
        <code>Shared multiplier = 1 + (Curve(Combined speed) − 1) × Directional Range</code></p>

        <h2>Jump Gain vs Jump Sensitivity</h2>
        <p>When Gain is enabled, Jump Output defines the high-speed gain plateau. The sensitivity
        curve is the integral/average of that gain curve and approaches Jump Output at high speed.
        When Gain is disabled, Jump Output directly defines the high-speed sensitivity plateau.
        Smooth shapes the transition in both cases.</p>

        <h2>Synchronous</h2>
        <p>Let <code>M = Motivity</code>, <code>v_s = Sync Speed</code>,
        <code>g = Gamma</code>, and <code>v</code> be the domain-adjusted input speed.
        The raw curve limits are <code>S_min = 1/M</code> and <code>S_max = M</code>,
        and the curve is exactly <code>1</code> at <code>v = v_s</code>.</p>
        <p>For <code>Smooth &gt; 0</code>, Raw Accel uses
        <code>k = 0.5 / Smooth</code> and
        <code>z = (g / ln(M)) × |ln(v / v_s)|</code>:
        <code>S(v) = exp(sign(ln(v / v_s)) × ln(M) × tanh(z^k)^(1/k))</code>.
        At <code>v = 0</code>, the value is <code>1/M</code>.</p>
        <p>When <code>Smooth ≤ 0.03125</code> (equivalently <code>k ≥ 16</code>), Raw Accel
        switches to a linear clamp in log-space:
        <code>S(v) = exp(ln(M) × clamp((g / ln(M)) × ln(v / v_s), -1, 1))</code>.</p>
        <p>After Raw Accel's Range and output scaling, the final sensitivity is
        <code>Base × Post × [1 + (S(v) − 1) × Range]</code>, where
        <code>Base = Output DPI / 1000</code> and <code>Post</code> is the axis multiplier
        (for example Y/X Ratio on the Y axis). Therefore:
        <code>Final minimum = Base × Post × [1 + (1/M − 1) × Range]</code> and
        <code>Final maximum = Base × Post × [1 + (M − 1) × Range]</code>.
        For a requested final minimum <code>T</code>, the calculator solves
        <code>M = Range / (T / (Base × Post) − 1 + Range)</code>.</p>
        <p>In Gain mode, the sensitivity result is the integrated gain divided by input speed:
        <code>S_gain(v) = (1/v) × ∫₀ᵛ S(u) du</code> for <code>v &gt; 0</code>.
        The tab evaluates this integral numerically. Raw Accel stores its result in a finite
        lookup table, so small numerical differences from the live driver are possible.</p>

        <h2>Fit a requested sensitivity band</h2>
        <p>To solve both a desired minimum <code>T_min</code> and maximum
        <code>T_max</code>, define <code>q = T_min / T_max</code>. With a selected
        Raw Accel Range <code>R</code>, the calculator solves the positive root of
        <code>q R M² + (q − 1)(1 − R)M − R = 0</code> for Motivity <code>M</code>.
        It then solves Base sensitivity from the minimum endpoint and converts it
        to <code>Output DPI = Base × 1000</code>. A later axis multiplier such as
        Y/X Ratio is included. The app also shows the nearest whole-number DPI
        and verifies the resulting rounded endpoints.</p>
        <p>Sync Speed, Gamma, Smooth, Domain and Gain/Velocity determine how the
        curve behaves between its limits; they cannot be inferred from only two
        endpoint values. Keep or tune those separately using the recorded hand-speed data.</p>

        <h2>What is not simulated</h2>
        <p>The X/Y tab models the Raw Accel Jump curve and static X/Y processing order. The
        Synchronous tab models the mathematical Synchronous curve and Gain integration, but neither
        tab reproduces time-dependent EMA packet smoothing, rotation, angle snapping, input-speed caps,
        or device-specific DPI normalization. The selected settings.json profile is a file snapshot;
        it does not prove that the profile is currently assigned to the physical mouse. Other
        acceleration styles (Classic, Natural, Power and LUT) are not approximated.</p>

        <p>Reference: <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#horizontal-and-vertical">
        Raw Accel Guide — Horizontal and Vertical</a> ·
        <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp">
        Driver processing order</a> ·
        <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp">
        Jump curve source</a> ·
        <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-synchronous.hpp">
        Synchronous curve source</a>.</p>
        </body></html>
        """
