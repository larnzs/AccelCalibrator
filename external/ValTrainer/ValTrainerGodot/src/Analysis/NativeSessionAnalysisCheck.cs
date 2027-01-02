using System.IO.Compression;
using System.Diagnostics;
using System.Text.Json;
using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Game.Replay;
using ValTrainer.Modes;
using ValTrainer.UI;
using ValTrainer.Valorant;

namespace ValTrainer.Analysis;

/// <summary>
/// Godot-hosted integration check for the SessionAnalysisTelemetry → analyzer → disk → loader → ZIP path.
/// Uses synthetic input packets; live WM_INPUT delivery still requires a physical Windows mouse test.
/// </summary>
public static class NativeSessionAnalysisCheck
{
    public static int Run()
    {
        int failures = 0;
        void Check(string name, bool pass)
        {
            Console.WriteLine($"[native-session-e2e] {(pass ? "PASS" : "FAIL")} {name}");
            if (!pass) failures++;
        }

        try
        {
            Check("Raw Accel math is analysis-only and exposes no movement processor API",
                !typeof(RawAccelCurveMath).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                    .Any(method => method.Name.Contains("Process", StringComparison.OrdinalIgnoreCase)
                        || method.Name.Contains("CreateProcessor", StringComparison.OrdinalIgnoreCase))
                && !typeof(RawAccelCurveMath).GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .Any(type => type.Name == "Processor"));

            // Parse the actual settings schema, then resolve the Raw Input interface against Raw Accel's
            // shorter BusQueryDeviceID prefix. The per-device setting must override the default config.
            string settingsPath = Path.Combine(Path.GetTempPath(),
                $"rawaccel-original-input-{Guid.NewGuid():N}.json");
            try
            {
                var axisSettings = new Dictionary<string, object?>
                {
                    ["mode"] = "synchronous",
                    ["Gain / Velocity"] = false,
                    ["smooth"] = 0.5,
                    ["gamma"] = 1.0,
                    ["motivity"] = 1.5,
                    ["syncSpeed"] = 5.0,
                };
                var deviceConfig = new Dictionary<string, object?>
                {
                    ["disable"] = false,
                    ["DPI (normalizes input speed unit: counts/ms -> in/s)"] = 0,
                    ["Polling rate Hz (keep at 0 for automatic adjustment)"] = 1000,
                    ["Use constant time interval based on polling rate"] = false,
                    ["minimumTime"] = 0.0625,
                    ["maximumTime"] = 100.0,
                    ["setExtraInfo"] = true,
                };
                var defaultConfig = new Dictionary<string, object?>(deviceConfig)
                {
                    ["setExtraInfo"] = true,
                };
                var profileSettings = new Dictionary<string, object?>
                {
                    ["name"] = "Sync Test",
                    ["Whole or horizontal accel parameters"] = axisSettings,
                    ["Vertical accel parameters"] = axisSettings,
                    ["Output DPI"] = 1000.0,
                    ["Y/X output DPI ratio (vertical sens multiplier)"] = 1.0,
                    ["L/R output DPI ratio (left sens multiplier)"] = 1.0,
                    ["U/D output DPI ratio (up sens multiplier)"] = 1.0,
                    ["Domain"] = new Dictionary<string, object?> { ["x"] = 1.0, ["y"] = 1.0 },
                    ["Range"] = new Dictionary<string, object?> { ["x"] = 1.0, ["y"] = 1.0 },
                    ["Speed"] = new Dictionary<string, object?>
                    {
                        ["Whole/combined accel (set false for 'by component' mode)"] = true,
                        ["lpNorm"] = 2.0,
                    },
                };
                var deviceSettings = new Dictionary<string, object?>
                {
                    ["name"] = "Synthetic Mouse",
                    ["id"] = @"HID\VID_1234&PID_5678",
                    ["profile"] = "Sync Test",
                    ["config"] = deviceConfig,
                };
                string settingsJson = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["version"] = "1.7.0",
                    ["defaultDeviceConfig"] = defaultConfig,
                    ["profiles"] = new[] { profileSettings },
                    ["devices"] = new[] { deviceSettings },
                });
                File.WriteAllText(settingsPath, settingsJson);
                RawAccelSettingsService.State settingsSnapshot = RawAccelSettingsService.Load(settingsPath);
                const string rawInputPath = @"\\?\HID#VID_1234&PID_5678#SYNTHETIC_INSTANCE#{12345678-0000-0000-0000-000000000000}";
                var resolution = settingsSnapshot.ResolveExtraInfo(rawInputPath);
                Check("settings.json parses setExtraInfo from a uniquely matched Raw Accel device",
                    settingsSnapshot.ParseStatus == "valid"
                    && settingsSnapshot.Devices.Single().SetExtraInfo == true
                    && resolution.Resolved && resolution.Enabled
                    && resolution.Source == "per_device"
                    && resolution.ProfileName == "Sync Test"
                    && resolution.DeviceDpi == 0);
                Check("Raw Input full interface path matches the BusQueryDeviceID prefix without false prefix matches",
                    RawAccelSettingsService.RawInputPathMatchesRawAccelDeviceId(
                        rawInputPath, @"HID\VID_1234&PID_5678")
                    && !RawAccelSettingsService.RawInputPathMatchesRawAccelDeviceId(
                        rawInputPath, @"HID\VID_1234&PID_56780")
                    && !RawAccelSettingsService.RawInputPathMatchesRawAccelDeviceId(null,
                        @"HID\VID_1234&PID_5678"));
                var disabledOverride = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single() with { SetExtraInfo = false }
                    },
                };
                Check("matched device setExtraInfo=false overrides a default setExtraInfo=true",
                    !disabledOverride.ResolveExtraInfo(rawInputPath).Enabled
                    && disabledOverride.ResolveExtraInfo(rawInputPath).Status == "set_extra_info_disabled");
                var ambiguousDeviceSettings = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single(),
                        settingsSnapshot.Devices.Single() with { Name = "Duplicate mapping" },
                    },
                };
                Check("ambiguous device mappings fail closed",
                    !ambiguousDeviceSettings.ResolveExtraInfo(rawInputPath).Resolved
                    && ambiguousDeviceSettings.ResolveExtraInfo(rawInputPath).Status == "ambiguous_device_match");
                var defaultFallback = settingsSnapshot with
                {
                    Devices = Array.Empty<RawAccelSettingsService.Device>(),
                };
                var fallbackResolution = defaultFallback.ResolveExtraInfo(rawInputPath);
                Check("unmatched interface uses the explicitly enabled defaultDeviceConfig",
                    fallbackResolution.Resolved && fallbackResolution.Enabled
                    && fallbackResolution.Source == "default_device_config");

                long originalInputStart = Stopwatch.GetTimestamp();
                var originalInputSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ModeName = "Synchronous Settings Finder",
                    ModeCategory = "Raw Accel",
                    SessionKind = "rawaccel_sync_settings",
                    StartedAtMonotonicTicks = originalInputStart,
                    StartedAtMonotonicTimestampNs = SessionAnalysisTelemetry.QpcToNanoseconds(originalInputStart),
                    ClockFrequencyHz = Stopwatch.Frequency,
                    Dpi = 400,
                    PollingRateHzConfigured = 1000,
                    UserSelectedRawAccelProfile = "Sync Test",
                    UsesStandardRunHistory = false,
                };
                originalInputSession.SetRawAccelSettingsSnapshot(settingsSnapshot);
                originalInputSession.SetOriginalInputConsent(
                    true, originalInputStart, DateTimeOffset.UtcNow, "synthetic integration consent");
                originalInputSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputStart,
                    MonotonicTimestampNs = SessionAnalysisTelemetry.QpcToNanoseconds(originalInputStart),
                    DeviceHandle = 1,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OutputDx = 0,
                    OutputDy = 0,
                }, "Flick");
                long originalInputSecond = originalInputStart + Stopwatch.Frequency / 1000;
                originalInputSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputSecond,
                    MonotonicTimestampNs = SessionAnalysisTelemetry.QpcToNanoseconds(originalInputSecond),
                    DeviceHandle = 1,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                    OutputDx = 5,
                    OutputDy = 5,
                }, "Flick");
                RawAccelOriginalInputSummary originalInputSummary =
                    RawAccelOriginalInputAnalyzer.Analyze(originalInputSession);
                Check("per-recording consent validates and decodes the signed Original X/Y pair",
                    originalInputSession.RawInputEvents[1].OriginalInputTrusted
                    && originalInputSession.RawInputEvents[1].OriginalDx == 3
                    && originalInputSession.RawInputEvents[1].OriginalDy == 4
                    && originalInputSession.RawInputEvents[1].OriginalInputStatus == "trusted_rawaccel_original_input");
                Check("Original Input timing and speed distribution produce the expected counts/ms quantiles",
                    originalInputSummary.Status == "available_with_timing_qualification"
                    && originalInputSummary.TrustedPackets == 1
                    && originalInputSummary.Devices.Count == 1
                    && originalInputSummary.Devices[0].Speed.Samples == 1
                    && Math.Abs(originalInputSummary.Devices[0].Speed.P50.GetValueOrDefault() - 5.0) < 0.001
                    && originalInputSummary.Devices[0].Speed.Unit == "counts/millisecond");
                Check("Synchronous curve exposure is evaluated from the imported profile and task-tagged Original Input",
                    originalInputSummary.Devices[0].Tasks.Single().Task == "Flick"
                    && originalInputSummary.Devices[0].Tasks.Single().CurveExposure.Available
                    && originalInputSummary.Devices[0].Tasks.Single().CurveExposure.TransitionPercent > 0
                    && Math.Abs(originalInputSummary.Devices[0].Tasks.Single().CurveExposure.ExposureMilliseconds - 1.0) < 0.01
                    && Math.Abs(
                        originalInputSummary.Devices[0].Tasks.Single().CurveExposure.LowPlateauPercent.GetValueOrDefault()
                        + originalInputSummary.Devices[0].Tasks.Single().CurveExposure.TransitionPercent.GetValueOrDefault()
                        + originalInputSummary.Devices[0].Tasks.Single().CurveExposure.HighPlateauPercent.GetValueOrDefault()
                        - 100.0) < 0.001);

                var pollLockedSnapshot = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single() with
                        {
                            PollTimeLock = true,
                            MinimumTimeMs = 0.5,
                            PollingRateHz = 1000,
                        }
                    },
                };
                var pollLockedSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ClockFrequencyHz = Stopwatch.Frequency,
                    UsesStandardRunHistory = false,
                };
                pollLockedSession.SetRawAccelSettingsSnapshot(pollLockedSnapshot);
                pollLockedSession.SetOriginalInputConsent(true, originalInputStart,
                    DateTimeOffset.UtcNow, "synthetic poll-lock consent");
                pollLockedSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputStart,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                });
                pollLockedSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputSecond,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                });
                var pollLockedSummary = RawAccelOriginalInputAnalyzer.Analyze(pollLockedSession);
                Check("Poll Time Lock uses the driver's exact 1/polling-rate interval, not the saved auto clamp minimum",
                    pollLockedSummary.Devices.Single().Speed.Samples == 1
                    && Math.Abs(pollLockedSummary.Devices.Single().Speed.P50.GetValueOrDefault() - 5.0) < 0.001
                    && pollLockedSummary.TimingConfidence == "configured_poll_interval");

                var autoClampSnapshot = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single() with
                        {
                            PollTimeLock = false,
                            PollingRateHz = 1000,
                            MinimumTimeMs = 0.0625,
                        }
                    },
                };
                var autoClampSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ClockFrequencyHz = Stopwatch.Frequency,
                    UsesStandardRunHistory = false,
                };
                autoClampSession.SetRawAccelSettingsSnapshot(autoClampSnapshot);
                autoClampSession.SetOriginalInputConsent(true, originalInputStart,
                    DateTimeOffset.UtcNow, "synthetic auto-clamp consent");
                autoClampSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputStart,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                });
                autoClampSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputStart + Stopwatch.Frequency / 2000,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                });
                var autoClampSummary = RawAccelOriginalInputAnalyzer.Analyze(autoClampSession);
                Check("Auto timing estimates inter-arrival but applies the driver's 1/polling-rate minimum clamp",
                    autoClampSummary.Devices.Single().Speed.Samples == 1
                    && Math.Abs(autoClampSummary.Devices.Single().Speed.P50.GetValueOrDefault() - 5.0) < 0.02
                    && autoClampSummary.TimingConfidence == "estimated_interarrival");

                var normalizedSnapshot = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single() with
                        {
                            Dpi = 800,
                            PollingRateHz = 2000,
                            PollTimeLock = true,
                            MinimumTimeMs = 0.5,
                        }
                    },
                };
                var normalizedSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ClockFrequencyHz = Stopwatch.Frequency,
                    UsesStandardRunHistory = false,
                };
                normalizedSession.SetRawAccelSettingsSnapshot(normalizedSnapshot);
                normalizedSession.SetOriginalInputConsent(true, originalInputStart,
                    DateTimeOffset.UtcNow, "synthetic normalized-DPI consent");
                normalizedSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputStart,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                });
                normalizedSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputSecond,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                });
                var normalizedSummary = RawAccelOriginalInputAnalyzer.Analyze(normalizedSession);
                Check("Device-DPI normalization converts counts/ms into the Raw Accel inches/second curve domain",
                    normalizedSummary.Devices.Single().Speed.Unit == "Raw Accel normalized inches/second"
                    && Math.Abs(normalizedSummary.Devices.Single().Speed.P50.GetValueOrDefault() - 12.5) < 0.001
                    && normalizedSummary.Devices.Single().CurveExposure.Available);

                // Normalized speed is 12.5 IPS with components 7.5 and 10 IPS.
                var sourceProfile = normalizedSnapshot.Profiles.Single();
                var jumpAxis = sourceProfile.Horizontal with { Mode = "jump", JumpInput = 9, JumpOutput = 2, Smooth = 0, GainEnabled = true };
                var jumpExposureProfile = sourceProfile with { Horizontal = jumpAxis, Vertical = jumpAxis, YxOutputDpiRatio = 1.2 };
                RawAccelOriginalInputCurveExposure Exposure(bool whole)
                {
                    normalizedSession.SetRawAccelSettingsSnapshot(normalizedSnapshot with
                        { Profiles = new[] { jumpExposureProfile with { CombinedInput = whole } } });
                    return RawAccelOriginalInputAnalyzer.Analyze(normalizedSession).Devices.Single().CurveExposure;
                }
                var wholeExposure = Exposure(true);
                var separateExposure = Exposure(false);
                Check("Jump distinguishes threshold time from integrated gain response",
                    wholeExposure.AtOrAboveJumpInputPercent == 100 && wholeExposure.TransitionPercent == 100);
                Check("Jump measures each component after Device DPI normalization",
                    separateExposure.Horizontal?.AtOrAboveJumpInputPercent == 0 &&
                    separateExposure.Vertical?.AtOrAboveJumpInputPercent == 100);
                normalizedSession.SetRawAccelSettingsSnapshot(normalizedSnapshot);

                var unresolvedDpiSnapshot = settingsSnapshot with
                {
                    Devices = new[]
                    {
                        settingsSnapshot.Devices.Single() with
                        {
                            Dpi = null,
                            PollTimeLock = true,
                            PollingRateHz = 1000,
                        }
                    },
                };
                var unresolvedDpiSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ClockFrequencyHz = Stopwatch.Frequency,
                    UsesStandardRunHistory = false,
                };
                unresolvedDpiSession.SetRawAccelSettingsSnapshot(unresolvedDpiSnapshot);
                unresolvedDpiSession.SetOriginalInputConsent(true, originalInputStart,
                    DateTimeOffset.UtcNow, "synthetic unresolved-DPI consent");
                unresolvedDpiSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputStart,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                });
                unresolvedDpiSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputSecond,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                });
                var unresolvedDpiSummary = RawAccelOriginalInputAnalyzer.Analyze(unresolvedDpiSession);
                Check("missing Device DPI withholds speed quantiles and curve exposure instead of assuming counts/ms",
                    !unresolvedDpiSummary.Devices.Single().Speed.Available
                    && unresolvedDpiSummary.Devices.Single().DpiNormalizationState == "unknown_or_invalid"
                    && !unresolvedDpiSummary.Devices.Single().CurveExposure.Available
                    && unresolvedDpiSummary.Devices.Single().Tasks.Single().Speed.Status.Contains("Device DPI is missing"));

                var nonMonotonicSession = new SessionAnalysisTelemetry
                {
                    ModeKey = "rawaccel_sync_settings",
                    ClockFrequencyHz = Stopwatch.Frequency,
                    UsesStandardRunHistory = false,
                };
                nonMonotonicSession.SetRawAccelSettingsSnapshot(settingsSnapshot);
                nonMonotonicSession.SetOriginalInputConsent(true, originalInputStart,
                    DateTimeOffset.UtcNow, "synthetic timestamp-integrity consent");
                nonMonotonicSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 0,
                    MonotonicTimestampTicks = originalInputSecond,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                });
                nonMonotonicSession.AddRawInputSample(new RawInputMouseSample
                {
                    Index = 1,
                    MonotonicTimestampTicks = originalInputStart,
                    DevicePath = rawInputPath,
                    OriginalInputConsentActive = true,
                    OriginalInputCandidateReceived = true,
                    ExtraInformation = 0x00040003u,
                });
                var nonMonotonicSummary = RawAccelOriginalInputAnalyzer.Analyze(nonMonotonicSession);
                Check("non-monotonic QPC timestamps are counted and their speed sample is rejected",
                    nonMonotonicSummary.NonMonotonicTimestamps == 1
                    && nonMonotonicSummary.InvalidIntervals == 1
                    && nonMonotonicSummary.Devices.Single().Speed.Samples == 0);

                var nativeOriginalInputReport = NativeSessionAnalyzer.Analyze(originalInputSession);
                Check("Native Session report exposes Raw Accel Original Input without claiming USB/HID capture",
                    nativeOriginalInputReport.RawAccelOriginalInput.TrustedPackets == 1
                    && nativeOriginalInputReport.DataQuality.RawAccelOriginalInputAvailable
                    && !nativeOriginalInputReport.DataQuality.PreDriverPhysicalInputAvailable);
                originalInputSession.SetOriginalInputConsent(
                    false, Stopwatch.GetTimestamp(), DateTimeOffset.UtcNow);
                Check("revoking consent scrubs previously buffered original counts but preserves post-driver deltas",
                    !originalInputSession.RawInputEvents[1].OriginalInputTrusted
                    && originalInputSession.RawInputEvents[1].OriginalDx == null
                    && originalInputSession.RawInputEvents[1].ExtraInformation == 0
                    && !originalInputSession.RawInputEvents[1].OriginalInputCandidateReceived
                    && originalInputSession.RawInputEvents[1].OutputDx == 5
                    && originalInputSession.OriginalInputConsentEvents.Count == 2
                    && originalInputSession.OriginalInputConsentEvents[0].Action == "granted"
                    && originalInputSession.OriginalInputConsentEvents[1].Action == "revoked");
            }
            finally
            {
                try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
            }

            // The first Synchronous tuner stage changes one Motivity axis only and keeps the other curve controls fixed.
            var tuningProfile = new RawAccelSyncProfile
            {
                Name = "Motivity tuner fixture",
                Combined = false,
                LpNorm = 2,
                DomainX = 1.25,
                DomainY = 0.75,
                RangeX = 0.9,
                RangeY = 1.1,
                OutputDpi = 1000,
                YxOutputDpiRatio = 1,
                LrOutputDpiRatio = 1,
                UdOutputDpiRatio = 1,
                X = RawAccelSyncAxis.Create(false, 1.5, 1.1, 5, 0.25),
                Y = RawAccelSyncAxis.Create(true, 2.0, 0.8, 7, 0.5),
            };
            var motivityXStage = RawAccelSyncTuningCore.CreateMotivityStage(
                tuningProfile, RawAccelSyncTuningAxis.X, centre: 1.5, multiplicativeHalfWidth: 1.1, seed: 12345);
            var motivityXLow = motivityXStage.Candidates[0].Profile;
            var motivityXHigh = motivityXStage.Candidates[1].Profile;
            Check("Motivity X candidates change only X while preserving Gain, Y curve and all profile-level controls",
                motivityXStage.Candidates[0].Motivity < 1.5
                && motivityXStage.Candidates[1].Motivity > 1.5
                && Math.Abs(motivityXLow.X.Motivity - motivityXStage.Candidates[0].Motivity) < 1e-9
                && Math.Abs(motivityXHigh.X.Motivity - motivityXStage.Candidates[1].Motivity) < 1e-9
                && motivityXLow.X.Gain == tuningProfile.X.Gain
                && motivityXHigh.X.Gain == tuningProfile.X.Gain
                && motivityXLow.X.Gamma == tuningProfile.X.Gamma
                && motivityXHigh.X.SyncSpeed == tuningProfile.X.SyncSpeed
                && motivityXLow.Y.Motivity == tuningProfile.Y.Motivity
                && motivityXHigh.Y.Gamma == tuningProfile.Y.Gamma
                && motivityXLow.DomainX == tuningProfile.DomainX
                && motivityXHigh.RangeY == tuningProfile.RangeY
                && motivityXLow.InputSmoothHalfLife == tuningProfile.InputSmoothHalfLife);
            var motivityXRepeat = RawAccelSyncTuningCore.CreateMotivityStage(
                tuningProfile, RawAccelSyncTuningAxis.X, centre: 1.5, multiplicativeHalfWidth: 1.1, seed: 12345);
            Check("Motivity block order is reproducible by seed and balanced as blind ABBA / BAAB",
                motivityXStage.Order.SequenceEqual(motivityXRepeat.Order)
                && motivityXStage.Candidates.Select(x => x.BlindLabel).SequenceEqual(motivityXRepeat.Candidates.Select(x => x.BlindLabel))
                && motivityXStage.Order.Count(x => x == 0) == 2
                && motivityXStage.Order.Count(x => x == 1) == 2
                && (motivityXStage.VisibleOrder == "ABBA" || motivityXStage.VisibleOrder == "BAAB"));
            var motivityYStage = RawAccelSyncTuningCore.CreateMotivityStage(
                tuningProfile, RawAccelSyncTuningAxis.Y, centre: 2.0, multiplicativeHalfWidth: 1.1, seed: 54321);
            Check("By Component Motivity Y candidates change only Y and preserve X",
                motivityYStage.Candidates[0].Profile.X.Motivity == tuningProfile.X.Motivity
                && motivityYStage.Candidates[1].Profile.X.Gamma == tuningProfile.X.Gamma
                && motivityYStage.Candidates[0].Profile.Y.Motivity == motivityYStage.Candidates[0].Motivity
                && motivityYStage.Candidates[1].Profile.Y.Motivity == motivityYStage.Candidates[1].Motivity
                && motivityYStage.Candidates.All(x => x.Profile.Y.Gain == tuningProfile.Y.Gain));
            var nearNeutralMotivityProfile = new RawAccelSyncProfile
            {
                Name = "Near-neutral Motivity fixture",
                Combined = false,
                X = RawAccelSyncAxis.Create(false, 1.00000001, 1, 5, 0.25),
                Y = RawAccelSyncAxis.Create(false, 1.5, 1, 5, 0.25),
            };
            var nearNeutralMotivityStage = RawAccelSyncTuningCore.CreateMotivityStage(
                nearNeutralMotivityProfile, RawAccelSyncTuningAxis.X, multiplicativeHalfWidth: 1.15, seed: 7);
            Check("Motivity search does not generate an almost-neutral lower candidate near the evaluator boundary",
                nearNeutralMotivityStage.Candidates[0].Motivity == nearNeutralMotivityProfile.X.Motivity
                && nearNeutralMotivityStage.Candidates[0].Motivity > RawAccelSyncTuningCore.MinimumEffectiveMotivityExclusive
                && nearNeutralMotivityStage.Candidates[1].Motivity > nearNeutralMotivityStage.Candidates[0].Motivity);
            var wholeProfile = new RawAccelSyncProfile
            {
                Name = "Whole fixture",
                Combined = true,
                X = RawAccelSyncAxis.Create(false, 1.5, 1, 5, 0.25),
                Y = RawAccelSyncAxis.Create(false, 1.5, 1, 5, 0.25),
            };
            bool rejectedWholeY = false;
            try
            {
                RawAccelSyncTuningCore.CreateMotivityStage(wholeProfile, RawAccelSyncTuningAxis.Y, seed: 9);
            }
            catch (InvalidOperationException) { rejectedWholeY = true; }
            var wholeXStage = RawAccelSyncTuningCore.CreateMotivityStage(wholeProfile, RawAccelSyncTuningAxis.X, seed: 9);
            Check("Whole mode permits only its shared X curve and rejects false independent Y tuning",
                rejectedWholeY
                && wholeXStage.Candidates.All(x =>
                    Math.Abs(x.Profile.X.Motivity - x.Profile.Y.Motivity) < 1e-12));
            var tuningObservations = new List<RawAccelSyncTuningBlockObservation>();
            for (int i = 0; i < 4; i++)
            {
                var planned = motivityXStage.GetBlock(i);
                var snapshot = RawAccelSyncTuningCore.CaptureBlockSnapshot(
                    motivityXStage, i, planned.Candidate.Profile, profileManuallyConfirmed: true);
                double score = planned.Condition == 0
                    ? (i % 2 == 0 ? 1.1 : 1.0)
                    : (i % 2 == 0 ? 0.2 : 0.1);
                tuningObservations.Add(new RawAccelSyncTuningBlockObservation
                {
                    BlockIndex = i,
                    CompositeScore = score,
                    Snapshot = snapshot,
                });
            }
            var motivityComparison = RawAccelSyncTuningCore.Compare(motivityXStage, tuningObservations);
            var motivityStageResult = RawAccelSyncTuningCore.ToResult(
                motivityXStage, tuningObservations, motivityComparison);
            var tuningTelemetry = new RawAccelSessionTelemetry();
            tuningTelemetry.SyncTuningStages.Add(motivityStageResult);
            using var tuningTelemetryJson = JsonDocument.Parse(JsonSerializer.Serialize(tuningTelemetry));
            var tuningStageJson = tuningTelemetryJson.RootElement.GetProperty("SyncTuningStages")[0];
            var tuningBlockJson = tuningStageJson.GetProperty("Blocks")[0];
            Check("Synchronous tuning stage and per-block profile snapshots round-trip into Raw Accel telemetry",
                tuningTelemetry.ToInfo().SyncTuningStageCount == 1
                && tuningStageJson.GetProperty("Blocks").GetArrayLength() == 4
                && tuningBlockJson.GetProperty("Snapshot").GetProperty("ActualProfileSnapshot")
                    .GetProperty("MotivityX").GetDouble()
                    == tuningBlockJson.GetProperty("Snapshot").GetProperty("ExpectedValue").GetDouble());
            Check("Motivity tuning requires matching manually-confirmed per-block snapshots and compares block means",
                tuningObservations.All(x => x.Snapshot.SettingsSnapshotMatchesCandidate
                    && x.Snapshot.ProfileManuallyConfirmed
                    && !x.Snapshot.ActiveDriverProfileVerified)
                && motivityComparison.Winner == 0
                && motivityComparison.TStatistic > 1
                && motivityComparison.CentreAfter < motivityComparison.CentreBefore
                && Math.Abs(motivityComparison.CentreAfter - 1.5 / Math.Sqrt(1.1)) < 1e-9
                && motivityStageResult.Blocks.Count == 4
                && motivityStageResult.Blocks.All(x => x.Snapshot.ActualProfileSnapshot.MotivityX
                    == x.Snapshot.ExpectedValue));
            bool rejectedUnconfirmedBlock = false;
            try
            {
                var first = motivityXStage.GetBlock(0);
                var unconfirmed = RawAccelSyncTuningCore.CaptureBlockSnapshot(
                    motivityXStage, 0, first.Candidate.Profile, profileManuallyConfirmed: false);
                var invalidObservations = tuningObservations.ToList();
                invalidObservations[0] = new RawAccelSyncTuningBlockObservation
                {
                    BlockIndex = 0,
                    CompositeScore = tuningObservations[0].CompositeScore,
                    Snapshot = unconfirmed,
                };
                RawAccelSyncTuningCore.Compare(motivityXStage, invalidObservations);
            }
            catch (InvalidOperationException) { rejectedUnconfirmedBlock = true; }
            bool rejectedWrongSettingsSnapshot = false;
            try
            {
                var wrongSnapshot = RawAccelSyncTuningCore.CaptureBlockSnapshot(
                    motivityXStage, 0, tuningProfile, profileManuallyConfirmed: true);
                var invalidObservations = tuningObservations.ToList();
                invalidObservations[0] = new RawAccelSyncTuningBlockObservation
                {
                    BlockIndex = 0,
                    CompositeScore = tuningObservations[0].CompositeScore,
                    Snapshot = wrongSnapshot,
                };
                RawAccelSyncTuningCore.Compare(motivityXStage, invalidObservations);
            }
            catch (InvalidOperationException) { rejectedWrongSettingsSnapshot = true; }
            Check("Motivity scoring rejects unconfirmed blocks and settings snapshots that do not match the candidate",
                rejectedUnconfirmedBlock && rejectedWrongSettingsSnapshot);

            var overshootGuidance = IssueGuidanceCatalog.Get("OVERSHOOT");
            var trackingGuidance = IssueGuidanceCatalog.Get("TRACK_BEHIND");
            var historicalGuidance = IssueGuidanceCatalog.Get("HESITATE");
            Check("Issues technical guidance covers current and historical findings with actionable steps",
                overshootGuidance != null && overshootGuidance.Mechanism.Length > 50 && overshootGuidance.Steps.Length >= 3
                && trackingGuidance != null && trackingGuidance.Mechanism.Contains("pursuit lag", StringComparison.OrdinalIgnoreCase)
                && trackingGuidance.Steps.Any(x => x.Contains("direction", StringComparison.OrdinalIgnoreCase))
                && historicalGuidance != null && historicalGuidance.Steps.Length >= 2);
            Check("Issues guidance lookup is case-insensitive and unknown codes remain unclassified",
                IssueGuidanceCatalog.Get("track_behind") == trackingGuidance
                && IssueGuidanceCatalog.Get("UNRECOGNIZED_FUTURE_CODE") == null);
            var nativeCrosshairSettings = new NativeCrosshairSettings
            {
                Name = "Test native",
                ColorR = 0.1f, ColorG = 0.8f, ColorB = 0.35f, ColorA = 0.9f,
                OutlineEnabled = true, OutlineThickness = 1.5f, OutlineOpacity = 0.6f,
                CenterDotEnabled = true, CenterDotSize = 3f, CenterDotOpacity = 0.75f,
                Inner = new NativeCrosshairLineSettings
                {
                    Show = true, Thickness = 2f, Length = 5f, LengthVertical = 7f, Gap = 2f, Opacity = 0.8f,
                },
                Outer = new NativeCrosshairLineSettings
                {
                    Show = true, Thickness = 1f, Length = 3f, LengthVertical = 4f, Gap = 11f, Opacity = 0.5f,
                },
            };
            var nativeCrosshairRuntime = nativeCrosshairSettings.ToRuntime();
            var noValorantProfile = new ValorantProfile { Found = false };
            var nativeEntries = CrosshairList.Build(noValorantProfile, null, null, nativeCrosshairSettings);
            var defaultNativePick = CrosshairList.Resolve(nativeEntries, noValorantProfile, new AppSettings
            {
                NativeCrosshair = nativeCrosshairSettings,
            });
            var builtinEntry = nativeEntries.FirstOrDefault(x => x.Source == CrosshairSource.BuiltIn);
            Check("ValTrainer built-in crosshair renders from local settings without any VALORANT profile",
                builtinEntry != null
                && nativeEntries.Count(x => x.Source == CrosshairSource.BuiltIn) == 1
                && defaultNativePick.Picked != null
                && nativeEntries[defaultNativePick.Current].Source == CrosshairSource.BuiltIn
                && nativeCrosshairRuntime.Name == "Test native"
                && Math.Abs(nativeCrosshairRuntime.Primary.Color.G - 0.8f) < 0.001f
                && nativeCrosshairRuntime.Primary.CenterDot
                && Math.Abs(nativeCrosshairRuntime.Primary.CenterDotSize - 3f) < 0.001f
                && Math.Abs(nativeCrosshairRuntime.Primary.Inner.Length - 5f) < 0.001f
                && Math.Abs(nativeCrosshairRuntime.Primary.Inner.LengthVertical - 7f) < 0.001f
                && Math.Abs(nativeCrosshairRuntime.Primary.Outer.Offset - 11f) < 0.001f);

            var explicitNativePickState = new AppSettings
            {
                NativeCrosshair = nativeCrosshairSettings,
                CrosshairChoice = new CrosshairChoice { Kind = "builtin" },
            };
            var explicitNativePick = CrosshairList.Resolve(nativeEntries, noValorantProfile, explicitNativePickState);
            CrosshairList.Apply(builtinEntry!, explicitNativePickState, noValorantProfile);
            Check("Built-in crosshair choice persists independently of VALORANT and the Crosshair Finder slot",
                explicitNativePick.Picked != null
                && nativeEntries[explicitNativePick.Current].Source == CrosshairSource.BuiltIn
                && explicitNativePickState.CrosshairChoice?.Kind == "builtin"
                && !explicitNativePickState.UseFinderCrosshair);

            var secondNativeProfile = nativeCrosshairSettings.Clone("Test native duplicate");
            var nativeProfileEntries = CrosshairList.BuildWithNativeProfiles(noValorantProfile, null, null,
                new[] { nativeCrosshairSettings, secondNativeProfile });
            var namedNativeState = new AppSettings
            {
                NativeCrosshair = nativeCrosshairSettings,
                NativeCrosshairProfiles = new List<NativeCrosshairSettings> { nativeCrosshairSettings, secondNativeProfile },
                CrosshairChoice = new CrosshairChoice { Kind = "builtin", NativeProfileId = secondNativeProfile.Id },
            };
            var namedNativeResolved = CrosshairList.Resolve(nativeProfileEntries, noValorantProfile, namedNativeState);
            var secondNativeEntry = nativeProfileEntries.FirstOrDefault(x =>
                x.Source == CrosshairSource.BuiltIn && x.NativeProfileId == secondNativeProfile.Id);
            CrosshairList.Apply(secondNativeEntry!, namedNativeState, noValorantProfile);
            Check("Named native crosshair profiles keep stable identities through selection, resolve and persistence",
                nativeProfileEntries.Count(x => x.Source == CrosshairSource.BuiltIn) == 2
                && secondNativeEntry != null
                && namedNativeResolved.Picked?.Name == "Test native duplicate"
                && nativeProfileEntries[namedNativeResolved.Current].NativeProfileId == secondNativeProfile.Id
                && namedNativeState.CrosshairChoice?.NativeProfileId == secondNativeProfile.Id
                && nativeProfileEntries.Any(x => x.NativeProfileId == nativeCrosshairSettings.Id));
            Check("Duplicating a native crosshair deeply copies appearance but creates a new identity",
                secondNativeProfile.Id != nativeCrosshairSettings.Id
                && secondNativeProfile.Inner != nativeCrosshairSettings.Inner
                && secondNativeProfile.Outer != nativeCrosshairSettings.Outer
                && Math.Abs(secondNativeProfile.ColorG - nativeCrosshairSettings.ColorG) < 0.001f
                && Math.Abs(secondNativeProfile.Outer.Gap - nativeCrosshairSettings.Outer.Gap) < 0.001f);
            Check("Legacy native crosshair settings remain the first profile when the named list is absent",
                namedNativeState.NativeCrosshairProfiles.Count == 2
                && nativeEntries[defaultNativePick.Current].Source == CrosshairSource.BuiltIn
                && CrosshairList.Resolve(nativeEntries, noValorantProfile, new AppSettings
                {
                    NativeCrosshair = nativeCrosshairSettings,
                    CrosshairChoice = new CrosshairChoice { Kind = "builtin" },
                }).Picked?.Name == nativeCrosshairSettings.Name);

            Check("Aim accuracy glossary distinguishes time-weighted target-hitbox inclusion from crosshair artwork overlap",
                RunMetricCatalog.TooltipForVisibleText("AIM ACCURACY")?.Contains("weighted by its elapsed time") == true
                && RunMetricCatalog.TooltipForVisibleText("AIM ACCURACY")?.Contains("not rasterized") == true);
            Check("Tracking lock glossary explains continuous streak and reacquisition boundaries",
                RunMetricCatalog.TooltipForVisibleText("Longest continuous lock")?.Contains("250 ms") == true
                && RunMetricCatalog.TooltipForVisibleText("Reacquisition")?.Contains("re-entries") == true);

            var accuracyFrames = new List<RunMetricFrame>
            {
                new() { T = 0.00f, FocusId = 7, TargetErrorRadii = 1.2f },
                new() { T = 0.05f, FocusId = 7, TargetErrorRadii = 0.5f },
                new() { T = 0.15f, FocusId = 7, TargetErrorRadii = 1.5f },
                new() { T = 0.20f, FocusId = 7, TargetErrorRadii = 0.8f },
                new() { T = 0.30f, FocusId = 7, TargetErrorRadii = 0.2f },
            };
            var flickAccuracy = AimAccuracyMetrics.Build(accuracyFrames, "flick");
            Check("Aim accuracy is time-weighted by real frame intervals rather than frame count",
                flickAccuracy.TaskKind == "target acquisition"
                && flickAccuracy.FocusIntervals == 4
                && Math.Abs(flickAccuracy.TargetObservedSeconds - 0.30f) < 0.001f
                && Math.Abs((flickAccuracy.OnTargetTimePercent ?? 0) - 66.6667f) < 0.02f
                && Math.Abs((flickAccuracy.CenterHalfRadiusTimePercent ?? 0) - 50f) < 0.02f);
            Check("Aim accuracy reports target acquisition delay, reacquisition and continuous lock streak",
                flickAccuracy.AcquiredTargets == 1
                && flickAccuracy.Reacquisitions == 1
                && Math.Abs((flickAccuracy.MeanAcquisitionDelayMilliseconds ?? 0) - 50f) < 0.2f
                && Math.Abs(flickAccuracy.LongestOnTargetStreakSeconds - 0.15f) < 0.001f);
            var trackingAccuracy = AimAccuracyMetrics.Build(accuracyFrames, "tracking");
            Check("Tracking accuracy is labelled separately and retains target pursuit continuity",
                trackingAccuracy.TaskKind == "tracking pursuit"
                && trackingAccuracy.OnTargetTimePercent == flickAccuracy.OnTargetTimePercent
                && trackingAccuracy.Reacquisitions == 1);
            var gapFrames = new List<RunMetricFrame>
            {
                new() { T = 0f, FocusId = 3, TargetErrorRadii = 0.2f },
                new() { T = 0.05f, FocusId = 3, TargetErrorRadii = 0.2f },
                new() { T = 0.80f, FocusId = 3, TargetErrorRadii = 0.2f },
                new() { T = 0.85f, FocusId = 3, TargetErrorRadii = 2f },
            };
            var gapAccuracy = AimAccuracyMetrics.Build(gapFrames, "tracking");
            Check("Aim accuracy excludes long frame gaps and breaks lock streaks instead of inventing on-target time",
                gapAccuracy.FocusIntervals == 2
                && gapAccuracy.InvalidIntervals == 1
                && Math.Abs(gapAccuracy.TargetObservedSeconds - 0.10f) < 0.001f
                && Math.Abs(gapAccuracy.OnTargetTimePercent.GetValueOrDefault() - 50f) < 0.02f
                && Math.Abs(gapAccuracy.LongestOnTargetStreakSeconds - 0.05f) < 0.001f);

            long now = Stopwatch.GetTimestamp();
            var session = new SessionAnalysisTelemetry
            {
                ModeKey = "sensfinder",
                ModeName = "Sens Finder",
                ModeCategory = "Coach",
                SessionKind = "sensfinder",
                StartedAtMonotonicTicks = now,
                StartedAtMonotonicTimestampNs = SessionAnalysisTelemetry.QpcToNanoseconds(now),
                ClockFrequencyHz = Stopwatch.Frequency,
                Dpi = 800,
                PollingRateHzConfigured = 1000,
                SensitivitySource = "Synthetic test sensitivity",
                UserSelectedRawAccelProfile = "Synthetic Synchronous",
                UserConfiguredRawAccelBaseSensitivity = 0.25f,
                UsesStandardRunHistory = false,
            };
            session.SetStartingSensitivity(0.25f);
            session.SetRawInputCaptureState("capturing",
                "Synthetic integration session; packet values are generated by the test.");

            // Synthetic paired streams exercise packet persistence, QPC-bin correlation and camera math.
            int[] dxValues = { 1, 2, -1, 3, 2, -3 };
            for (int i = 0; i < dxValues.Length; i++)
            {
                int dx = dxValues[i], dy = dx * 2;
                long ticks = now + (i + 1) * (Stopwatch.Frequency / 50);
                session.AddRawInputSample(new RawInputMouseSample
                {
                    Index = i,
                    MonotonicTimestampTicks = ticks,
                    MonotonicTimestampNs = SessionAnalysisTelemetry.QpcToNanoseconds(ticks),
                    TSeconds = (i + 1) * 0.02f,
                    DeviceHandle = 1,
                    DevicePath = @"\\?\HID#SYNTHETIC#TEST",
                    OutputDx = dx,
                    OutputDy = dy,
                    ForegroundProcessId = Environment.ProcessId,
                });
                double scale = 0.07 * 0.25;
                session.AddAppliedInputEvent(
                    timestampTicks: ticks, frameIndex: i, sessionTime: (i + 1) * 0.02f, gameState: 2,
                    dx: dx, dy: dy, currentSensitivity: 0.25f, zoomSensitivityMultiplier: 1f,
                    viewYawBefore: 0, viewPitchBefore: 0,
                    viewYaw: dx * (float)scale, viewPitch: -dy * (float)scale,
                    baseYawBefore: 0, basePitchBefore: 0,
                    baseYawAfter: dx * (float)scale, basePitchAfter: -dy * (float)scale,
                    viewZoom: 1);
            }

            session.AddEvent(0.01f, "sens_stage_start", 1, 1.4f, 0.25f);
            foreach (var (sens, one, two) in new[]
            {
                (0.24f, 0.92f, 0.95f),
                (0.25f, 0.90f, 1.10f),
                (0.26f, 0.89f, 0.94f),
                (0.22f, 0.40f, 0.50f),
            })
            {
                session.AddEvent(0.02f, "sens_block_performance", sens, one, sens);
                session.AddEvent(0.03f, "sens_block_performance", sens, two, sens);
            }
            session.AddFrame(new FrameSample
            {
                T = 0.01f,
                Yaw = 0,
                Pitch = 0,
                FocusId = 99,
                FocusYaw = 1,
                FocusPitch = 0,
                FocusRadius = 0.5f,
            }, 1f / 60f, 1f / 60f, 0.25f, 0.25f,
                triggerHeld: false, firePressed: false, adsHeld: false, crouching: false,
                grounded: true, alive: true, moveSpeedScale: 1, engineTimeScale: 1,
                monotonicTimestampTicks: now + Stopwatch.Frequency / 60);
            session.AddFrame(new FrameSample
            {
                T = 0.02f,
                Yaw = 0,
                Pitch = 0,
                FocusId = 99,
                FocusYaw = 1.5f,
                FocusPitch = 0,
                FocusRadius = 0.5f,
            }, 1f / 60f, 1f / 60f, 0.25f, 0.25f,
                triggerHeld: false, firePressed: false, adsHeld: false, crouching: false,
                grounded: true, alive: true, moveSpeedScale: 1, engineTimeScale: 1,
                monotonicTimestampTicks: now + Stopwatch.Frequency / 30);

            session.AddEvent(0.04f, "rawaccel_sensfinder_range", 0, 32, 0.425f);
            session.AddEvent(0.04f, "rawaccel_sensfinder_base_range", 0.31f, 0.78f, 0.425f);
            session.AddEvent(0.04f, "rawaccel_sensfinder_initial_base_range", 0.36f, 0.62f, 0.425f);
            session.Complete("calibration_completed", null, 0.02f,
                isPractice: false, isRealRun: true, score: 0, shots: 0, hits: 0, kills: 0, deaths: 0,
                resultLines: Array.Empty<(string Label, string Value)>());

            Console.WriteLine("[native-session-e2e] phase: analyze");
            var report = NativeSessionAnalyzer.Analyze(session);
            Console.WriteLine("[native-session-e2e] phase: analyze complete");
            Check("synthetic capture streams correlate and validate camera transform",
                report.DataQuality.RawInputEventCount == dxValues.Length
                && report.StreamCorrelation.Available
                && report.StreamCorrelation.SharedBins >= 5
                && report.CameraResponse.TransformConsistent == true);
            Check("Sens Finder report preserves the Base Sens, DPI, polling and Raw Accel profile snapshot",
                Math.Abs(report.StartingSensitivity - 0.25f) < 0.00001f
                && report.Dpi == 800
                && report.PollingRateHzConfigured == 1000
                && report.SensitivitySource == "Synthetic test sensitivity"
                && report.UserSelectedRawAccelProfile == "Synthetic Synchronous"
                && report.UserConfiguredRawAccelBaseSensitivity == 0.25f);
            Check("native analyzer builds the Sens Finder near-best candidate band",
                report.SensFinderPerformance is { Candidates.Count: 4, HasCompetitiveRange: true }
                && Math.Abs(report.SensFinderPerformance.BestObservedSensitivity - 0.25f) < 0.0005f);

            var hybridRange = RawAccelSfBaseSensRange.For(RawAccelSfStyle.Hybrid, 0, 800);
            var wristRange = RawAccelSfBaseSensRange.For(RawAccelSfStyle.Wrist, 0, 800);
            var armRange = RawAccelSfBaseSensRange.For(RawAccelSfStyle.Arm, 0, 800);
            var padRange = RawAccelSfBaseSensRange.For(RawAccelSfStyle.Hybrid, 25, 800);
            float rawStart = hybridRange.StartCentre(0.4f);
            float rawCentre = hybridRange.StepCentre(rawStart, 1.4f);
            float rawLow = hybridRange.Tested(rawCentre / 1.4f);
            float rawHigh = hybridRange.Tested(rawCentre * 1.4f);
            float wristStart = wristRange.StartCentre(0.4f);
            float wristCentre = wristRange.StepCentre(wristStart, 1.4f);
            float wristLow = wristRange.Tested(wristCentre / 1.4f);
            float wristHigh = wristRange.Tested(wristCentre * 1.4f);
            Check("Raw Accel search stays in the Base Sens domain and honours Wrist / Hybrid / Arm / pad bounds",
                rawLow >= hybridRange.MinBaseSens - 0.00001f
                && rawHigh <= hybridRange.MaxBaseSens + 0.00001f
                && rawLow >= SensInput.Min && rawHigh <= SensInput.Max
                && wristRange.Strict
                && wristLow >= wristRange.MinBaseSens - 0.00001f
                && wristHigh <= wristRange.MaxBaseSens + 0.00001f
                && armRange.Strict
                && wristRange.MinBaseSens > armRange.MinBaseSens
                && padRange.Strict
                && padRange.MinBaseSens > hybridRange.MinBaseSens
                && padRange.PadCm == 25
                && Math.Abs(rawLow * rawHigh - rawCentre * rawCentre) < 0.0001f
                && Math.Abs(wristLow * wristHigh - wristCentre * wristCentre) < 0.0001f);

            var rawEvents = new List<SessionAnalysisEvent>();
            int rawIndex = 0;
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_sens_stage_start", A = 1, B = 1.4f });
            foreach (var (sens, one, two) in new[]
            {
                (0.24f, 0.92f, 0.95f),
                (0.25f, 0.90f, 1.10f),
                (0.26f, 0.89f, 0.94f),
                (0.22f, 0.40f, 0.50f),
            })
            {
                rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_block_performance", A = sens, B = one, CurrentSensitivity = sens });
                rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_block_performance", A = sens, B = two, CurrentSensitivity = sens });
            }
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_flick_identity", A = 101, B = 1, CurrentSensitivity = 0.25f, T = 0.10f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_flick", B = 45, CurrentSensitivity = 0.25f, T = 0.20f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_identity", A = 102, B = 1, CurrentSensitivity = 0.25f, T = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro", B = -1, CurrentSensitivity = 0.25f, T = 0.35f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_detail", A = 102, B = 1, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_overshoot", A = 102, B = 0, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_undershoot", A = 102, B = 1, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_exits", A = 102, B = 2, CurrentSensitivity = 0.25f });
            // A second scored micro trial is deliberately unclassifiable; it contributes to exits but not the undershoot denominator.
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_identity", A = 103, B = 1, CurrentSensitivity = 0.25f, T = 0.36f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro", B = -1, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_detail", A = 103, B = 1, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_overshoot", A = 103, B = 0, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_undershoot", A = 103, B = -1, CurrentSensitivity = 0.25f });
            rawEvents.Add(new SessionAnalysisEvent { Index = rawIndex++, Kind = "rawaccel_micro_exits", A = 103, B = 1, CurrentSensitivity = 0.25f });
            var replayFrames = new List<SessionAnalysisFrame>
            {
                new() { T = 0.11f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
                new() { T = 0.15f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
                new() { T = 0.19f, TrialSensitivity = 0.25f, FocusId = 101, FocusYaw = -1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
                new() { T = 0.26f, TrialSensitivity = 0.25f, FocusId = 102, FocusYaw = 4f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 4f },
                new() { T = 0.30f, TrialSensitivity = 0.25f, FocusId = 102, FocusYaw = 2f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 2f },
                new() { T = 0.34f, TrialSensitivity = 0.25f, FocusId = 102, FocusYaw = 1f, FocusPitch = 0f, FocusRadiusDeg = 0.5f, TargetErrorDeg = 1f },
            };
            var rawReport = NativeSensFinderAnalyzer.Analyze(rawEvents, replayFrames, 800, rawAccelMode: true);
            Check("Raw Accel Native report omits cm/360 for every Base Sens candidate",
                rawReport is { IsRawAccel: true, UsesBaselineCm360: false, Candidates.Count: 4 }
                && rawReport.Candidates.All(x => x.BaselineCm360 == null)
                && !rawReport.Status.Contains("cm/360", StringComparison.OrdinalIgnoreCase));
            var replayCandidate = rawReport?.Candidates.FirstOrDefault(x => Math.Abs(x.Sensitivity - 0.25f) < 0.0005f);
            Check("Sens Finder replay path classifies flick overshoot and micro undershoot per candidate",
                replayCandidate is { FlickReplayOvershoots: 1, FlickReplayUndershoots: 0,
                    MicroReplayOvershoots: 0, MicroReplayUndershoots: 1, ReplayFramesAnalyzed: 6,
                    ReplayStartTimeSeconds: not null }
                && Math.Abs(replayCandidate.ReplayStartTimeSeconds!.Value - 0.11) < 0.0001
                && replayCandidate.MedianFlickOvershootDegrees > 0
                && replayCandidate.MedianMicroUndershootDegrees > 0);
            Check("Raw Accel candidate history counts classified micro undershoots and exits separately",
                replayCandidate is
                {
                    MicroTrials: 2,
                    MicroUndershoots: 1,
                    MicroUndershootSamples: 1,
                    MicroOvershoots: 0,
                    MicroExits: 3,
                });
            Check("Standard and Raw Accel Sens Finder both request full 3D Rewind",
                ReplayFile.SupportFor("sensfinder") == ReplaySupport.Full
                && ReplayFile.SupportFor("rawaccel_sensfinder") == ReplaySupport.Full);

            // Raw Accel official-curve regression: Jump + Synchronous, LEGACY + GAIN, Whole / By Component,
            // Domain / Range, output ratios, and all three stateful EMA filters.
            var jumpLegacyX = new RawAccelSettingsService.Axis(
                Mode: "jump", GainEnabled: false, CapMode: "output", InputOffset: 0, OutputOffset: 0,
                JumpInput: 5, JumpOutput: 2, Smooth: 0, Acceleration: null, DecayRate: null,
                Gamma: null, Motivity: null, ExponentClassic: null, Scale: null, ExponentPower: null,
                Limit: null, SyncSpeed: null, LutPointCount: null);
            var jumpGainY = new RawAccelSettingsService.Axis(
                Mode: "jump", GainEnabled: true, CapMode: "output", InputOffset: 0, OutputOffset: 0,
                JumpInput: 5, JumpOutput: 4, Smooth: 1, Acceleration: null, DecayRate: null,
                Gamma: null, Motivity: null, ExponentClassic: null, Scale: null, ExponentPower: null,
                Limit: null, SyncSpeed: null, LutPointCount: null);
            var jumpProfile = new RawAccelSettingsService.Profile(
                Name: "Jump formula check", Horizontal: jumpLegacyX, Vertical: jumpGainY,
                OutputDpi: 1000, YxOutputDpiRatio: 1, LrOutputDpiRatio: 1, UdOutputDpiRatio: 1,
                DomainX: 1, DomainY: 1, RangeX: 1, RangeY: 1, CombinedInput: false, LpNorm: 2,
                InputHalfLifeMs: 0, ScaleHalfLifeMs: 0, OutputHalfLifeMs: 0,
                RotationDegrees: 0, AngleSnappingDegrees: 0, InputSpeedCap: 0);
            Check("Raw Accel Jump LEGACY has the expected low/high plateau and smooth midpoint",
                Math.Abs(RawAccelCurveMath.EvaluateJump(4.99, 5, 2, 0, gain: false) - 1) < 1e-9
                && Math.Abs(RawAccelCurveMath.EvaluateJump(5, 5, 2, 1, gain: false) - 1.5) < 1e-9
                && Math.Abs(RawAccelCurveMath.EvaluateJump(6, 5, 2, 0, gain: false) - 2) < 1e-9);
            Check("Raw Accel Jump GAIN integrates the curve and approaches the configured high-speed output",
                Math.Abs(RawAccelCurveMath.EvaluateJump(10, 5, 2, 0, gain: true) - 1.5) < 1e-9
                && Math.Abs(RawAccelCurveMath.EvaluateJump(100000, 5, 2, 1, gain: true) - 2) < 0.001);

            // ValTrainer intentionally evaluates only theoretical curve multipliers. It does not emulate
            // the external driver's packet processor or produce transformed mouse movement.
            var jumpXCurve = RawAccelCurveMath.EvaluateAxis(jumpProfile, vertical: false,
                domainWeightedInputSpeed: 10, rangeWeight: 1);
            var jumpYCurve = RawAccelCurveMath.EvaluateAxis(jumpProfile, vertical: true,
                domainWeightedInputSpeed: 10, rangeWeight: 1);
            Check("Raw Accel By Component analysis evaluates independent Jump X/Y theoretical multipliers",
                jumpXCurve.Supported && jumpYCurve.Supported
                && Math.Abs(jumpXCurve.RangeAdjustedMultiplier - 2) < 1e-9
                && jumpYCurve.RangeAdjustedMultiplier > 1
                && jumpXCurve.Mode == "jump" && jumpYCurve.Mode == "jump");

            var jumpWholeProfile = jumpProfile with { CombinedInput = true };
            var wholeCurve = RawAccelCurveMath.EvaluateAxis(jumpWholeProfile, vertical: true,
                domainWeightedInputSpeed: 10, rangeWeight: 1);
            Check("Raw Accel Whole mode analysis uses the shared horizontal curve for the complete-vector speed",
                wholeCurve.Supported && Math.Abs(wholeCurve.RangeAdjustedMultiplier - 2) < 1e-9);

            // Keep direct theoretical Synchronous curve coverage after removing the packet processor.
            var syncLegacy = new RawAccelSettingsService.Axis(
                Mode: "synchronous", GainEnabled: false, CapMode: "output", InputOffset: 0, OutputOffset: 0,
                JumpInput: null, JumpOutput: null, Smooth: 0, Acceleration: null, DecayRate: null,
                Gamma: 1, Motivity: 2, ExponentClassic: null, Scale: null, ExponentPower: null,
                Limit: null, SyncSpeed: 5, LutPointCount: null);
            var syncGain = syncLegacy with { GainEnabled = true, Motivity = 1.8, Gamma = 0.9, SyncSpeed = 4 };
            var syncProfile = jumpProfile with
            {
                Name = "Synchronous formula check",
                Horizontal = syncLegacy,
                Vertical = syncGain,
                CombinedInput = false,
                InputHalfLifeMs = 1,
                ScaleHalfLifeMs = 1,
                OutputHalfLifeMs = 1,
            };

            var syncXCurve = RawAccelCurveMath.EvaluateAxis(syncProfile, vertical: false,
                domainWeightedInputSpeed: 5, rangeWeight: 1);
            var syncYCurve = RawAccelCurveMath.EvaluateAxis(syncProfile, vertical: true,
                domainWeightedInputSpeed: 4, rangeWeight: 1);
            Check("Raw Accel Synchronous theoretical X/Y multipliers remain finite without processing packets",
                syncXCurve.Supported && syncYCurve.Supported
                && double.IsFinite(syncXCurve.RangeAdjustedMultiplier)
                && double.IsFinite(syncYCurve.RangeAdjustedMultiplier)
                && Math.Abs(syncXCurve.RangeAdjustedMultiplier - 1) < 1e-9);

            var deviceScaledProfile = jumpProfile with
            {
                OutputDpi = 1500,
                YxOutputDpiRatio = 2,
                UdOutputDpiRatio = 3,
                RangeY = 2,
                DomainY = 2,
            };
            var expectedCurveY = RawAccelCurveMath.EvaluateJump(20, 5, 4, 1, gain: true);
            var expectedRangeMultiplierY = 1 + (expectedCurveY - 1) * 2;
            var deviceScaledCurve = RawAccelCurveMath.EvaluateAxis(deviceScaledProfile, vertical: true,
                domainWeightedInputSpeed: 20, rangeWeight: 2);
            Check("Raw Accel analysis applies supplied Domain-weighted speed and Range only to the theoretical multiplier",
                deviceScaledCurve.Supported
                && Math.Abs(deviceScaledCurve.InputSpeed - 20) < 1e-9
                && Math.Abs(deviceScaledCurve.RangeAdjustedMultiplier - expectedRangeMultiplierY) < 1e-9);
            Check("Driver output-DPI and directional ratios remain imported profile metadata, not game movement transforms",
                deviceScaledProfile.OutputDpi == 1500
                && deviceScaledProfile.YxOutputDpiRatio == 2
                && deviceScaledProfile.UdOutputDpiRatio == 3);

            const string profileModeFixture = """
            {
              "version": "test",
              "profiles": [
                {
                  "name": "Whole Sync",
                  "Input speed calculation parameters": {
                    "Whole/combined accel (set false for 'by component' mode)": true,
                    "lpNorm": 2
                  },
                  "Whole or horizontal accel parameters": {
                    "mode": "synchronous",
                    "Gain / Velocity": true,
                    "gamma": 1.0,
                    "motivity": 1.5,
                    "syncSpeed": 2.5,
                    "smooth": 1.0
                  },
                  "Vertical accel parameters": {
                    "mode": "jump",
                    "Gain / Velocity": false,
                    "Cap mode": "output",
                    "Cap / Jump": { "x": 4.0, "y": 2.0 },
                    "smooth": 0.25
                  }
                },
                {
                  "name": "By Component Jump",
                  "Input speed calculation parameters": {
                    "Whole/combined accel (set false for 'by component' mode)": false,
                    "lpNorm": 2
                  },
                  "Whole or horizontal accel parameters": {
                    "mode": "jump",
                    "Gain / Velocity": false,
                    "Cap mode": "output",
                    "Cap / Jump": { "x": 5.0, "y": 2.0 },
                    "smooth": 0.0
                  },
                  "Vertical accel parameters": { "mode": "noaccel" }
                },
                {
                  "name": "Mixed X Sync Y Jump",
                  "Input speed calculation parameters": {
                    "Whole/combined accel (set false for 'by component' mode)": false,
                    "lpNorm": 2
                  },
                  "Whole or horizontal accel parameters": {
                    "mode": "synchronous",
                    "Gain / Velocity": false,
                    "gamma": 0.8,
                    "motivity": 1.7,
                    "syncSpeed": 3.5,
                    "smooth": 0.2
                  },
                  "Vertical accel parameters": {
                    "mode": "jump",
                    "Gain / Velocity": true,
                    "Cap mode": "output",
                    "Cap / Jump": { "x": 6.0, "y": 3.0 },
                    "smooth": 0.5
                  }
                }
              ],
              "devices": [
                {
                  "name": "Primary mouse",
                  "id": "HID\\VID_1234&PID_5678",
                  "profile": "Whole Sync",
                  "config": { "disable": false }
                }
              ]
            }
            """;
            var parsedModeProfiles = RawAccelSettingsService.ParseProfiles(profileModeFixture);
            var wholeSyncImported = RawAccelSyncProfile.FromSettingsProfile(parsedModeProfiles[0]);
            var componentJumpImported = RawAccelSyncProfile.FromSettingsProfile(parsedModeProfiles[1]);
            var mixedImported = RawAccelSyncProfile.FromSettingsProfile(parsedModeProfiles[2]);
            Check("Raw Accel parser detects Whole / Combined Synchronous mode and ignores unused Vertical Jump",
                parsedModeProfiles.Count == 3
                && parsedModeProfiles[0].CombinedInput == true
                && wholeSyncImported.Combined
                && wholeSyncImported.X.Mode == "synchronous"
                && wholeSyncImported.Y.Mode == "synchronous"
                && wholeSyncImported.X.Gain
                && Math.Abs(wholeSyncImported.X.Gamma - 1.0) < 1e-9
                && Math.Abs(wholeSyncImported.X.Motivity - 1.5) < 1e-9
                && Math.Abs(wholeSyncImported.X.SyncSpeed - 2.5) < 1e-9
                && Math.Abs(wholeSyncImported.X.Smooth - 1.0) < 1e-9);
            Check("Raw Accel parser detects By Component Jump X and No Accel Y without leaking Sync values",
                !componentJumpImported.Combined
                && componentJumpImported.X.Mode == "jump"
                && componentJumpImported.Y.Mode == "noaccel"
                && Math.Abs(componentJumpImported.X.JumpInput - 5) < 1e-9
                && Math.Abs(componentJumpImported.X.JumpOutput - 2) < 1e-9
                && componentJumpImported.X.Motivity == 0
                && componentJumpImported.X.Gamma == 0
                && componentJumpImported.X.SyncSpeed == 0
                && componentJumpImported.EvaluateAxisMultiplier(6, vertical: true) == 1);
            Check("Raw Accel parser supports independent Synchronous X and Jump Y modes",
                !mixedImported.Combined
                && mixedImported.X.Mode == "synchronous"
                && mixedImported.Y.Mode == "jump"
                && Math.Abs(mixedImported.X.SyncSpeed - 3.5) < 1e-9
                && Math.Abs(mixedImported.Y.JumpInput - 6) < 1e-9
                && Math.Abs(mixedImported.Y.JumpOutput - 3) < 1e-9
                && mixedImported.EvaluateAxisMultiplier(7, vertical: true) > 1);

            var assignedProfileState = new RawAccelSettingsService.State(
                new RawAccelSettingsService.Discovery("synthetic-settings.json", true, "test fixture", null, null, null, false, "test"),
                "valid", "test", false, true, 1000, 1000, parsedModeProfiles,
                new[]
                {
                    new RawAccelSettingsService.Device("Primary mouse", @"HID\VID_1234&PID_5678", "Whole Sync", false, 800, 1000),
                }, null);
            var assigned = assignedProfileState.ResolveSelectedProfile("By Component Jump");
            var ambiguousState = assignedProfileState with
            {
                Devices = new[]
                {
                    new RawAccelSettingsService.Device("Primary mouse", @"HID\VID_1234", "Whole Sync", false, 800, 1000),
                    new RawAccelSettingsService.Device("Secondary mouse", @"HID\VID_9999", "By Component Jump", false, 1600, 1000),
                },
            };
            var ambiguous = ambiguousState.ResolveSelectedProfile(null);
            var explicitAssigned = ambiguousState.ResolveSelectedProfile("By Component Jump");
            Check("Raw Accel profile resolution prefers a single enabled device assignment over stale ValTrainer selection",
                assigned.Profile?.Name == "Whole Sync"
                && assigned.Device?.Name == "Primary mouse"
                && assigned.Source.Contains("device assignment", StringComparison.OrdinalIgnoreCase));
            Check("Raw Accel profile resolution refuses ambiguous multiple-device assignment but accepts an explicit assigned profile",
                ambiguous.Profile == null
                && ambiguous.Source.StartsWith("ambiguous", StringComparison.OrdinalIgnoreCase)
                && explicitAssigned.Profile?.Name == "By Component Jump");

            var unsupportedAxis = RawAccelSyncAxis.FromSettingsAxis(
                new RawAccelSettingsService.Axis("classic", false, null, null, null,
                    null, null, null, 1, 1, null, null, 2, 1, 2, 10, null, null));
            var unsupportedProfile = new RawAccelSyncProfile
            {
                Name = "Unsupported curve fixture",
                Combined = true,
                X = unsupportedAxis,
                Y = unsupportedAxis,
            };
            var unsupportedTelemetry = RawAccelSessionTelemetry.Create(unsupportedProfile, 0.4f, 800, 1000);
            Check("Unsupported Raw Accel curve modes remain explicit and never serialize NaN theoretical multipliers",
                unsupportedTelemetry.TheoreticalCurve.Count == 97
                && unsupportedTelemetry.TheoreticalCurve.All(x =>
                    double.IsFinite(x.HorizontalMultiplier) && double.IsFinite(x.VerticalMultiplier)
                    && !x.HorizontalSupported && !x.VerticalSupported));

            var profileForCheck = new RawAccelSyncProfile
            {
                Name = "Synthetic Synchronous",
                Combined = false,
                DomainX = 1.25,
                DomainY = 0.8,
                RangeX = 0.9,
                RangeY = 0.7,
                OutputDpi = 1600,
                X = new RawAccelSyncAxis { Enabled = true, Motivity = 1.7, Gamma = 0.85, SyncSpeed = 4.5, Smooth = 0.12 },
                Y = new RawAccelSyncAxis { Enabled = true, Motivity = 1.4, Gamma = 1.1, SyncSpeed = 5.5, Smooth = 0.08, Gain = true },
            };
            var rawTelemetry = RawAccelSessionTelemetry.Create(profileForCheck, 0.425f, 1600, 1000);
            rawTelemetry.MousepadWidthCm = 122f;
            rawTelemetry.MousepadHeightCm = 61f;
            rawTelemetry.Playstyle = "Hybrid";
            rawTelemetry.SearchResult = new RawAccelSensFinderResult
            {
                StartingBaseSens = 0.425f,
                RecommendedBaseSens = 0.46f,
                BestObservedBaseSens = 0.46f,
                NearBestRangeMinBaseSens = 0.43f,
                NearBestRangeMaxBaseSens = 0.48f,
                Confidence = "High",
                AimingStyle = "Hybrid",
                MousepadWidthCm = 122f,
                MousepadHeightCm = 61f,
                BaseSensRangePadCm = 32,
                MinimumBaseSens = 0.31f,
                MaximumBaseSens = 0.78f,
                InitialMinimumBaseSens = 0.36f,
                InitialMaximumBaseSens = 0.62f,
            };
            Check("Raw Accel telemetry captures global playstyle, physical mousepad and separate Base Sens search width",
                rawTelemetry.SearchResult.AimingStyle == "Hybrid"
                && rawTelemetry.SearchResult.MousepadWidthCm == 122f
                && rawTelemetry.SearchResult.MousepadHeightCm == 61f
                && rawTelemetry.SearchResult.BaseSensRangePadCm == 32
                && Math.Abs(rawTelemetry.MousepadWidthCm - 122f) < 0.001f
                && Math.Abs(rawTelemetry.MousepadHeightCm - 61f) < 0.001f
                && rawTelemetry.Playstyle == "Hybrid"
                && rawTelemetry.SearchResult.MinimumBaseSens == 0.31f
                && rawTelemetry.SearchResult.MaximumBaseSens == 0.78f);
            Check("Raw Accel glossary explains game-space Micro undershoot provenance",
                RunMetricCatalog.TooltipForVisibleText("RAW ACCEL MICRO UNDER")?.Contains("not physical hand movement") == true
                && RunMetricCatalog.TooltipForVisibleText("MICRO UNDERSHOOT")?.Contains("pre-driver input") == true);
            Check("Raw Accel glossary marks ExtraInformation as an unverified candidate",
                RunMetricCatalog.TooltipForVisibleText("Extra Information candidate")?.Contains("unverified") == true);
            Check("Raw Accel glossary separates game-observed movement from pre-driver HID",
                RunMetricCatalog.TooltipForVisibleText("Applied movement")?.Contains("pre-driver physical hand movement") == true);
            Check("Raw Accel glossary distinguishes configured polling from measured polling",
                RunMetricCatalog.TooltipForVisibleText("Polling Hz configured")?.Contains("not a live measurement") == true);

            Check("Raw Accel telemetry captures Base Sens, DPI and the selected Synchronous profile values",
                Math.Abs(rawTelemetry.StartingBaseSens - 0.425f) < 0.00001f
                && rawTelemetry.Dpi == 1600
                && rawTelemetry.Profile.Name == profileForCheck.Name
                && Math.Abs(rawTelemetry.Profile.MotivityX - 1.7) < 0.00001
                && Math.Abs(rawTelemetry.Profile.GammaY - 1.1) < 0.00001
                && Math.Abs(rawTelemetry.Profile.SyncSpeedY - 5.5) < 0.00001
                && Math.Abs(rawTelemetry.Profile.DomainX - 1.25) < 0.00001
                && Math.Abs(rawTelemetry.Profile.OutputDpi - 1600) < 0.00001);

            rawTelemetry.AppliedMovement.Add(new RawAccelAppliedSample
            {
                T = 0.25f, Task = "flick", BaseSens = 0.425f, TargetId = 7,
                AppliedDx = 3, AppliedDy = -2, AppliedDeltaMagnitude = (float)Math.Sqrt(13),
                AppliedDeltaMagnitudePerSecond = (float)(Math.Sqrt(13) * 1000),
            });
            rawTelemetry.Events.Add(new RawAccelEvent { T = 0.25f, Kind = "flick_start", A = 7, B = 0.42f });
            rawTelemetry.Blocks.Add(new RawAccelBlockResult
            {
                BlockIndex = 0, StageIndex = 1, BlindLabel = "A", BaseSens = 0.425f,
                FlickSamples = 1, Score = 1.1,
            });
            rawTelemetry.Trials.Add(new RawAccelTrialResult
            {
                Task = "flick", TargetId = 7, StageIndex = 1, BlockIndex = 0,
                BaseSens = 0.425f, Hit = true, Scored = true,
            });
            rawTelemetry.Trials.Add(new RawAccelTrialResult
            {
                Task = "micro", TargetId = 8, StageIndex = 1, BlockIndex = 0,
                BaseSens = 0.46f, MovementTimeSeconds = 0.18f,
                ErrorInTargetRadii = 0.2f, Hit = false, Scored = true,
                MissesBeforeHit = 1, Overshot = false, Undershot = true, Exits = 2,
            });
            rawTelemetry.Trials.Add(new RawAccelTrialResult
            {
                Task = "micro", TargetId = 9, StageIndex = 1, BlockIndex = 0,
                BaseSens = 0.425f, MovementTimeSeconds = 0.16f, SettleMilliseconds = 64f,
                ErrorInTargetRadii = 0.1f, Hit = true, Scored = true, Undershot = false,
            });
            var archiveEntry = RawAccelSensHistoryEntry.FromFile("synthetic-rawaccel.ratt.json", rawTelemetry);
            Check("Raw Accel history archive keeps per-session outcomes and classifiable micro undershoot denominators",
                archiveEntry.FlickTrials == 1 && archiveEntry.FlickHits == 1
                && archiveEntry.MicroTrials == 2 && archiveEntry.MicroHits == 1
                && archiveEntry.MicroUndershoots == 1 && archiveEntry.MicroUndershootSamples == 2
                && archiveEntry.MicroUndershootRatePercent == 50
                && archiveEntry.MicroExits == 2
                && archiveEntry.MeanMicroSettleMs == 64);
            rawTelemetry.Stages.Add(new RawAccelStageResult
            {
                Step = 1, Sens0 = 0.425f, Sens1 = 0.46f, Winner = 1,
            });
            rawTelemetry.Comparison = new RawAccelComparisonResult
            {
                SensA = 0.425f, SensB = 0.46f, SuggestedBaseSens = 0.46f, Winner = 1, Confidence = "High",
            };

            // Exercise Sens Finder's results-screen save followed by GameSession finalization. Both saves
            // must update one sidecar and preserve the common Replay SessionId.
            rawTelemetry.SessionId = "rawaccel-sensfinder-session";
            rawTelemetry.ModeName = "Sens Finder with Raw Accel";
            rawTelemetry.ModeCategory = "Raw Accel";
            rawTelemetry.SessionKind = "rawaccel_sensfinder";
            rawTelemetry.RunStatus = "running";
            string? partialRawTelemetryFile = rawTelemetry.Save();
            rawTelemetry.RunStatus = "completed";
            rawTelemetry.DurationSeconds = 12.5f;
            rawTelemetry.EndedUtc = DateTimeOffset.UtcNow;
            string? rawTelemetryFile = rawTelemetry.Save();
            bool specializedFinalizationPassed = false;
            if (rawTelemetryFile != null)
            {
                using var finalizedJson = JsonDocument.Parse(File.ReadAllText(rawTelemetryFile));
                specializedFinalizationPassed = partialRawTelemetryFile == rawTelemetryFile
                    && finalizedJson.RootElement.GetProperty("SessionId").GetString() == "rawaccel-sensfinder-session"
                    && finalizedJson.RootElement.GetProperty("RunStatus").GetString() == "completed"
                    && Math.Abs(finalizedJson.RootElement.GetProperty("DurationSeconds").GetSingle() - 12.5f) < 0.0001f;
            }
            Check("Sens Finder finalization overwrites its partial sidecar and records the shared SessionId / final status",
                specializedFinalizationPassed);

            // Exercise the new .ratt.json -> Replay .metrics.json -> Coach / Issues overview path.
            var runProfile = jumpProfile with
            {
                Name = profileForCheck.Name,
                Horizontal = syncLegacy,
                Vertical = syncGain,
                OutputDpi = 1600,
                DomainX = 1.25,
                DomainY = 0.8,
                RangeX = 0.9,
                RangeY = 0.7,
                CombinedInput = false,
            };
            var metricsRun = new RunTelemetry
            {
                SessionId = "rawaccel-sensfinder-session",
                Mode = "rawaccel_sensfinder",
                Sens = 0.425f,
                Dpi = 1600,
                RawAccelProfile = runProfile,
                RawAccelTelemetryFile = rawTelemetryFile,
                RawAccelRunTelemetry = rawTelemetry.ToInfo(),
            };
            metricsRun.Frames.Add(new FrameSample
            {
                T = 0f, FocusId = 41, FocusYaw = 0.8f, FocusPitch = 0f, FocusRadius = 0.5f,
            });
            metricsRun.Frames.Add(new FrameSample
            {
                T = 0.05f, FocusId = 41, FocusYaw = 0.2f, FocusPitch = 0f, FocusRadius = 0.5f,
            });
            metricsRun.Frames.Add(new FrameSample
            {
                T = 0.10f, FocusId = 41, FocusYaw = 0.1f, FocusPitch = 0f, FocusRadius = 0.5f,
            });
            var inMemoryAccuracy = AimAccuracyMetrics.Build(
                metricsRun.Frames.Select(frame => new RunMetricFrame
                {
                    T = frame.T,
                    FocusId = frame.FocusId,
                    TargetErrorRadii = frame.FocusRadius > 0 ? frame.FocusErr / frame.FocusRadius : null,
                }).ToList(), metricsRun.Mode);
            Check("Raw Accel Replay aim accuracy uses recorded target geometry and frame timestamps",
                inMemoryAccuracy.OnTargetTimePercent == 100
                && inMemoryAccuracy.FocusIntervals == 2
                && inMemoryAccuracy.TaskKind == "target acquisition");

            string rawAccelReplayFile = metricsRun.Save(Paths.DataDir);
            var metricsReport = RunMetricsStore.Build(metricsRun, replayFile: rawAccelReplayFile);
            bool metricsSaved = rawTelemetryFile != null && RunMetricsStore.Save(metricsReport, rawAccelReplayFile) != null;
            var persistedMetrics = metricsSaved ? RunMetricsStore.Load(rawAccelReplayFile) : null;
            var persistedOverview = metricsSaved ? RunMetricsStore.LoadOverview(rawAccelReplayFile) : null;
            Check("Replay metrics absorb every Raw Accel Sens Finder payload from the .ratt.json sidecar",
                persistedMetrics?.RawAccelSensFinderProfile?.Name == profileForCheck.Name
                && persistedMetrics.RawAccelSensFinderCurve.Count == rawTelemetry.TheoreticalCurve.Count
                && persistedMetrics.RawAccelAppliedMovement.Count == 1
                && persistedMetrics.RawAccelEvents.Count == 1
                && persistedMetrics.RawAccelBlocks.Count == 1
                && persistedMetrics.RawAccelTrials.Count == 3
                && persistedMetrics.RawAccelStages.Count == 1
                && persistedMetrics.RawAccelSearchResult?.RecommendedBaseSens == 0.46f
                && persistedMetrics.RawAccelComparison?.Winner == 1
                && persistedMetrics.RawAccelTheoreticalCurve.Count > 0
                && persistedMetrics.AimAccuracy.OnTargetTimePercent == 100
                && persistedMetrics.AimAccuracy.FocusIntervals == 2);
            Check("Coach / Issues overview reads persisted Raw Accel profile and Base Sens outcome",
                persistedOverview?.RawAccelProfile?.Name == profileForCheck.Name
                && persistedOverview.RawAccelSensFinderProfile?.Name == profileForCheck.Name
                && persistedOverview.RawAccelSearchResult?.RecommendedBaseSens == 0.46f
                && persistedOverview.RawAccelComparison?.Winner == 1
                && persistedOverview.AimAccuracy.OnTargetTimePercent == 100
                && persistedOverview.AimAccuracy.TaskKind == "target acquisition");

            // Generic per-run telemetry is independent from the dedicated Sens Finder payload and
            // must round-trip mixed Jump / Gain profile data for every normal drill.
            // Generic per-run telemetry must capture the full physical pad and global playstyle.
            var genericPadTelemetry = RawAccelSessionTelemetry.Create(
                null, 0.42f, 800, 1000, "flick", "synthetic-pad-session", null,
                "No Raw Accel profile", "Flick", "Aim", 1, "rifle", "range", false,
                122.00f, 61.00f, "Arm Only");
            var genericPadInfo = genericPadTelemetry.ToInfo();
            Check("Mousepad size and playstyle round-trip in generic and Replay session metadata",
                Math.Abs(genericPadTelemetry.MousepadWidthCm - 122f) < 0.001f
                && Math.Abs(genericPadTelemetry.MousepadHeightCm - 61f) < 0.001f
                && genericPadTelemetry.Playstyle == "Arm Only"
                && Math.Abs(genericPadInfo.MousepadWidthCm - 122f) < 0.001f
                && Math.Abs(genericPadInfo.MousepadHeightCm - 61f) < 0.001f
                && genericPadInfo.Playstyle == "Arm Only");
            Check("Global playstyle maps consistently into Standard and Raw Accel Sens Finder legacy style enums",
                MousePlaystyle.ToSensFinderStyle(MousePlaystyle.Hybrid) == 1
                && MousePlaystyle.ToSensFinderStyle(MousePlaystyle.ArmOnly) == 2
                && MousePlaystyle.ToSensFinderStyle(MousePlaystyle.WristOnly) == 0
                && MousePlaystyle.FromSensFinderStyle(1) == MousePlaystyle.Hybrid
                && MousePlaystyle.FromSensFinderStyle(2) == MousePlaystyle.ArmOnly
                && MousePlaystyle.FromSensFinderStyle(0) == MousePlaystyle.WristOnly);

            var genericRawAccel = RawAccelSessionTelemetry.Create(
                jumpProfile, 0.425f, 1600, 1000, "flick", "generic-rawaccel-session",
                null, "Read-only synthetic settings.json profile; active driver assignment not verified.",
                "Flick", "Coach", 2, "Vandal", "range", false);
            genericRawAccel.RunStatus = "completed";
            genericRawAccel.IsPractice = false;
            genericRawAccel.IsRealRun = true;
            genericRawAccel.DurationSeconds = 1.25f;
            genericRawAccel.EndedUtc = DateTimeOffset.UtcNow;
            genericRawAccel.AddObservedFrame(
                0.25f, "flick", "Running", 1f / 60f, 1f / 60f, 0.425f,
                targetId: 7, clicked: true, dx: 3, dy: -2, playerMovementSpeed: 0,
                viewYaw: 1.5f, viewPitch: -0.5f, focusYaw: 2f, focusPitch: 0.25f,
                focusRadiusDeg: 0.5f, targetErrorDeg: 2.1f);
            genericRawAccel.AddEvent(0.25f, "target_hit", 7, 0.42f);
            string? genericRawAccelFile = genericRawAccel.Save();
            var genericRun = new RunTelemetry
            {
                SessionId = "generic-rawaccel-session",
                Mode = "flick",
                Sens = 0.425f,
                Dpi = 1600,
                RawAccelProfile = jumpProfile,
                RawAccelTelemetryFile = genericRawAccelFile,
                RawAccelRunTelemetry = genericRawAccel.ToInfo(),
            };
            genericRun.Frames.Add(new FrameSample { T = 0, Yaw = 0, Pitch = 0 });
            genericRun.Frames.Add(new FrameSample { T = 0.25f, Yaw = 1.5f, Pitch = -0.5f, Dx = 3, Dy = -2 });
            string genericReplayFile = genericRun.Save(Paths.DataDir);
            var genericMetrics = RunMetricsStore.Build(genericRun, replayFile: genericReplayFile);
            bool genericMetricsSaved = genericRawAccelFile != null
                && RunMetricsStore.Save(genericMetrics, genericReplayFile) != null;
            var genericMetricsLoaded = genericMetricsSaved ? RunMetricsStore.Load(genericReplayFile) : null;
            var genericOverview = genericMetricsSaved ? RunMetricsStore.LoadOverview(genericReplayFile) : null;
            int genericSidecarSamples = 0, genericSidecarEvents = 0;
            string? genericSidecarGameState = null;
            if (genericRawAccelFile != null)
            {
                using var genericSidecarJson = JsonDocument.Parse(File.ReadAllText(genericRawAccelFile));
                var genericRoot = genericSidecarJson.RootElement;
                genericSidecarSamples = genericRoot.GetProperty("AppliedMovement").GetArrayLength();
                genericSidecarEvents = genericRoot.GetProperty("Events").GetArrayLength();
                genericSidecarGameState = genericRoot.GetProperty("AppliedMovement")[0].GetProperty("GameState").GetString();
            }
            Check("Universal Raw Accel run telemetry round-trips profile, theoretical curve and high-rate samples in its own sidecar",
                genericMetricsLoaded?.RawAccelRunTelemetry?.Mode == "flick"
                && genericMetricsLoaded.RawAccelRunTelemetry.SessionId == "generic-rawaccel-session"
                && genericMetricsLoaded.RawAccelRunTelemetry.RunStatus == "completed"
                && genericMetricsLoaded.RawAccelRunTelemetry.Profile?.ModeX == "jump"
                && genericMetricsLoaded.RawAccelRunTelemetry.AppliedMovementSampleCount == 1
                && genericMetricsLoaded.RawAccelRunTelemetry.EventCount == 1
                && genericMetricsLoaded.RawAccelRunTelemetry.TheoreticalCurvePointCount == 97
                && genericMetricsLoaded.RawAccelRunCurve.Count == 0
                && genericMetricsLoaded.RawAccelTheoreticalCurve.Count > 0
                && genericSidecarSamples == 1
                && genericSidecarEvents == 1
                && genericSidecarGameState == "Running"
                && genericMetricsLoaded.RawAccelAppliedMovement.Count == 0
                && genericMetricsLoaded.RawAccelEvents.Count == 0
                && genericMetricsLoaded.RawAccelSensFinderProfile == null
                && genericMetricsLoaded.RawAccelSearchResult == null);
            var genericMetricsForReplay = genericMetricsLoaded
                ?? throw new InvalidOperationException("Generic Raw Accel metrics were not persisted.");
            RunMetricsStore.LoadRawAccelReplayDetails(genericMetricsForReplay, genericRun);
            var genericMetricsAfterReplayOpen = RunMetricsStore.Load(genericReplayFile);
            Check("Rewind lazily expands generic Raw Accel high-rate samples from the matching sidecar",
                genericMetricsForReplay.RawAccelRunCurve.Count == 97
                && genericMetricsForReplay.RawAccelAppliedMovement.Count == 1
                && genericMetricsForReplay.RawAccelEvents.Count == 1
                && genericMetricsForReplay.RawAccelSensFinderProfile == null
                && genericMetricsForReplay.RawAccelSearchResult == null
                && genericMetricsAfterReplayOpen?.RawAccelAppliedMovement.Count == 0
                && genericMetricsAfterReplayOpen.RawAccelEvents.Count == 0);
            var mismatchedReplayReport = new RunMetricsReport
            {
                SessionId = "different-session-id",
                RawAccelTelemetryFile = genericRawAccelFile,
            };
            RunMetricsStore.LoadRawAccelReplayDetails(mismatchedReplayReport);
            Check("Rewind refuses a Raw Accel sidecar belonging to a different SessionId",
                mismatchedReplayReport.RawAccelAppliedMovement.Count == 0
                && mismatchedReplayReport.RawAccelEvents.Count == 0
                && mismatchedReplayReport.RawAccelRunTelemetry == null);

            if (rawTelemetryFile != null && genericRawAccelFile != null)
            {
                string archiveDirectory = Path.Combine(Path.GetTempPath(), "rawaccel-history-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(archiveDirectory);
                try
                {
                    string archivedSensFinder = Path.Combine(archiveDirectory, "sensfinder.ratt.json");
                    string archivedGeneric = Path.Combine(archiveDirectory, "generic-flick.ratt.json");
                    File.Copy(rawTelemetryFile, archivedSensFinder);
                    File.Copy(genericRawAccelFile, archivedGeneric);
                    var archiveEntries = RawAccelSensHistoryStore.LoadAll(archiveDirectory, out int unreadableArchiveFiles);
                    Check("Raw Accel archive indexes Sens Finder sidecars without mixing in generic drill traces",
                        archiveEntries.Count == 1
                        && archiveEntries[0].FilePath == archivedSensFinder
                        && archiveEntries[0].RunStatus == "completed"
                        && unreadableArchiveFiles == 0
                        && File.Exists(archivedSensFinder)
                        && File.Exists(archivedGeneric));
                }
                finally
                {
                    try { Directory.Delete(archiveDirectory, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Error($"[native-check] temporary Raw Accel history fixture cleanup failed: {ex.Message}");
                    }
                }
            }

            var genericReplayHeader = RunTelemetry.ReadHeader(genericReplayFile);
            Check("Replay VTT header persists the compact Raw Accel session identity and capture-quality metadata",
                genericReplayHeader?.RawAccelRunTelemetry?.Mode == "flick"
                && genericReplayHeader.RawAccelRunTelemetry.SessionId == "generic-rawaccel-session"
                && genericReplayHeader.RawAccelRunTelemetry.Profile?.ModeX == "jump"
                && genericReplayHeader.RawAccelRunTelemetry.AppliedMovementSampleCount == 1
                && genericReplayHeader.RawAccelRunTelemetry.EventCount == 1);
            Check("Coach / Issues overview exposes universal Raw Accel session metadata without loading high-rate arrays",
                genericOverview?.RawAccelRunTelemetry?.Mode == "flick"
                && genericOverview.RawAccelRunTelemetry.SessionId == "generic-rawaccel-session"
                && genericOverview.RawAccelRunTelemetry.Profile?.ModeX == "jump");

            var missingProfileCapture = RawAccelSessionTelemetry.Create(
                null, 0.32f, 800, 1000, "reaction", "rawaccel-profile-unavailable",
                null, "Raw Accel settings.json was not found; telemetry capture remains available.",
                "Reaction Test", "Skill", 1, "Classic", "range", true);
            missingProfileCapture.RunStatus = "interrupted";
            missingProfileCapture.ExitReason = "application_closed";
            missingProfileCapture.IsPractice = true;
            missingProfileCapture.DurationSeconds = 0.1f;
            missingProfileCapture.EndedUtc = DateTimeOffset.UtcNow;
            missingProfileCapture.AddObservedFrame(
                0.1f, "reaction", "Running", 1f / 60f, 1f / 60f, 0.32f,
                targetId: 0, clicked: false, dx: -1, dy: 2, playerMovementSpeed: 0,
                viewYaw: 0, viewPitch: 0, focusYaw: 0, focusPitch: 0,
                focusRadiusDeg: 0, targetErrorDeg: 0);
            string? interruptedNoProfileFile = missingProfileCapture.Save();
            bool interruptedNoProfileSaved = false;
            if (interruptedNoProfileFile != null)
            {
                using var partialJson = JsonDocument.Parse(File.ReadAllText(interruptedNoProfileFile));
                interruptedNoProfileSaved =
                    partialJson.RootElement.GetProperty("RunStatus").GetString() == "interrupted"
                    && partialJson.RootElement.GetProperty("ExitReason").GetString() == "application_closed"
                    && partialJson.RootElement.GetProperty("SessionId").GetString() == "rawaccel-profile-unavailable"
                    && partialJson.RootElement.GetProperty("FreePlay").GetBoolean();
            }
            Check("Universal Raw Accel capture preserves interrupted Free Play input even when settings.json is unavailable",
                missingProfileCapture.ProfileName == ""
                && missingProfileCapture.AccelMode == "unavailable"
                && missingProfileCapture.TheoreticalCurve.Count == 0
                && missingProfileCapture.AppliedMovement.Count == 1
                && missingProfileCapture.SessionKind == "practice"
                && interruptedNoProfileSaved);

            session.SetRawAccelDetails(rawTelemetry.Profile, rawTelemetry.SearchResult,
                rawTelemetry.Comparison, "synthetic-rawaccel-test.json");
            var contextReport = NativeSessionAnalyzer.Analyze(session);
            Check("Native Sens Finder history keeps the full Raw Accel profile, JSON path, global playstyle, physical pad and separate search width",
                contextReport.RawAccelProfile?.Name == profileForCheck.Name
                && contextReport.RawAccelSearchResult?.AimingStyle == "Hybrid"
                && contextReport.RawAccelTelemetryFilePath == "synthetic-rawaccel-test.json"
                && contextReport.RawAccelStyle == "Hybrid"
                && contextReport.RawAccelMousepadWidthCm == 122f
                && contextReport.RawAccelMousepadHeightCm == 61f
                && contextReport.RawAccelBaseSensRangePadCm == 32
                && contextReport.RawAccelMinimumBaseSens == 0.31f
                && contextReport.RawAccelMaximumBaseSens == 0.78f
                && contextReport.RawAccelInitialMinimumBaseSens == 0.36f
                && contextReport.RawAccelInitialMaximumBaseSens == 0.62f);

            Console.WriteLine("[native-session-e2e] phase: save session");
            session.SetNativeAnalysisReport(contextReport);
            string? telemetryPath = session.Save();
            Console.WriteLine("[native-session-e2e] phase: save session complete");
            Check("session telemetry is saved as a compressed file",
                telemetryPath != null && File.Exists(telemetryPath));
            if (telemetryPath == null) return failures + 1;

            Console.WriteLine("[native-session-e2e] phase: save sidecar");
            bool sidecarSaved = NativeSessionAnalyzer.SaveSidecar(telemetryPath, contextReport);
            Console.WriteLine("[native-session-e2e] phase: save sidecar complete");
            string sidecarPath = NativeSessionArtifactStore.ReportPathFor(telemetryPath);
            Check("analysis sidecar is saved beside its source session",
                sidecarSaved && NativeSessionArtifactStore.HasCompletePair(sidecarPath));
            string historyIndexPath = Path.Combine(Paths.DataDir, "telemetry", "sensfinder-history.jsonl");
            bool historyIndexContainsSession = File.Exists(historyIndexPath) && File.ReadLines(historyIndexPath).Any(line =>
            {
                try { return JsonSerializer.Deserialize<NativeSessionAnalysisReport>(line)?.SessionId == session.SessionId; }
                catch (JsonException) { return false; }
            });
            Check("Sens Finder history index is one parseable JSON report per line",
                historyIndexContainsSession);
            Check("detailed Sens Finder history contains every newly saved session",
                NativeSessionAnalyzer.LoadSensFinderHistory().Any(x => x.SessionId == session.SessionId));

            Console.WriteLine("[native-session-e2e] phase: load recent");
            var loaded = NativeSessionAnalyzer.LoadRecent(20)
                .FirstOrDefault(x => x.SessionId == session.SessionId);
            Console.WriteLine("[native-session-e2e] phase: load recent complete");
            Check("recent-report loader reads back the paired Sens Finder report and Raw Accel snapshot",
                loaded != null && loaded.DataQuality.RawInputEventCount == dxValues.Length
                && loaded.SensFinderPerformance?.Candidates.Count == 4
                && loaded.RawAccelProfile?.Name == profileForCheck.Name
                && loaded.RawAccelTelemetryFilePath == "synthetic-rawaccel-test.json");

            Console.WriteLine("[native-session-e2e] phase: export ZIP");
            string exportDir = Paths.DataSubDir("native-analysis-check-export");
            string zipPath = Path.Combine(exportDir, session.SessionId + ".zip");
            bool exported = NativeSessionAnalyzer.ExportBundle(sidecarPath, zipPath);
            bool hasBoth = false;
            if (exported)
            {
                using var archive = ZipFile.OpenRead(zipPath);
                hasBoth = archive.GetEntry("analysis.json") != null
                    && archive.GetEntry("session.json.gz") != null;
            }
            Check("ZIP export contains both analysis.json and the original session.json.gz",
                exported && hasBoth);
            Console.WriteLine("[native-session-e2e] phase: export ZIP complete");

            // Independent, permanent Coach / Issues histories use compact sidecars separate from the .vtt / .vtr Replay.
            string historyRoot = Path.Combine(Path.GetTempPath(), "coach-issues-history-check-" + Guid.NewGuid().ToString("N"));
            string issueDir = Path.Combine(historyRoot, "issues");
            string coachDir = Path.Combine(historyRoot, "coach");
            Directory.CreateDirectory(issueDir);
            Directory.CreateDirectory(coachDir);
            try
            {
                string replayFile = Path.Combine(historyRoot, "source.vtt");
                File.WriteAllText(replayFile, "synthetic replay path marker");
                var issueRun = new RunTelemetry
                {
                    SessionId = "coach-issues-session",
                    Mode = "flick",
                    Tier = 2,
                    Sens = 0.32f,
                    Dpi = 800,
                    Weapon = "Vandal",
                    Map = "range",
                    When = new DateTime(2026, 12, 30, 10, 0, 0, DateTimeKind.Local),
                    Duration = 12.5f,
                };
                var issueInsights = new RunInsights { Run = issueRun };
                issueInsights.Moments.Add(new Moment(3.125f, 3.625f, "OVERFLICK", "Overshot by 2.1 degrees", 4));
                issueInsights.Moments.Add(new Moment(6.0f, 6.4f, "MISS", "Missed a shot", -1)); // plain events are not Issues
                bool issueSaved = IssueHistoryStore.Save(issueRun, issueInsights, replayFile, issueDir);
                var issueLoaded = IssueHistoryStore.LoadAll(issueDir);
                Check("Issues archive round-trips the Session ID, replay path and exact issue-moment timestamps",
                    issueSaved && issueLoaded.Count == 1
                    && issueLoaded[0].SessionId == issueRun.SessionId
                    && issueLoaded[0].ReplayFile == Path.GetFullPath(replayFile)
                    && issueLoaded[0].Moments.Count == 1
                    && issueLoaded[0].Moments[0].Code == "OVERFLICK"
                    && Math.Abs(issueLoaded[0].Moments[0].T0 - 3.125f) < 0.00001f
                    && Math.Abs(issueLoaded[0].Moments[0].T1 - 3.625f) < 0.00001f);
                string legacyIdA = RunTelemetry.LegacySessionId(replayFile);
                string legacyIdB = RunTelemetry.LegacySessionId(replayFile);
                Check("legacy Replay files receive stable Session IDs for one-time Issues backfill",
                    legacyIdA.Length == 32 && legacyIdA == legacyIdB);

                var coachProfile = new SkillProfile
                {
                    OverallTier = 1.5f,
                    OverallConfidence = 0.72f,
                    RunsAnalyzed = 12,
                };
                coachProfile.Skills.Add(new SkillRating(Skill.Flicking, 2.0f, 0.8f, 30, "Consistent flicks"));
                coachProfile.Problems.Add(new Diagnosis("OVERFLICK", Skill.Flicking, Severity.Major,
                    "Over-flicking", "A test issue", "The primary movement travelled too far.",
                    new[] { "Reduce the initial flick distance." }, new[] { "flick" }, 12));
                DateTime latestRun = new(2026, 12, 30, 9, 50, 0, DateTimeKind.Local);
                bool coachSaved = CoachHistoryStore.SaveIfNew(coachProfile, 12, latestRun, "flick", 0.32f, 800, 1000, coachDir);
                bool coachDuplicate = CoachHistoryStore.SaveIfNew(coachProfile, 12, latestRun, "flick", 0.32f, 800, 1000, coachDir);
                var coachLoaded = CoachHistoryStore.LoadAll(coachDir);
                Check("Coach history keeps a unique snapshot with overall rank and per-skill ratings",
                    coachSaved && !coachDuplicate && coachLoaded.Count == 1
                    && coachLoaded[0].RunCount == 12
                    && Math.Abs(coachLoaded[0].OverallTier - 1.5f) < 0.00001f
                    && coachLoaded[0].ActiveIssueCount == 1
                    && coachLoaded[0].Skills.Count == 1
                    && coachLoaded[0].Skills[0].Skill == Skill.Flicking
                    && Math.Abs(coachLoaded[0].Skills[0].Tier - 2.0f) < 0.00001f);
            }
            finally
            {
                try { Directory.Delete(historyRoot, recursive: true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[native-session-e2e] ERROR {ex}");
            failures++;
        }

        Console.WriteLine($"[native-session-e2e] {failures} failure(s)");
        return failures;
    }
}
