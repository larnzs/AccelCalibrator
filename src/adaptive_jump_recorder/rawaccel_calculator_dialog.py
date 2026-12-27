from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QDoubleSpinBox,
    QFormLayout,
    QGridLayout,
    QGroupBox,
    QLabel,
    QTabWidget,
    QTextBrowser,
    QVBoxLayout,
    QWidget,
)

from .rawaccel_calculator import calculate_axis_comparison, calculate_xy_response


class RawAccelCalculatorDialog(QDialog):
    """Interactive X/Y Raw Accel calculator and in-app guide for Jump profiles."""

    def __init__(self, profile: dict, parent=None) -> None:
        super().__init__(parent)
        self.profile = profile
        self.setWindowTitle("AccelCalibrator · Raw Accel X/Y Calculator & Guide")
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
            "Calculator scope: Raw Accel Jump curves only. It models Domain, Range, Whole / By Component, "
            "Output DPI, Y/X Ratio, and negative-direction L/R or U/D output ratios. It does not simulate "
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

        <h2>What is not simulated</h2>
        <p>This calculator models the Raw Accel Jump curve from the upstream implementation and
        the static X/Y processing order. It does not reproduce time-dependent EMA packet smoothing,
        rotation, angle snapping, input-speed caps, or device-specific DPI normalization. The selected
        settings.json profile is a file snapshot; it does not prove that the profile is currently
        assigned to the physical mouse. For other acceleration styles (Classic, Natural, Power,
        Synchronous or LUT), the calculator reports that the curve is unsupported rather than
        showing a misleading approximation.</p>

        <p>Reference: <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#horizontal-and-vertical">
        Raw Accel Guide — Horizontal and Vertical</a> ·
        <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp">
        Driver processing order</a> ·
        <a href="https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp">
        Jump curve source</a>.</p>
        </body></html>
        """
