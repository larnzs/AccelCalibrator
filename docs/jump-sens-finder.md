# Jump Sens Finder

## First session on Windows

1. Update the checkout and close any running ValTrainer. Run `Run-Jump.cmd` with .NET 8 and Godot 4.7.2 .NET available. In the game, choose **Jump Sens Finder**. The Godot user argument is `--jump`.
2. In **Settings → Raw Accel**, select the live `settings.json` and the profile assigned to your mouse. Choose Jump in Raw Accel first. Whole uses one curve. By Component supports Jump on both axes or Jump on one axis with NoAccel on the other. Confirm sensor DPI and check the speed unit. Keep your own game sensitivity, X/Y ratio and FOV.
3. Close the Raw Accel GUI before writing. The game looks for `writer.exe` beside `settings.json`. Verify the path or select your trusted copy manually. Preview bounds before approving changes. **Changes affect the entire system and can persist after exit.** Use **Restore original settings** to recover the saved file and reapply it. Verify the active profile in Raw Accel if a write fails or the device assignment is uncertain.
4. Quick compares two candidates with your starting settings. Advanced compares four. Each round includes five distances. Input, Output and Smooth are selected for each active curve. To search Min or other controls, open **Adjust Controls**. Choose Advanced for more than six fields. Avoid combining game sensitivity with equivalent driver scales. Leave Gain fixed to compare a single response model.
5. Confirm the live profile with **Enter** or **P**. Complete Flick, Micro and Tracking trials, then rate comfort and fatigue. **F9** toggles optional Original Input recording. Use **I** to discard a compromised block. Driver activation is never inferred from a successful process exit alone.
6. Review your best measured result or choose **Extend Testing** for two more candidates. The [five-range procedure](intelligent-calibration-v4.md) is shared. Jump keeps its own active study, archive and export directory. A suggested change is a hypothesis about this player's measured performance.

For a controlled comparison, choose **Start Jump Research**. Use **B** to select a baseline. Change one parameter per comparison using **Edit / Test / Restore**. Jump Research History also supports fixed-size two-factor trials for Input × Output, Input × Smooth and Output × Smooth. Keep profile family and input mode fixed within an experiment.

## Driver model

The reference is RawAccelOfficial/rawaccel revision `53a7213`, specifically [accel-jump.hpp](https://github.com/RawAccelOfficial/rawaccel/blob/53a721345617a1e29f3a16750cbdf807040cf44e/common/accel-jump.hpp) and [rawaccel.hpp](https://github.com/RawAccelOfficial/rawaccel/blob/53a721345617a1e29f3a16750cbdf807040cf44e/common/rawaccel.hpp). The trainer models static response for analysis. Live camera movement uses the driver's existing output once.

| Control | Raw Accel settings key | Role |
| --- | --- | --- |
| Min | `Output DPI` divided by 1000 | Global nominal scale before device and directional corrections |
| Input T | `Cap / Jump.x` | Threshold speed after cap and Domain weights |
| Output M | `Cap / Jump.y` | High-speed multiplier relative to base at unit Range |
| Smooth S | `smooth` | Transition width, from 0 to 1 |
| Gain | `Gain / Velocity` | Applies the step to gain when enabled and to sensitivity otherwise |

At speed v, activation A is a step at v ≥ T when S × T < 1. Otherwise A(v) = 1 / (1 + exp(2π(T − v)/(S × T))). With Gain off, the curve multiplier is 1 + (M − 1) A(v). With Gain on, replace A(v) by its average over [0, v]. For a sharp transition above T this average is 1 − T/v. For example, with T = 10, M = 2 and S = 0, a speed of 20 produces 2× with Gain off and 1.5× with Gain on, before additional scaling.

Range scales the difference from 1. Device normalization and directional ratios affect final output. Input speed is counts/ms at Device DPI zero and normalized inches per second at positive Device DPI. Whole computes one weighted vector speed and By Component evaluates each axis separately. A speed cap can prevent activation. A multiplier below 1 reduces high-speed sensitivity.

## Interpreting the report

With usable timed Original Input, the report separates time at or above Input from the effective response bands below 10%, within 10–90%, and above 90% of the transition. Component results are shown per axis. These estimates describe sampled time and exclude unobserved gaps. Timing may be estimated from arrivals. Stateful filters, rotation, snapping or unresolved profile and DPI data can prevent static attribution. Camera motion alone cannot establish hand speed. Packet rounding and driver history are outside the static model.
