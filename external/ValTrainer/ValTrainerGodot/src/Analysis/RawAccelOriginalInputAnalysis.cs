using ValTrainer.Core;
using ValTrainer.Game;
using ValTrainer.Modes;

namespace ValTrainer.Analysis;

/// <summary>
/// Analysis of Raw Accel's optional setExtraInfo channel. The original signed counts are written by
/// Raw Accel before its transform, but arrive through Windows WM_INPUT after the filter stack.
/// This is not a USB/HID report capture and cannot prove the active kernel profile.
/// </summary>
public static class RawAccelOriginalInputAnalyzer
{
    const double MaximumUsableGapSeconds = 0.250;

    sealed record TimedSample(
        RawInputMouseSample Sample,
        double DeltaMilliseconds,
        string TimingSource,
        bool WasClamped,
        double SpeedCountsPerMillisecond,
        double? SpeedInchesPerSecond);

    sealed class DeviceAccumulator
    {
        public string Path { get; init; } = "";
        public string? DeviceId { get; set; }
        public string? DeviceName { get; set; }
        public string? ProfileName { get; set; }
        public string ConfigSource { get; set; } = "";
        public double? DeviceDpi { get; set; }
        public double? PollingRateHz { get; set; }
        public bool PollTimeLock { get; set; }
        public double MinimumTimeMs { get; set; }
        public double MaximumTimeMs { get; set; }
        public List<TimedSample> Samples { get; } = new();
        public Dictionary<string, List<TimedSample>> ByTask { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> TimingSources { get; } = new(StringComparer.Ordinal);
        public int InvalidIntervals;
        public int NonMonotonicTimestamps;
        public int LongGaps;
        public int ClampedIntervals;
    }

    public static RawAccelOriginalInputSummary Analyze(SessionAnalysisTelemetry session)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Preserve callback arrival order so timestamp regressions remain detectable.
        var all = session.RawInputEvents.ToArray();

        int candidatePackets = all.Count(x => x.OriginalInputCandidateReceived);
        int trustedPackets = all.Count(x => x.OriginalInputTrusted
            && x.OriginalDx.HasValue && x.OriginalDy.HasValue);
        int rejectedPackets = candidatePackets - trustedPackets;
        var devices = new Dictionary<string, DeviceAccumulator>(StringComparer.OrdinalIgnoreCase);
        var previousTicks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var previousNs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        int nonMonotonic = 0, invalidIntervals = 0, longGaps = 0, clampedIntervals = 0;
        var globalTimingSources = new HashSet<string>(StringComparer.Ordinal);

        foreach (RawInputMouseSample sample in all)
        {
            string key = sample.DevicePath ?? $"unresolved-device-{sample.DeviceHandle:X}";
            if (!devices.TryGetValue(key, out DeviceAccumulator? device))
            {
                device = new DeviceAccumulator
                {
                    Path = sample.DevicePath ?? "",
                    DeviceId = sample.OriginalInputDeviceId,
                    DeviceName = sample.OriginalInputDeviceName,
                    ProfileName = sample.OriginalInputProfileName,
                    ConfigSource = sample.OriginalInputConfigSource ?? "unresolved",
                    DeviceDpi = sample.OriginalInputDeviceDpi,
                    PollingRateHz = sample.OriginalInputPollingRateHz,
                    PollTimeLock = sample.OriginalInputPollTimeLock == true,
                    MinimumTimeMs = sample.OriginalInputMinimumTimeMs ?? 0.0625,
                    MaximumTimeMs = sample.OriginalInputMaximumTimeMs ?? 100.0,
                };
                devices.Add(key, device);
            }

            // A device accumulator may have been created by an earlier post-driver-only packet.
            // Refresh its Raw Accel configuration when a later consented packet carries a resolution.
            if (!string.IsNullOrWhiteSpace(sample.OriginalInputConfigSource))
                device.ConfigSource = sample.OriginalInputConfigSource;
            if (sample.OriginalInputDeviceId != null) device.DeviceId = sample.OriginalInputDeviceId;
            if (sample.OriginalInputDeviceName != null) device.DeviceName = sample.OriginalInputDeviceName;
            if (sample.OriginalInputProfileName != null) device.ProfileName = sample.OriginalInputProfileName;
            if (sample.OriginalInputDeviceDpi.HasValue) device.DeviceDpi = sample.OriginalInputDeviceDpi;
            if (sample.OriginalInputPollingRateHz.HasValue) device.PollingRateHz = sample.OriginalInputPollingRateHz;
            if (sample.OriginalInputPollTimeLock.HasValue) device.PollTimeLock = sample.OriginalInputPollTimeLock.Value;
            if (sample.OriginalInputMinimumTimeMs.HasValue) device.MinimumTimeMs = sample.OriginalInputMinimumTimeMs.Value;
            if (sample.OriginalInputMaximumTimeMs.HasValue) device.MaximumTimeMs = sample.OriginalInputMaximumTimeMs.Value;

            long ticks = sample.MonotonicTimestampTicks;
            long ns = sample.MonotonicTimestampNs;
            bool hasPrevious = previousTicks.TryGetValue(key, out long previousTick);
            bool hasPreviousNs = previousNs.TryGetValue(key, out long previousTimestampNs);
            double? intervalMs = null;
            string timingSource = "unavailable";

            bool pollingRateKnown = device.PollingRateHz is double configuredRate
                && configuredRate > 0 && double.IsFinite(configuredRate);
            double? pollingIntervalMs = pollingRateKnown
                ? 1000.0 / device.PollingRateHz!.Value
                : null;
            bool fixedPollingInterval = sample.OriginalInputPollTimeLock == true
                && pollingIntervalMs is > 0;

            if (fixedPollingInterval)
            {
                // Raw Accel driver.cpp: when poll_time_lock is true and polling_rate is given,
                // keep_time is false and the driver's clamp is set to [1000/rate, 1000/rate].
                intervalMs = pollingIntervalMs;
                timingSource = "configured_poll_interval";
            }
            else
            {
                double frequency = session.ClockFrequencyHz;
                if (hasPrevious && ticks > 0 && previousTick > 0 && frequency > 0)
                {
                    intervalMs = (ticks - previousTick) * 1000.0 / frequency;
                    timingSource = "wm_input_interarrival_estimate";
                }
                else if (hasPreviousNs && ns > 0 && previousTimestampNs > 0)
                {
                    intervalMs = (ns - previousTimestampNs) / 1_000_000.0;
                    timingSource = "wm_input_interarrival_estimate_ns";
                }
            }

            bool timestampRegressed = ticks > 0 && hasPrevious && ticks <= previousTick;
            if (!timestampRegressed && ticks <= 0 && ns > 0 && hasPreviousNs)
                timestampRegressed = ns <= previousTimestampNs;
            if (timestampRegressed)
            {
                nonMonotonic++;
                device.NonMonotonicTimestamps++;
            }
            if (ticks > 0) previousTicks[key] = ticks;
            if (ns > 0) previousNs[key] = ns;

            if (!sample.OriginalInputTrusted || sample.OriginalDx is not { } originalX
                || sample.OriginalDy is not { } originalY)
                continue;

            if (intervalMs is not { } dt || !double.IsFinite(dt) || dt <= 0)
            {
                invalidIntervals++;
                device.InvalidIntervals++;
                continue;
            }

            if (dt > MaximumUsableGapSeconds * 1000.0
                && timingSource.StartsWith("wm_input_interarrival", StringComparison.Ordinal))
            {
                longGaps++;
                device.LongGaps++;
                continue;
            }

            bool wasClamped = false;
            if (timingSource.StartsWith("wm_input_interarrival", StringComparison.Ordinal))
            {
                // Raw Accel driver.cpp overwrites clamp.min with 1000/polling_rate whenever
                // a polling rate is configured and keep_time remains enabled (Auto timing).
                double minimum = pollingRateKnown
                    ? pollingIntervalMs!.Value
                    : device.MinimumTimeMs;
                double maximum = device.MaximumTimeMs;

                if (!double.IsFinite(minimum) || !double.IsFinite(maximum)
                    || minimum <= 0 || maximum < minimum)
                {
                    invalidIntervals++;
                    device.InvalidIntervals++;
                    continue;
                }

                double bounded = Math.Clamp(dt, minimum, maximum);
                wasClamped = Math.Abs(bounded - dt) > 1e-9;
                dt = bounded;
            }
            else if (!double.IsFinite(device.MinimumTimeMs) || !double.IsFinite(device.MaximumTimeMs)
                || device.MinimumTimeMs <= 0 || device.MaximumTimeMs < device.MinimumTimeMs)
            {
                invalidIntervals++;
                device.InvalidIntervals++;
                continue;
            }

            if (wasClamped)
            {
                clampedIntervals++;
                device.ClampedIntervals++;
            }

            double speedCountsPerMs = Math.Sqrt((double)originalX * originalX + (double)originalY * originalY) / dt;
            if (!double.IsFinite(speedCountsPerMs) || speedCountsPerMs < 0)
            {
                invalidIntervals++;
                device.InvalidIntervals++;
                continue;
            }

            double? speedInchesPerSecond = device.DeviceDpi is double dpi
                && dpi > 0 && dpi <= 100_000 && double.IsFinite(dpi)
                    ? speedCountsPerMs * 1000.0 / dpi
                    : null;
            var timed = new TimedSample(sample, dt, timingSource, wasClamped,
                speedCountsPerMs, speedInchesPerSecond);

            device.Samples.Add(timed);
            string task = string.IsNullOrWhiteSpace(sample.Task) ? "session" : sample.Task.Trim();
            if (!device.ByTask.TryGetValue(task, out List<TimedSample>? taskSamples))
            {
                taskSamples = new List<TimedSample>();
                device.ByTask.Add(task, taskSamples);
            }
            taskSamples.Add(timed);
            device.TimingSources.Add(timingSource);
            globalTimingSources.Add(timingSource);
        }

        var deviceSummaries = devices.Values
            .OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(x => BuildDeviceSummary(session, x))
            .ToList();

        bool oneUnit = deviceSummaries.Count == 1;
        RawAccelOriginalInputSpeedDistribution overall = oneUnit
            ? deviceSummaries[0].Speed
            : EmptyDistribution("A combined distribution is withheld when devices use different DPI/time configurations.");
        int timingCount = deviceSummaries.Sum(x => x.Speed.Samples);
        string status = !session.OriginalInputConsentGranted
            ? session.OriginalInputConsentRevoked ? "consent_revoked" : "not_consented"
            : trustedPackets == 0 ? "no_trusted_original_samples"
            : timingCount == 0 ? "trusted_counts_without_valid_timing"
            : "available_with_timing_qualification";

        double timingValidity = trustedPackets > 0
            ? Math.Clamp((double)timingCount / trustedPackets, 0, 1)
            : 0;
        bool hasEstimatedTiming = globalTimingSources.Contains("wm_input_interarrival_estimate")
            || globalTimingSources.Contains("wm_input_interarrival_estimate_ns");
        bool hasConfiguredTiming = globalTimingSources.Contains("configured_poll_interval");
        string timingConfidence = timingCount == 0 ? "unavailable"
            : hasEstimatedTiming && hasConfiguredTiming ? "mixed_configured_and_estimated"
            : hasEstimatedTiming
                ? timingValidity >= 0.9 ? "estimated_interarrival" : "low_estimated_interarrival"
                : "configured_poll_interval";

        return new RawAccelOriginalInputSummary
        {
            Status = status,
            ConsentGranted = session.OriginalInputConsentGranted,
            ConsentRevoked = session.OriginalInputConsentRevoked,
            ConsentStatus = session.OriginalInputConsentStatus,
            ConsentSource = session.OriginalInputConsentSource,
            ConsentAtUtc = session.OriginalInputConsentAtUtc,
            ConsentEvents = session.OriginalInputConsentEvents.ToList(),
            CandidatePackets = candidatePackets,
            TrustedPackets = trustedPackets,
            RejectedPackets = Math.Max(0, rejectedPackets),
            DroppedRawInputPackets = session.DroppedRawInputEvents,
            CaptureCallbackErrors = session.RawInputCaptureCallbackErrors,
            CaptureReadErrors = session.RawInputCaptureReadErrors,
            NonMonotonicTimestamps = nonMonotonic,
            InvalidIntervals = invalidIntervals,
            LongInterarrivalGaps = longGaps,
            ClampedIntervals = clampedIntervals,
            DistinctDevices = devices.Count,
            TimingConfidence = timingConfidence,
            TimingSources = globalTimingSources.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            Speed = overall,
            Devices = deviceSummaries,
            Limitations = new List<string>
            {
                "Original X/Y values are Raw Accel setExtraInfo counts preserved before that driver's transform; they are not USB/HID report captures.",
                "WM_INPUT is observed after the Windows filter stack. The Original Input pair is recovered from Raw Accel's ExtraInformation field only when per-recording consent and the matching settings snapshot allow it.",
                "The settings.json snapshot does not prove that the kernel driver had the same settings active for the entire recording.",
                "When Poll Time Lock is disabled, elapsed time is estimated from WM_INPUT inter-arrival timestamps; kernel callback batching and exact per-packet driver time cannot be recovered.",
                "Curve exposure is withheld when temporal smoothing or unsupported directional transforms prevent a faithful static curve mapping."
            }
        };
    }

    static RawAccelOriginalInputDeviceSummary BuildDeviceSummary(
        SessionAnalysisTelemetry session,
        DeviceAccumulator device)
    {
        bool dpiKnown = device.DeviceDpi is double configuredDpi
            && configuredDpi >= 0 && configuredDpi <= 100_000 && double.IsFinite(configuredDpi);
        string dpiState = !dpiKnown ? "unknown_or_invalid"
            : device.DeviceDpi == 0 ? "disabled_counts_per_ms"
            : "enabled_normalized_inches_per_second";
        string unit = !dpiKnown ? "unknown_device_dpi"
            : device.DeviceDpi is > 0
                ? "Raw Accel normalized inches/second"
                : "counts/millisecond";
        IEnumerable<double> speedValues = dpiKnown
            ? device.Samples.Select(x => device.DeviceDpi is > 0
                ? x.SpeedInchesPerSecond ?? double.NaN
                : x.SpeedCountsPerMillisecond)
            : Array.Empty<double>();
        RawAccelOriginalInputSpeedDistribution speed = BuildDistribution(
            speedValues, unit, device.Samples);
        if (!dpiKnown)
            speed = speed with
            {
                Status = "Raw Accel Device DPI is missing or invalid; speed units cannot be resolved."
            };

        var taskSummaries = device.ByTask
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x =>
            {
                IEnumerable<double> taskSpeedValues = dpiKnown
                    ? x.Value.Select(sample => device.DeviceDpi is > 0
                        ? sample.SpeedInchesPerSecond ?? double.NaN
                        : sample.SpeedCountsPerMillisecond)
                    : Array.Empty<double>();
                RawAccelOriginalInputSpeedDistribution taskSpeed =
                    BuildDistribution(taskSpeedValues, unit, x.Value);
                if (!dpiKnown)
                    taskSpeed = taskSpeed with
                    {
                        Status = "Raw Accel Device DPI is missing or invalid; speed units cannot be resolved."
                    };
                return new RawAccelOriginalInputTaskSummary
                {
                    Task = x.Key,
                    Speed = taskSpeed,
                    Motion = dpiKnown && session.OriginalInputConsentGranted && !session.OriginalInputConsentRevoked
                        ? MeasureMotion(x.Value.Select(s => (s.Sample, s.DeltaMilliseconds)), device.DeviceDpi!.Value)
                        : null,
                    CurveExposure = BuildCurveExposure(session, device, x.Value)
                };
            }).ToList();

        return new RawAccelOriginalInputDeviceSummary
        {
            DevicePath = device.Path,
            DeviceId = device.DeviceId,
            DeviceName = device.DeviceName,
            ProfileName = device.ProfileName,
            ConfigurationSource = device.ConfigSource,
            DeviceDpi = device.DeviceDpi,
            PollingRateHz = device.PollingRateHz,
            PollTimeLock = device.PollTimeLock,
            TimingSources = device.TimingSources.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
            InvalidIntervals = device.InvalidIntervals,
            NonMonotonicTimestamps = device.NonMonotonicTimestamps,
            LongInterarrivalGaps = device.LongGaps,
            ClampedIntervals = device.ClampedIntervals,
            Speed = speed,
            DpiNormalizationState = dpiState,
            Tasks = taskSummaries,
            CurveExposure = BuildCurveExposure(session, device, device.Samples)
        };
    }

    // Per-axis absolute travel and speeds use the same timed, trusted packet pairs as the task histogram.
    // Ratios of total travels avoid dividing by individual zero or rounded deltas.
    internal static OriginalAxisMotion? MeasureMotion(
        IEnumerable<(RawInputMouseSample Sample, double Dt)> pairs, double deviceDpi)
    {
        if (!double.IsFinite(deviceDpi) || deviceDpi < 0 || deviceDpi > 100_000) return null;
        double ix = 0, iy = 0, ox = 0, oy = 0, ms = 0, peakX = 0, peakY = 0;
        int n = 0;
        foreach (var (sample, dt) in pairs)
        {
            if (!sample.OriginalInputTrusted || !sample.OriginalInputConsentActive ||
                sample.OriginalDx is not int dx || sample.OriginalDy is not int dy ||
                !double.IsFinite(dt) || dt <= 0) continue;
            ms += dt;
            ix += Math.Abs((double)dx);
            iy += Math.Abs((double)dy);
            ox += Math.Abs((double)sample.OutputDx);
            oy += Math.Abs((double)sample.OutputDy);
            peakX = Math.Max(peakX, Math.Abs(dx / dt));
            peakY = Math.Max(peakY, Math.Abs(dy / dt));
            n++;
        }
        if (n == 0) return null;
        double scale = deviceDpi > 0 ? 1000 / deviceDpi : 1;
        return new(n, ix / ms * scale, iy / ms * scale, peakX * scale, peakY * scale,
            ox / ms, oy / ms, ix > 0 ? ox / ix : null, iy > 0 ? oy / iy : null);
    }

    static RawAccelOriginalInputSpeedDistribution BuildDistribution(
        IEnumerable<double> values,
        string unit,
        IReadOnlyList<TimedSample> samples)
    {
        double[] sorted = values.Where(x => double.IsFinite(x) && x >= 0).OrderBy(x => x).ToArray();
        double[] intervals = samples.Select(x => x.DeltaMilliseconds)
            .Where(x => double.IsFinite(x) && x > 0).OrderBy(x => x).ToArray();
        double mean = sorted.Length > 0 ? sorted.Average() : 0;
        double variance = sorted.Length > 1
            ? sorted.Average(x => (x - mean) * (x - mean))
            : 0;
        double intervalMean = intervals.Length > 0 ? intervals.Average() : 0;
        double intervalSd = intervals.Length > 1
            ? Math.Sqrt(intervals.Average(x => (x - intervalMean) * (x - intervalMean)))
            : 0;

        return new RawAccelOriginalInputSpeedDistribution
        {
            Available = sorted.Length > 0,
            Samples = sorted.Length,
            Unit = unit,
            Minimum = sorted.Length > 0 ? sorted[0] : null,
            Maximum = sorted.Length > 0 ? sorted[^1] : null,
            Mean = sorted.Length > 0 ? mean : null,
            P10 = Percentile(sorted, 0.10),
            P25 = Percentile(sorted, 0.25),
            P50 = Percentile(sorted, 0.50),
            P75 = Percentile(sorted, 0.75),
            P90 = Percentile(sorted, 0.90),
            P95 = Percentile(sorted, 0.95),
            P99 = Percentile(sorted, 0.99),
            MeanIntervalMilliseconds = intervals.Length > 0 ? intervalMean : null,
            IntervalCoefficientOfVariation = intervalMean > 0 ? intervalSd / intervalMean : null,
            Status = sorted.Length == 0 ? "No valid trusted samples and usable timing." : "Computed from trusted Original X/Y and qualified timing."
        };
    }

    static RawAccelOriginalInputCurveExposure BuildCurveExposure(
        SessionAnalysisTelemetry session,
        DeviceAccumulator device,
        IReadOnlyList<TimedSample> samples)
    {
        if (samples.Count == 0)
            return EmptyCurveExposure("No valid timed Original Input samples.");

        if (session.RawAccelSettingsSnapshot == null)
            return EmptyCurveExposure("Raw Accel settings snapshot is unavailable.");
        if (device.DeviceDpi is not double configuredDpi
            || !double.IsFinite(configuredDpi) || configuredDpi < 0 || configuredDpi > 100_000)
            return EmptyCurveExposure("Raw Accel Device DPI is missing or invalid; the active curve speed unit cannot be resolved.");

        RawAccelSettingsService.Profile? profile = session.RawAccelSettingsSnapshot.Profiles
            .FirstOrDefault(x => string.Equals(x.Name, device.ProfileName, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
            return EmptyCurveExposure("No uniquely resolved profile snapshot is available for this device.");

        if ((profile.InputHalfLifeMs ?? 0) > 0 || (profile.ScaleHalfLifeMs ?? 0) > 0
            || (profile.OutputHalfLifeMs ?? 0) > 0)
            return EmptyCurveExposure("Input/Scale/Output Half-life is active; static curve exposure does not reconstruct stateful driver history.");

        if (Math.Abs(profile.RotationDegrees ?? 0) > 1e-9
            || Math.Abs(profile.AngleSnappingDegrees ?? 0) > 1e-9
            || (!JumpCalibration.IsJump(profile) && (Math.Abs((profile.YxOutputDpiRatio ?? 1) - 1) > 1e-9
            || Math.Abs((profile.LrOutputDpiRatio ?? 1) - 1) > 1e-9
            || Math.Abs((profile.UdOutputDpiRatio ?? 1) - 1) > 1e-9)))
            return EmptyCurveExposure("Rotation, angle snapping or directional output ratios are non-neutral; exposure is withheld rather than approximated.");

        RawAccelSyncProfile syncProfile;
        try { syncProfile = RawAccelSyncProfile.FromSettingsProfile(profile); }
        catch (Exception ex) { return EmptyCurveExposure($"Profile could not be modelled: {ex.Message}"); }

        bool combined = profile.CombinedInput ?? true;
        static bool Supported(RawAccelSyncAxis axis) => axis.Mode is "synchronous" or "jump";
        if (combined && !Supported(syncProfile.X))
            return EmptyCurveExposure("The active combined curve is not Jump or Synchronous.");
        if (!combined && !Supported(syncProfile.X) && !Supported(syncProfile.Y))
            return EmptyCurveExposure("Neither By Component axis is Jump or Synchronous.");

        double lowMs = 0, transitionMs = 0, highMs = 0;
        int evaluated = 0;
        double aboveMs = 0, xAboveMs = 0, yAboveMs = 0;
        double horizontalLowMs = 0, horizontalTransitionMs = 0, horizontalHighMs = 0;
        int horizontalEvaluated = 0;
        double verticalLowMs = 0, verticalTransitionMs = 0, verticalHighMs = 0;
        int verticalEvaluated = 0;

        foreach (TimedSample timed in samples)
        {
            double rawX = Math.Abs(timed.Sample.OriginalDx ?? 0) / timed.DeltaMilliseconds;
            double rawY = Math.Abs(timed.Sample.OriginalDy ?? 0) / timed.DeltaMilliseconds;
            // Raw Accel's input domain is counts/ms when Device DPI is zero, and normalized inches/second
            // when Device DPI is nonzero. The missing/invalid DPI case is rejected above.
            if (configuredDpi > 0)
            {
                rawX *= 1000.0 / configuredDpi;
                rawY *= 1000.0 / configuredDpi;
            }
            if (!double.IsFinite(rawX) || !double.IsFinite(rawY)) continue;

            // The speed cap is applied to the vector before Domain in both input modes.
            double magnitude = Math.Sqrt(rawX * rawX + rawY * rawY);
            if (syncProfile.InputSpeedCap > 0 && magnitude > syncProfile.InputSpeedCap)
            {
                double scale = syncProfile.InputSpeedCap / magnitude;
                rawX *= scale;
                rawY *= scale;
            }
            if (combined)
            {
                double speed = CombinedCurveSpeed(syncProfile, rawX, rawY, out double rangeWeight);
                if (!double.IsFinite(speed) || speed < 0) continue;
                try
                {
                    var result = RawAccelSynchronousSettingsFinder.EvaluateCurve(
                        syncProfile.X, speed, rangeWeight);
                    AddBand(result.TransitionProgress, timed.DeltaMilliseconds,
                        ref lowMs, ref transitionMs, ref highMs);
                    if (speed >= syncProfile.X.JumpInput) aboveMs += timed.DeltaMilliseconds;
                    evaluated++;
                }
                catch (Exception) { }
            }
            else
            {
                if (Supported(syncProfile.X))
                {
                    double speed = AxisCurveSpeed(syncProfile, rawX, vertical: false);
                    try
                    {
                        var result = RawAccelSynchronousSettingsFinder.EvaluateCurve(
                            syncProfile.X, speed, syncProfile.RangeX);
                        AddBand(result.TransitionProgress, timed.DeltaMilliseconds,
                            ref horizontalLowMs, ref horizontalTransitionMs, ref horizontalHighMs);
                        if (speed >= syncProfile.X.JumpInput) xAboveMs += timed.DeltaMilliseconds;
                        horizontalEvaluated++;
                        evaluated++;
                    }
                    catch (Exception) { }
                }
                if (Supported(syncProfile.Y))
                {
                    double speed = AxisCurveSpeed(syncProfile, rawY, vertical: true);
                    try
                    {
                        var result = RawAccelSynchronousSettingsFinder.EvaluateCurve(
                            syncProfile.Y, speed, syncProfile.RangeY);
                        AddBand(result.TransitionProgress, timed.DeltaMilliseconds,
                            ref verticalLowMs, ref verticalTransitionMs, ref verticalHighMs);
                        if (speed >= syncProfile.Y.JumpInput) yAboveMs += timed.DeltaMilliseconds;
                        verticalEvaluated++;
                        evaluated++;
                    }
                    catch (Exception) { }
                }
            }
        }

        if (evaluated == 0)
            return EmptyCurveExposure("No samples could be evaluated against the configured curve.");

        if (combined)
            return ExposureFromMilliseconds("Whole/Combined", evaluated,
                lowMs, transitionMs, highMs,
                "Driver-faithful static curve input speed after cap/Domain/Lp and directional Range interpolation.",
                "Time-weighted by valid per-sample dt; Auto mode remains an inter-arrival estimate.",
                syncProfile.X.Mode == "jump" ? aboveMs : null);

        int axisEvaluated = horizontalEvaluated + verticalEvaluated;
        double totalExposureMs = horizontalLowMs + horizontalTransitionMs + horizontalHighMs
            + verticalLowMs + verticalTransitionMs + verticalHighMs;
        return new RawAccelOriginalInputCurveExposure
        {
            Available = axisEvaluated > 0 && totalExposureMs > 0,
            Mode = "By Component",
            EvaluatedAxisSamples = axisEvaluated,
            ExposureMilliseconds = totalExposureMs,
            LowPlateauMilliseconds = horizontalLowMs + verticalLowMs,
            TransitionMilliseconds = horizontalTransitionMs + verticalTransitionMs,
            HighPlateauMilliseconds = horizontalHighMs + verticalHighMs,
            LowPlateauPercent = Percent(horizontalLowMs + verticalLowMs, totalExposureMs),
            TransitionPercent = Percent(horizontalTransitionMs + verticalTransitionMs, totalExposureMs),
            HighPlateauPercent = Percent(horizontalHighMs + verticalHighMs, totalExposureMs),
            ExposureWeighting = "Time-weighted per evaluated axis; Auto mode remains an inter-arrival estimate.",
            Horizontal = ExposureFromMilliseconds("X", horizontalEvaluated,
                horizontalLowMs, horizontalTransitionMs, horizontalHighMs,
                "X component speed; X Domain and X Range.",
                "Time-weighted by valid per-sample dt.", syncProfile.X.Mode == "jump" ? xAboveMs : null),
            Vertical = ExposureFromMilliseconds("Y", verticalEvaluated,
                verticalLowMs, verticalTransitionMs, verticalHighMs,
                "Y component speed; Y Domain and Y Range.",
                "Time-weighted by valid per-sample dt.", syncProfile.Y.Mode == "jump" ? yAboveMs : null),
            ThresholdDefinition = "Low: effective sensitivity transition progress < 10%; Transition: 10–90%; High: > 90%.",
            Status = "Computed independently for the supported components that are configured."
        };
    }

    static double CombinedCurveSpeed(
        RawAccelSyncProfile profile,
        double speedX,
        double speedY,
        out double rangeWeight)
    {
        double x = speedX, y = speedY;
        double angle = x <= 1e-12 ? Math.PI / 2 : Math.Atan(y / x);
        double domainX = Math.Abs(x * profile.DomainX);
        double domainY = Math.Abs(y * profile.DomainY);
        double lp = profile.LpNorm >= 16
            ? Math.Max(domainX, domainY)
            : Math.Pow(Math.Pow(domainX, profile.LpNorm) + Math.Pow(domainY, profile.LpNorm),
                1.0 / profile.LpNorm);
        rangeWeight = profile.RangeX + (2.0 / Math.PI) * angle * (profile.RangeY - profile.RangeX);
        return lp;
    }

    static double AxisCurveSpeed(RawAccelSyncProfile profile, double speed, bool vertical)
    {
        return speed * (vertical ? profile.DomainY : profile.DomainX);
    }

    static void AddBand(
        double progress,
        double elapsedMilliseconds,
        ref double lowMilliseconds,
        ref double transitionMilliseconds,
        ref double highMilliseconds)
    {
        if (!double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds <= 0) return;
        if (progress < 0.10) lowMilliseconds += elapsedMilliseconds;
        else if (progress > 0.90) highMilliseconds += elapsedMilliseconds;
        else transitionMilliseconds += elapsedMilliseconds;
    }

    static RawAccelOriginalInputCurveExposure ExposureFromMilliseconds(
        string mode,
        int evaluatedSamples,
        double lowMilliseconds,
        double transitionMilliseconds,
        double highMilliseconds,
        string status,
        string weighting, double? jumpMs) => new()
    {
        Available = evaluatedSamples > 0 && lowMilliseconds + transitionMilliseconds + highMilliseconds > 0,
        Mode = mode,
        EvaluatedAxisSamples = evaluatedSamples,
        ExposureMilliseconds = lowMilliseconds + transitionMilliseconds + highMilliseconds,
        LowPlateauMilliseconds = lowMilliseconds,
        TransitionMilliseconds = transitionMilliseconds,
        HighPlateauMilliseconds = highMilliseconds,
        LowPlateauPercent = Percent(lowMilliseconds, lowMilliseconds + transitionMilliseconds + highMilliseconds),
        TransitionPercent = Percent(transitionMilliseconds, lowMilliseconds + transitionMilliseconds + highMilliseconds),
        HighPlateauPercent = Percent(highMilliseconds, lowMilliseconds + transitionMilliseconds + highMilliseconds),
        ExposureWeighting = weighting,
        AtOrAboveJumpInputPercent = jumpMs.HasValue ? Percent(jumpMs.Value, lowMilliseconds + transitionMilliseconds + highMilliseconds) : null,
        ThresholdDefinition = "Low: effective sensitivity transition progress < 10%; Transition: 10–90%; High: > 90%.",
        Status = status
    };

    static double? Percent(double value, double total) =>
        total > 0 ? value * 100.0 / total : null;

    static double? Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0) return null;
        double position = Math.Clamp(percentile, 0, 1) * (sorted.Length - 1);
        int lower = (int)Math.Floor(position), upper = (int)Math.Ceiling(position);
        if (lower == upper) return sorted[lower];
        double fraction = position - lower;
        return sorted[lower] * (1 - fraction) + sorted[upper] * fraction;
    }

    static RawAccelOriginalInputSpeedDistribution EmptyDistribution(string status) => new()
    {
        Status = status,
        Unit = "not_combinable"
    };

    static RawAccelOriginalInputCurveExposure EmptyCurveExposure(string status) => new()
    {
        Status = status,
        ThresholdDefinition = "Low: transition progress < 10%; Transition: 10–90%; High: > 90%."
    };
}

public sealed class RawAccelOriginalInputSummary
{
    public int SchemaVersion { get; init; } = 1;
    public string Source { get; init; } = "Raw Accel setExtraInfo ExtraInformation original counts";
    public string Status { get; init; } = "unavailable";
    public bool ConsentGranted { get; init; }
    public bool ConsentRevoked { get; init; }
    public string ConsentStatus { get; init; } = "not_consented";
    public string ConsentSource { get; init; } = "";
    public DateTimeOffset? ConsentAtUtc { get; init; }
    public List<RawAccelOriginalInputConsentEvent> ConsentEvents { get; init; } = new();
    public int CandidatePackets { get; init; }
    public int TrustedPackets { get; init; }
    public int RejectedPackets { get; init; }
    public int DroppedRawInputPackets { get; init; }
    public int CaptureCallbackErrors { get; init; }
    public int CaptureReadErrors { get; init; }
    public int NonMonotonicTimestamps { get; init; }
    public int InvalidIntervals { get; init; }
    public int LongInterarrivalGaps { get; init; }
    public int ClampedIntervals { get; init; }
    public int DistinctDevices { get; init; }
    public string TimingConfidence { get; init; } = "unavailable";
    public string[] TimingSources { get; init; } = Array.Empty<string>();
    public RawAccelOriginalInputSpeedDistribution Speed { get; init; } = new();
    public List<RawAccelOriginalInputDeviceSummary> Devices { get; init; } = new();
    public List<string> Limitations { get; init; } = new();
}

public sealed class RawAccelOriginalInputDeviceSummary
{
    public string DevicePath { get; init; } = "";
    public string? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public string? ProfileName { get; init; }
    public string ConfigurationSource { get; init; } = "";
    public double? DeviceDpi { get; init; }
    public string DpiNormalizationState { get; init; } = "unknown_or_invalid";
    public double? PollingRateHz { get; init; }
    public bool PollTimeLock { get; init; }
    public string[] TimingSources { get; init; } = Array.Empty<string>();
    public int InvalidIntervals { get; init; }
    public int NonMonotonicTimestamps { get; init; }
    public int LongInterarrivalGaps { get; init; }
    public int ClampedIntervals { get; init; }
    public RawAccelOriginalInputSpeedDistribution Speed { get; init; } = new();
    public List<RawAccelOriginalInputTaskSummary> Tasks { get; init; } = new();
    public RawAccelOriginalInputCurveExposure CurveExposure { get; init; } = new();
}

public sealed record OriginalAxisMotion(int Pairs, double InputMeanX, double InputMeanY,
    double InputPeakX, double InputPeakY, double OutputCountsPerMsX, double OutputCountsPerMsY,
    double? TravelRatioX, double? TravelRatioY);

public sealed class RawAccelOriginalInputTaskSummary
{
    public OriginalAxisMotion? Motion { get; init; }
    public string Task { get; init; } = "";
    public RawAccelOriginalInputSpeedDistribution Speed { get; init; } = new();
    public RawAccelOriginalInputCurveExposure CurveExposure { get; init; } = new();
}

public sealed record RawAccelOriginalInputSpeedDistribution
{
    public bool Available { get; init; }
    public int Samples { get; init; }
    public string Unit { get; init; } = "";
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? Mean { get; init; }
    public double? P10 { get; init; }
    public double? P25 { get; init; }
    public double? P50 { get; init; }
    public double? P75 { get; init; }
    public double? P90 { get; init; }
    public double? P95 { get; init; }
    public double? P99 { get; init; }
    public double? MeanIntervalMilliseconds { get; init; }
    public double? IntervalCoefficientOfVariation { get; init; }
    public string Status { get; init; } = "unavailable";
}

public sealed class RawAccelOriginalInputCurveExposure
{
    public bool Available { get; init; }
    public string Mode { get; init; } = "";
    public int EvaluatedAxisSamples { get; init; }
    public double ExposureMilliseconds { get; init; }
    public double LowPlateauMilliseconds { get; init; }
    public double TransitionMilliseconds { get; init; }
    public double HighPlateauMilliseconds { get; init; }
    public string ExposureWeighting { get; init; } = "unavailable";
    public double? LowPlateauPercent { get; init; }
    public double? TransitionPercent { get; init; }
    public double? HighPlateauPercent { get; init; }
    public double? AtOrAboveJumpInputPercent { get; init; }
    public string ThresholdDefinition { get; init; } = "";
    public string Status { get; init; } = "unavailable";
    public RawAccelOriginalInputCurveExposure? Horizontal { get; init; }
    public RawAccelOriginalInputCurveExposure? Vertical { get; init; }
}