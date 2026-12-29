# Raw Accel X/Y, Whole / By Component and Anisotropy

This document explains the X/Y controls represented by the Raw Accel calculator in AccelCalibrator. The calculator reads a selected Raw Accel `settings.json` profile and evaluates the Jump curve. It is a mathematical what-if model, not a way to apply settings to the driver.

## The processing order

1. Raw mouse input arrives as signed X and Y components.
2. Raw Accel chooses Whole or By Component.
3. Domain changes the speed passed into the acceleration curve.
4. The acceleration curve is evaluated.
5. Range scales only the part of that curve above the neutral multiplier 1.
6. Output DPI / 1000 applies the global sensitivity multiplier.
7. Y/X Ratio multiplies the complete Y output. L/R and U/D ratios can additionally affect negative X/Y directions.

The important distinctions are that Domain changes *where on the speed curve* an input lands, Range changes *how much of the acceleration delta* is used, and Y/X Ratio changes the *complete vertical output*.

## Whole mode

Whole combines the vector into one speed. With Domain and an Lp norm (p):

[
v = left((|x|D_x)^p + (|y|D_y)^pight)^{1/p}
]

The horizontal/X acceleration curve is evaluated at this shared speed. The Range weight interpolates by direction:

[
R = R_x + rac{2}{pi}arctanleft(left|rac{y}{x}ight|ight)(R_y-R_x)
]

[
C = 1 + (f(v)-1)R
]

The same scalar (C) is applied to both axes. A pure horizontal movement uses Range X; a pure vertical movement uses Range Y. The vertical acceleration profile is not a second independent curve in Whole mode.

## By Component mode

Each axis has its own speed and curve:

[
v_x = |x|D_x,qquad v_y = |y|D_y
]

[
C_x = 1+(f_x(v_x)-1)R_x
]
[
C_y = 1+(f_y(v_y)-1)R_y
]

The X profile controls horizontal acceleration; the Y profile controls vertical acceleration. Use Raw Accel's By Component option and unlock Lock X & Y to edit and retain different axis profiles. The Lp norm is irrelevant in this mode because speeds are not combined.

## Domain

Domain scales the speed entering the curve. For example, Domain Y=2 turns a raw Y speed of 5 counts/ms into an effective curve input of 10 counts/ms. A threshold of 5 is therefore reached at 2.5 raw counts/ms. Domain Y=0.5 delays the same threshold until 10 raw counts/ms.

Domain does not directly multiply the resulting output speed.

## Range

Raw Accel's driver applies:

[
C = 1 + (f(v)-1)R
]

- Range 1 uses the full curve.
- Range 2 doubles only the acceleration delta above 1.
- Range 0.5 uses half of that delta.
- Range 0 leaves the neutral multiplier 1.

Range is not a base sensitivity multiplier and is not equivalent to Y/X Ratio.

## Sensitivity Multiplier and Y/X Ratio

The global base multiplier is Output DPI / 1000. Raw Accel then applies Y/X Ratio to the complete Y component after acceleration:

[
S_x = rac{mathrm{OutputDPI}}{1000}C_x
]
[
S_y = rac{mathrm{OutputDPI}}{1000}C_y cdot mathrm{Y/XRatio}
]

For a base of 0.75, X Jump Output 2, Y Jump Output 4, Domain=Range=1 and Y/X Ratio=1, the high-speed plateaus approach X=1.5 and Y=3.0. Y is then twice X at high speed, but both axes share the same low-speed baseline of approximately 0.75.

Changing Y/X Ratio to 2 also doubles the Y baseline: it approaches 1.5 at low speed and 6.0 at high speed in that example. The extra ratio multiplies the already independent Y curve; it does not replace it.

## Jump Gain vs Jump Sensitivity

With Gain enabled, Jump Output defines the high-speed plateau of the gain curve. The sensitivity curve is the integrated gain curve and approaches Jump Output as input speed increases. It does not jump immediately to the Jump Output value. With Gain disabled, Jump Output directly defines the sensitivity curve's high-speed plateau. Smooth shapes the transition.

## Reading the supplied Raw Accel screenshot

The screenshot shows:

- Sensitivity Multiplier=1, Y/X Ratio=1.
- X Jump profile Output=2 and Y Jump profile Output=4.
- Gain enabled on both profiles; Jump Input=5 and Smooth=1.
- By Component selected.
- Domain X/Y=1 and Range X/Y=1.
- Different X/Y profile controls are visible, indicating independent axis configuration.

That means the Y curve is in fact distinct. It starts from the same base sensitivity as X and gradually approaches a larger high-speed plateau. With the displayed base of 1, at 60 counts/ms the sensitivities are approximately X=1.9166 and Y=3.7499; the ratio is about 1.9565. At much higher speed they approach X=2 and Y=4. If the base multiplier were 0.75 instead, the 60-count values would be about X=1.4375 and Y=2.8124, and the high-speed plateaus would be X=1.5 and Y=3.0.

## Practical starting points

For independent horizontal tracking and vertical recoil control:

1. Select By Component.
2. Unlock Lock X & Y.
3. Start with Domain X/Y=1 and Range X/Y=1.
4. Tune the X and Y Jump profiles independently.
5. Keep Y/X Ratio=1 unless you deliberately want to multiply the entire Y response, including its baseline.

Use Y/X Ratio when you want a constant vertical multiplier at every speed. Use a separate Y curve when you want the vertical acceleration shape to differ from horizontal. Combine them only when the extra multiplicative scaling is intentional.

## Calculator limits

The AccelCalibrator calculator models the Raw Accel Jump curve and static X/Y processing order. It does not reproduce time-dependent EMA packet smoothing, rotation, angle snapping, input-speed caps, or device-specific DPI normalization. Other curve styles are reported as unsupported rather than approximated. It reads a settings.json snapshot and cannot prove which profile is currently assigned to the physical mouse.

## Upstream references

- [Raw Accel Guide — Horizontal and Vertical](https://github.com/RawAccelOfficial/rawaccel/blob/master/doc/Guide.md#horizontal-and-vertical)
- [Raw Accel driver processing order](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/rawaccel.hpp)
- [Raw Accel Jump curve implementation](https://github.com/RawAccelOfficial/rawaccel/blob/master/common/accel-jump.hpp)
