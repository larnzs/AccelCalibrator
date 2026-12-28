# ABCurves Capture → ValTrainer integration plan

Status: architecture study only; no runtime source has been merged yet.

Pinned source revisions:

- ValTrainer: `9f7b6641c9b4586f66b0ccc3976e81e8580cf9d3`, vendored under `external/ValTrainer/`.
- ABCurves Capture: `e61a58148f81b1b2fcc1b8230819791609578305`, currently pinned as `external/ABCurves-Capture` submodule.

## 1. Integration decision

ValTrainer remains the only game/trainer and the owner of the user-facing training flow. We should reuse ABCurves Capture as a hardware acquisition and research-data subsystem, not launch or embed its second trainer.

Keep from ABCurves:

1. Physical mouse discovery and USB topology resolution.
2. Raw Input ↔ USBPcap route certification.
3. Exact-device USBPcap capture and optional HID report decoding.
4. Capture health, loss accounting, durable source files and recovery.
5. Clock anchors, source validation and deterministic offline export.

Do not integrate ABCurves' participant window, D3D renderer, target generator, challenge schedule or TrainerEngine into ValTrainer. Those duplicate functionality that ValTrainer already owns.

Important boundary: ABC's `RecordingSession` is not a capture-only facade. It owns ABC's own `TrainerEngine`, gameplay journal and event protocol. Reusing that whole coordinator unchanged would pull a second training domain into the app. Reuse the acquisition/device/session-artifact pieces behind a ValTrainer-specific coordinator instead.

## 2. What the ABCurves source already provides

| Area | Source paths | Reuse |
|---|---|---|
| Device discovery | `src/app/ParticipantInventory.*`, `src/device/MouseDiscovery.*`, `PhysicalMouseSelection.*`, `UsbTopologyResolver.*` | Enumerate physical mouse candidates and resolve their USB route. |
| Device certification | `src/device/CertificationFlow.*`, `ActivityCorrelation.*`, `src/acquisition/CertificationProbe.*`, `CertificationProbeClient.*`, `src/tools/probe_helper_main.cpp` | Confirm that user movement/clicks and the observed USB stream refer to the selected device. |
| Raw Input | `src/platform/RawInput.*` | Read Windows mouse packets, device handles, button flags and receipt QPC. |
| USB capture | `src/windows_capture/NativeUsbPcap.*`, `src/acquisition/CaptureWorker.*`, `CaptureHelperClient.*`, `CaptureHelperRecordingControl.*`, `src/tools/capture_helper_main.cpp` | Start the elevated exact-device helper, capture PCAP, observe health and stop/drain it. |
| Decode and preserve | `src/capture/*` | Preserve exact USB records first; decode supported HID mouse reports as optional derivatives. |
| Evidence and analysis | `src/session/*`, `src/derive/*`, `src/export/ResearchExport.*`, `src/tools/session_tool_main.cpp`, `research_export_main.cpp` | Seal, validate, recover and export a capture session. |

The CMake project is native Windows C++20. It builds `abct_core` as a static library, separate `abct_probe_helper.exe` and `abct_capture_helper.exe` processes, plus the standalone `ABCurves Capture Trainer.exe`. The latter is not required for our integrated build. We should configure ABCurves with `ABCT_BUILD_APP=OFF` and build only the helpers/tools needed by ValTrainer.

The source is MIT-licensed. Preserve its license and the bundled third-party notices when building or redistributing it.

## 3. Where it connects inside ValTrainer

| ValTrainer location | Existing responsibility | Integration responsibility |
|---|---|---|
| `src/Main.cs` | Application root, screen switching and global lifetime | Own a long-lived `CaptureCoordinator`, start device discovery/recovery and shut it down safely. |
| `src/Core/AppSettings.cs` | Persistent user settings | Store opt-in state and a privacy-safe selected-device token; do not persist raw Windows paths or serial numbers. |
| Settings / a new mouse-capture setup screen | User configuration | Show discovered mice, run the move-and-click certification and explain USB capture/privacy before enabling it. |
| `src/Game/GameSession.cs` `Restart()` | Creates the run telemetry and begins the drill/countdown | Create a capture session for eligible real runs, start capture before the first recorded gameplay frame, and wait for a ready/failure result without blocking the render thread. |
| `GameSession._Input()` / `LockMouse()` | Godot captured mouse input drives `PlayerView.Look()`; `ScreenRelative` deltas accumulate in `frameDx/frameDy` | Keep this as the applied/gameplay movement channel. Do not replace it with USB deltas. Add timestamped evidence or link to a parallel input witness. |
| Frame sampling in `GameSession.cs` | Writes per-frame `Dx/Dy`, angles, focus and movement data | Add a stable timestamp link to the capture clock and identify these deltas as game-applied movement, not guaranteed physical USB counts. |
| `GameSession.Pause()`, `Resume()`, focus notification | Pauses/resumes gameplay and releases/captures the mouse | Write pause/focus boundaries. Like ABCurves, the USB capture should normally continue while gameplay is paused so the source stream is not silently cut. |
| Run completion / telemetry save in `GameSession.cs` | Saves `.vtt`, review and replay data | Request capture stop, drain, validate and attach the resulting capture-session ID/path to the run. Finalization must be asynchronous. |

Relevant source files:

- [ValTrainer GameSession.cs](https://github.com/larnzs/AccelCalibrator/blob/feature/valtrainer-native-platform/external/ValTrainer/ValTrainerGodot/src/Game/GameSession.cs)
- [ValTrainer Telemetry.cs](https://github.com/larnzs/AccelCalibrator/blob/feature/valtrainer-native-platform/external/ValTrainer/ValTrainerGodot/src/Game/Telemetry.cs)
- [ValTrainer Main.cs](https://github.com/larnzs/AccelCalibrator/blob/feature/valtrainer-native-platform/external/ValTrainer/ValTrainerGodot/src/Main.cs)
- [ValTrainer AppSettings.cs](https://github.com/larnzs/AccelCalibrator/blob/feature/valtrainer-native-platform/external/ValTrainer/ValTrainerGodot/src/Core/AppSettings.cs)

## 4. The integration gap: Raw Input and device identity

ABCurves' current participant app registers Raw Input on its own Win32 window and receives `WM_INPUT` in `ParticipantApplication::HandleRawInput()`. During certification it collects per-device Raw Input movement/click evidence while the elevated probe helper observes USBPcap traffic. The certification flow joins those observations and locks an exact USB address for the recording.

ValTrainer currently uses Godot's captured mouse path. `GameSession._Input()` receives `InputEventMouseMotion` and uses `ScreenRelative`, but that event does not provide ABCurves' physical USB identity/route token or the original USB report bytes. Calling the capture helper alone therefore does not prove that the correct physical mouse is being recorded.

### Preferred bridge to prototype

Build a small, non-elevated native companion (working name: `ValTrainerCaptureBridge.exe`) from ABCurves' C++ core:

- Own device discovery and the certification workflow.
- Host the Raw Input message loop needed for device-handle evidence.
- Launch the existing elevated `abct_probe_helper.exe` for certification and `abct_capture_helper.exe` for the actual capture.
- Expose a narrow, versioned JSON-lines or named-pipe command/status protocol to ValTrainer's C# layer.
- Keep capture data on disk; send only commands, status, device-safe metadata and session identifiers across the bridge.

This avoids trying to link a C++ static library directly into the Godot C# project and keeps USBPcap/UAC/process management out of the game loop. It is a design choice to validate, not an assumption: the first prototype must confirm that a separate same-user Raw Input monitor receives the selected mouse while Godot is in captured mode, without interfering with Godot's input. If Windows/Godot registration or delivery behavior makes that unreliable, the fallback is a Godot-native input extension that taps the existing window's `WM_INPUT` path rather than registering a competing window.

## 5. Preserve separate movement channels

The integrated run must not collapse these into one number:

- **USB/HID channel:** native device reports captured by USBPcap. This is the hardware-side source evidence and is not scaled by game sensitivity.
- **Applied/game channel:** the deltas that actually move ValTrainer's camera. With Raw Accel active, these may already reflect the driver's transformation.
- **Raw Input witness:** timestamped Windows input packets and device identity used for certification/correlation. Its relationship to the game channel must be measured, not presumed.

This separation is especially important for Raw Accel. The optimizer needs to compare physical movement against movement applied to the camera. It must not label ValTrainer's current `FrameSample.Dx/Dy` as unmodified physical counts merely because the existing comments call them “raw mouse counts”.

ABCurves USBPcap timestamps and ValTrainer's current `FrameSample.T` are not the same clock. ValTrainer currently stores run-relative floating-point time in `.vtt`; reliable joins need QPC timestamps (or a precisely defined timestamped sidecar) plus periodic QPC/UTC/USB clock anchors. Keep source timestamps intact and report fit uncertainty; do not force the streams to match by sample count.

## 6. First implementation milestones

### Milestone A — hardware-capture proof, no game changes

1. Build the pinned ABCurves source with the standalone participant UI disabled.
2. Verify the USBPcap dependency and both helper executables on the target Windows machine.
3. Prototype the bridge's Raw Input monitor and device discovery.
4. Run certification with Godot open in captured mode; confirm the selected physical mouse is unambiguous and Godot still receives normal movement.
5. Capture a short session and validate the raw PCAP/report artifacts with ABCurves' session tool.

### Milestone B — ValTrainer run lifecycle

1. Add the capture setup/consent UI and persist the selected privacy-safe device token.
2. Start the bridge/capture before a real drill countdown.
3. Record pause, focus, resume and stop boundaries while keeping USB capture independent of gameplay state.
4. Save the normal ValTrainer `.vtt` unchanged initially, next to a linked ABCurves session directory.
5. Stop asynchronously, drain and validate; never freeze a frame waiting for USBPcap or archive creation.

### Milestone C — synchronized Raw Accel telemetry

1. Stamp the game-applied input/frame samples in the QPC domain.
2. Save the Raw Accel profile/settings fingerprint with each run, where available.
3. Join USB/HID and applied/game streams using clock anchors and explicit axis transforms.
4. Add diagnostics for polling cadence, missing reports, timestamp uncertainty and capture loss.
5. Only after these checks, feed the two channels into the Synchronous optimizer and pad-usage analysis.

## 7. First acceptance test

The first end-to-end milestone is deliberately small: one selected USB mouse, one short ValTrainer drill, one sealed ABCurves capture directory, and one existing ValTrainer `.vtt` file linked to it.

Pass criteria:

- The user explicitly opts in and understands the USBPcap/shared-receiver privacy implications.
- The certified USB identity matches the selected physical mouse.
- Godot still receives ordinary movement; camera sensitivity and the existing Sens Finder are unchanged.
- The capture has no unaccounted queue/byte loss and stops/drains cleanly.
- Both hardware-side and applied/game-side movement are preserved as separate channels.
- The run links to its capture by a stable ID and clock mapping includes uncertainty.
- The trainer still launches and runs normally when hardware capture is disabled or unavailable.

No Raw Accel optimizer or existing ValTrainer Sens Finder behavior should be changed during this first capture-only milestone.
