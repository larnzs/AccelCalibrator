# Architecture Notes — v0.1

## Principles

1. The recorder is a standalone user-mode application.
2. The recorder never changes the mouse stream and never injects code into a game.
3. The first release stores relative mouse movement only; no keyboard, mouse-button, screenshot, or game-memory data is captured.
4. Driver detection, settings-file inspection, and confirmation of an active per-device profile are different levels of evidence and must remain distinct in the UI and dataset.
5. The telemetry callback should do minimal work. JSON serialization and disk writes run on a background writer thread.
6. A future calibration engine should produce parameters for an independently testable Adaptive Jump mode. The upstream Raw Accel driver remains untouched until the algorithm has reproducible tests.

## Data flow

```text
Windows Raw Input (WM_INPUT)
        |
        v
RawMouseInputFilter
        |
        v
SessionRecorder.add_raw_motion()
        |                         \
        |                          +--> bounded live sample buffer --> charts / overlay
        v
bounded queue
        |
        v
background JSONL writer
        |
        +--> session.json
        +--> telemetry.jsonl
        +--> summary.json
```

When a mousepad size and starting coordinate are configured, the recorder also integrates each relative packet into a physical pad coordinate, accumulates the in-bounds path distance into a bounded spatial grid, and writes the movement-density heatmap and active X/Y ranges into `summary.json`. The input callback still only performs bounded numeric work; file serialization and writes remain on the background writer thread.

Foreground application detection and Raw Accel driver probing run on a timer in the GUI thread. Raw Accel settings are only read from a user-selected JSON file as a snapshot. The application currently probes the Raw Accel control device using its public IOCTL version request; it does not guess the layout of C++ profile structures to infer the active profile.

## Why input and output telemetry are separate

Windows Raw Input provides relative mouse deltas before Raw Accel's output transformation. Those samples can be used to calculate input velocity, acceleration, jerk, and direction changes. They cannot by themselves prove the final movement after Raw Accel has transformed the input. A future input/output comparison needs an explicit, documented, versioned telemetry interface or a separately validated non-invasive measurement path.

## Game calibration boundary

The recorder can identify the foreground process. It cannot infer target distance, target velocity, crosshair position, or tracking error from raw mouse deltas. Those labels belong to a controlled calibration environment or a user-authorized visual-analysis component. Do not add game-memory reading or injection as a shortcut.

## Future interface boundaries

- \`MouseSource\`: platform/device input source and device identity.
- \`SystemProbe\`: foreground process, hardware metadata, driver status.
- \`SessionRecorder\`: session lifecycle and durable data.
- \`CalibrationScenario\`: controlled scenario metadata and trial labels.
- \`MetricsEngine\`: tracking error, overshoot, lag, stability metrics from a supported training environment.
- \`AdaptiveJumpModel\`: candidate parameter generation and offline evaluation.
- \`RawAccelAdapter\`: versioned integration with Raw Accel after upstream design review.
