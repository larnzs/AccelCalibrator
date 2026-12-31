using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>
/// Deterministic, headless regression checks for the Synchronous Settings Finder's DPI resolver,
/// official response semantics, controlled-variable guard and Pareto comparison.
/// Run with --dev --rawaccel-synchronous-settings-check.
/// </summary>
public static class RawAccelSynchronousSettingsFinderCheck
{
    public static int Run()
    {
        int failures = 0;
        void Check(string name, bool pass)
        {
            Console.WriteLine($"[rawaccel-sync-check] {(pass ? "PASS" : "FAIL")} {name}");
            if (!pass) failures++;
        }

        var baseState = CreateState(outputDpi: 1000, defaultDpi: 0);
        foreach (var (dpi, min, max) in new[]
        {
            (400, 1.0, 5.0),
            (800, 2.0, 10.0),
            (1600, 4.0, 20.0),
            (3200, 8.0, 40.0),
        })
        {
            var preflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
                dpi, RawAccelSynchronousSettingsFinder.FixedGameSensitivity, baseState, "default");
            Check($"unnormalized {dpi} DPI bracket scales from the 400-DPI reference",
                preflight.CanRun
                && Math.Abs((preflight.Dpi.SyncSpeedMinimum ?? -1) - min) < 1e-9
                && Math.Abs((preflight.Dpi.SyncSpeedMaximum ?? -1) - max) < 1e-9
                && preflight.Dpi.Normalization == RawAccelDpiNormalizationState.Disabled);
        }

        var normalizedState = CreateState(
            outputDpi: 1000,
            defaultDpi: 0,
            devices: new[] { new RawAccelSettingsService.Device("mouse", "device-1", "default", false, 800, 1000) });
        var normalized = RawAccelSynchronousSettingsFinder.BuildPreflight(
            1600, RawAccelSynchronousSettingsFinder.FixedGameSensitivity, normalizedState, "default");
        Check("device DPI normalization uses the fixed 1000-DPI reference without multiplying sensor DPI again",
            normalized.CanRun
            && normalized.Dpi.Normalization == RawAccelDpiNormalizationState.Enabled
            && Math.Abs((normalized.Dpi.SyncSpeedMinimum ?? -1) - 2.5) < 1e-9
            && Math.Abs((normalized.Dpi.SyncSpeedMaximum ?? -1) - 12.5) < 1e-9
            && normalized.Dpi.Unit == RawAccelSyncSpeedUnit.NormalizedInchesPerSecond);

        var inheritedDefault = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, RawAccelSynchronousSettingsFinder.FixedGameSensitivity,
            CreateState(outputDpi: 1000, defaultDpi: 1000,
                devices: new[] { new RawAccelSettingsService.Device("mouse", "device-inherit", "default", false, null, 1000) }),
            "default");
        Check("an unconfigured per-device DPI inherits the unambiguous Raw Accel default-device DPI",
            inheritedDefault.CanRun
            && inheritedDefault.Dpi.Normalization == RawAccelDpiNormalizationState.Enabled
            && Math.Abs((inheritedDefault.Dpi.SyncSpeedMinimum ?? -1) - 2.5) < 1e-9);

        var explicitZero = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, RawAccelSynchronousSettingsFinder.FixedGameSensitivity,
            CreateState(outputDpi: 1000, defaultDpi: 1000,
                devices: new[] { new RawAccelSettingsService.Device("mouse", "device-zero", "default", false, 0, 1000) }),
            "default");
        Check("an explicit device DPI of zero overrides the default and keeps normalization OFF",
            explicitZero.CanRun
            && explicitZero.Dpi.Normalization == RawAccelDpiNormalizationState.Disabled
            && Math.Abs((explicitZero.Dpi.SyncSpeedMinimum ?? -1) - 2.0) < 1e-9);

        var ambiguousState = CreateState(
            outputDpi: 1000,
            defaultDpi: 0,
            devices: new[]
            {
                new RawAccelSettingsService.Device("mouse A", "device-A", "default", false, 400, 1000),
                new RawAccelSettingsService.Device("mouse B", "device-B", "default", false, 800, 1000),
            });
        var ambiguous = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, RawAccelSynchronousSettingsFinder.FixedGameSensitivity, ambiguousState, "default");
        Check("multiple devices sharing a profile do not guess which Device DPI applies",
            !ambiguous.CanRun && !ambiguous.Dpi.IsKnown
            && ambiguous.Dpi.Normalization == RawAccelDpiNormalizationState.Unknown);

        var wrongOutput = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, RawAccelSynchronousSettingsFinder.FixedGameSensitivity,
            CreateState(outputDpi: 1200, defaultDpi: 0), "default");
        Check("Output DPI other than the fixed 1000 reference blocks the Finder",
            !wrongOutput.CanRun && !wrongOutput.OutputDpiIsStandard
            && wrongOutput.BlockingReasons.Any(x => x.Contains("Output DPI", StringComparison.OrdinalIgnoreCase)));

        var wrongGameSens = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 1.0, baseState, "default");
        Check("game sensitivity is validated but never mutated",
            !wrongGameSens.CanRun
            && wrongGameSens.BlockingReasons.Any(x => x.Contains("Game Sensitivity", StringComparison.OrdinalIgnoreCase)));

        var gainOn = RawAccelSyncAxis.Create(true, 1.5, 1.0, 5.0, 0.5);
        var lowSpeed = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, 0);
        var atAnchorGain = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, 5.0);
        Check("Gain ON has a finite, non-zero low-speed effective-sensitivity limit",
            lowSpeed.EffectiveSensitivity > 0 && double.IsFinite(lowSpeed.EffectiveSensitivity));
        Check("Gain ON distinguishes instantaneous Gain from running-average effective sensitivity",
            Math.Abs(atAnchorGain.ActualGain - 1.0) < 1e-9
            && double.IsFinite(atAnchorGain.EffectiveSensitivity)
            && Math.Abs(atAnchorGain.EffectiveSensitivity - atAnchorGain.ActualGain) > 1e-4);

        var summary = RawAccelSynchronousSettingsFinder.SummarizeCurve(gainOn, 5.0);
        Check("curve summary derives transition, steepest region and elasticity",
            summary.LowRegionSamples > 0 && summary.HighRegionSamples > 0
            && summary.TransitionWidthRatio is > 1
            && summary.SteepestTransitionSpeed is > 0
            && summary.MaximumResponseElasticity is > 0);

        var diagnosis = RawAccelSynchronousSettingsFinder.Diagnose(new RawAccelSyncTaskMetrics(
            "overshoot", FlickTrials: 20, FlickHits: 18, FlickOvershootRate: 0.35,
            FlickUnderreachRate: 0.02, ValidBlocks: 3));
        Check("symptom diagnosis proposes a single-variable discriminating test",
            diagnosis.Count > 0 && diagnosis[0].Pattern.Contains("overshoot", StringComparison.OrdinalIgnoreCase)
            && diagnosis[0].DiscriminatingNextTest.Contains("Sync Speed", StringComparison.OrdinalIgnoreCase));

        var gainOff = RawAccelSyncAxis.Create(false, 1.5, 1.0, 5.0, 0.5);
        var legacyAtAnchor = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOff, 5.0);
        Check("Gain OFF labels the selected legacy function as sensitivity at the Sync Speed anchor",
            Math.Abs(legacyAtAnchor.EffectiveSensitivity - 1.0) < 1e-9
            && double.IsFinite(legacyAtAnchor.ActualGain));

        const double testSpeed = 3.7;
        const double h = 1e-4;
        var centre = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOff, testSpeed);
        var before = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOff, testSpeed - h);
        var after = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOff, testSpeed + h);
        double numericGain = (after.OutputVelocity - before.OutputVelocity) / (2 * h);
        Check("Gain OFF actual Gain equals the derivative of output velocity",
            Math.Abs(numericGain - centre.ActualGain) < 2e-3);
        Check("response elasticity equals Actual Gain / Effective Sensitivity",
            centre.ResponseElasticity.HasValue
            && Math.Abs(centre.ResponseElasticity.Value - centre.ActualGain / centre.EffectiveSensitivity) < 1e-9);

        var domainProfile = CreateProfile(outputDpi: 1000, defaultDpi: 0,
            domainX: 2, inputCap: 2, syncSpeed: 5);
        var cappedCurve = RawAccelSynchronousSettingsFinder.BuildProfileCurve(domainProfile, vertical: false);
        Check("profile curve uses post-Domain Sync Speed and applies the pre-Domain speed cap once",
            cappedCurve.Count > 0 && Math.Abs(cappedCurve[^1].InputSpeed - 4.0) < 1e-9);

        var baseline = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(
            outputDpi: 1000, defaultDpi: 0, syncSpeed: 5));
        var changed = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(
            outputDpi: 1000, defaultDpi: 0, syncSpeed: 6));
        Check("controlled-variable guard accepts an isolated Sync Speed change",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, changed, out string parameter)
            && parameter == "X Sync Speed");

        var candidateA = new RawAccelSyncTaskMetrics(
            "A", FlickTrials: 20, FlickHits: 18, MedianFlickAcquisitionMs: 300,
            FlickOvershootRate: 0.10, MicroTrials: 20, MicroHits: 16,
            MedianMicroEndpointErrorRadii: 0.30, MicroCorrectionCount: 2,
            MicroPathEfficiency: 0.75, TrackingNormalizedErrorRms: 0.45,
            TrackingJitterRms: 0.20, ValidBlocks: 4);
        var candidateB = new RawAccelSyncTaskMetrics(
            "B", FlickTrials: 20, FlickHits: 16, MedianFlickAcquisitionMs: 330,
            FlickOvershootRate: 0.15, MicroTrials: 20, MicroHits: 19,
            MedianMicroEndpointErrorRadii: 0.18, MicroCorrectionCount: 1,
            MicroPathEfficiency: 0.85, TrackingNormalizedErrorRms: 0.35,
            TrackingJitterRms: 0.15, ValidBlocks: 4);
        var dominated = new RawAccelSyncTaskMetrics(
            "C", FlickTrials: 20, FlickHits: 12, MedianFlickAcquisitionMs: 420,
            FlickOvershootRate: 0.35, MicroTrials: 20, MicroHits: 11,
            MedianMicroEndpointErrorRadii: 0.55, MicroCorrectionCount: 4,
            MicroPathEfficiency: 0.50, TrackingNormalizedErrorRms: 0.70,
            TrackingJitterRms: 0.35, ValidBlocks: 4);
        var frontier = RawAccelSynchronousSettingsFinder.ParetoFrontier(
            new[] { candidateA, candidateB, dominated });
        Check("Pareto selection preserves Flick-vs-Micro/Tracking trade-offs and removes a dominated candidate",
            frontier.Count == 2
            && frontier.Any(x => x.CandidateId == "A")
            && frontier.Any(x => x.CandidateId == "B")
            && frontier.All(x => x.CandidateId != "C"));

        var recommendationState = CreateState(outputDpi: 1000, defaultDpi: 0);
        var recommendationPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, RawAccelSynchronousSettingsFinder.FixedGameSensitivity, recommendationState, "default");
        var baselineProfile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0, syncSpeed: 5));
        var winningProfile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0, syncSpeed: 6));
        var baselineMetrics = new RawAccelSyncTaskMetrics(
            "baseline", FlickTrials: 20, FlickHits: 10, MedianFlickAcquisitionMs: 400,
            FlickOvershootRate: 0.35, MedianFlickOvershootRadii: 0.35,
            FlickUnderreachRate: 0.20, MedianFlickUnderreachRadii: 0.25,
            MicroTrials: 20, MicroHits: 10, MedianMicroEndpointErrorRadii: 0.80,
            MicroCorrectionCount: 4, MicroPathEfficiency: 0.40,
            TrackingNormalizedErrorRms: 0.80, TrackingJitterRms: 0.50,
            TrackingReversalError: 0.70, ValidBlocks: 4);
        var winningMetrics = new RawAccelSyncTaskMetrics(
            "winner", FlickTrials: 20, FlickHits: 18, MedianFlickAcquisitionMs: 300,
            FlickOvershootRate: 0.10, MedianFlickOvershootRadii: 0.20,
            FlickUnderreachRate: 0.02, MedianFlickUnderreachRadii: 0.05,
            MicroTrials: 20, MicroHits: 18, MedianMicroEndpointErrorRadii: 0.20,
            MicroCorrectionCount: 1, MicroPathEfficiency: 0.85,
            TrackingNormalizedErrorRms: 0.25, TrackingJitterRms: 0.10,
            TrackingReversalError: 0.20, ValidBlocks: 4);
        var holdoutMetrics = winningMetrics with
        {
            FlickHits = 17,
            MedianFlickAcquisitionMs = 310,
            FlickOvershootRate = 0.15,
            MicroHits = 17,
            MedianMicroEndpointErrorRadii = 0.22,
            MicroPathEfficiency = 0.83,
            TrackingNormalizedErrorRms = 0.27,
            TrackingJitterRms = 0.11,
            TrackingReversalError = 0.22,
        };
        var baselineRecord = CreateRunRecord("baseline", baselineProfile, baselineMetrics,
            recommendationPreflight.Dpi, DateTimeOffset.UtcNow.AddMinutes(-3), isHoldout: false);
        var winnerRecord = CreateRunRecord("winner", winningProfile, winningMetrics,
            recommendationPreflight.Dpi, DateTimeOffset.UtcNow.AddMinutes(-2), isHoldout: false);
        var holdoutRecord = CreateRunRecord("winner", winningProfile, holdoutMetrics,
            recommendationPreflight.Dpi, DateTimeOffset.UtcNow.AddMinutes(-1), isHoldout: true);
        var recommendation = RawAccelSyncSettingsHistory.Recommendation(
            new[] { baselineRecord, winnerRecord, holdoutRecord });
        Check("history requires one controlled parameter and accepts a passing independent holdout",
            recommendation.Status == "Holdout-confirmed candidate"
            && recommendation.CandidateId == "winner"
            && recommendation.Confidence == "Medium");

        var badContextRecord = CreateRunRecord("bad-context", winningProfile, winningMetrics,
            recommendationPreflight.Dpi, DateTimeOffset.UtcNow, isHoldout: false) with { MouseSensorDpi = 1600 };
        var contextGuard = RawAccelSyncSettingsHistory.Recommendation(new[] { baselineRecord, badContextRecord });
        Check("candidate history blocks comparisons when Mouse Sensor DPI changes",
            contextGuard.Status == "Confounded experiment context");

        var failingHoldoutRecord = CreateRunRecord("winner", winningProfile,
            holdoutMetrics with { FlickHits = 5 }, recommendationPreflight.Dpi,
            DateTimeOffset.UtcNow, isHoldout: true);
        var failingHoldout = RawAccelSyncSettingsHistory.Recommendation(
            new[] { baselineRecord, winnerRecord, failingHoldoutRecord });
        Check("holdout regression prevents a candidate recommendation",
            failingHoldout.Status == "Holdout failed" && failingHoldout.CandidateId == null);

        Console.WriteLine(failures == 0
            ? "[rawaccel-sync-check] RESULT: PASS"
            : $"[rawaccel-sync-check] RESULT: FAIL ({failures})");
        return failures;
    }

    static RawAccelSyncSettingsRunRecord CreateRunRecord(
        string candidateId,
        RawAccelSyncProfile profile,
        RawAccelSyncTaskMetrics metrics,
        RawAccelSyncDpiResolution dpi,
        DateTimeOffset created,
        bool isHoldout) =>
        new(
            1,
            Guid.NewGuid().ToString("N"),
            created,
            candidateId,
            profile.Name + "|" + profile.X.SyncSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            profile.Name,
            800,
            RawAccelSynchronousSettingsFinder.FixedGameSensitivity,
            122,
            61,
            "Hybrid",
            1000,
            null,
            null,
            null,
            dpi,
            profile,
            metrics,
            true,
            isHoldout,
            1200,
            1200);

    static RawAccelSettingsService.State CreateState(
        double outputDpi,
        double defaultDpi,
        IReadOnlyList<RawAccelSettingsService.Device>? devices = null,
        double domainX = 1,
        double inputCap = 0,
        double syncSpeed = 5)
    {
        var axis = new RawAccelSettingsService.Axis(
            "synchronous", true, null, 0, 0, null, null, 0.5,
            null, null, 1, 1.5, null, null, null, null, syncSpeed, null);
        var profile = new RawAccelSettingsService.Profile(
            "default", axis, axis, outputDpi, 1, 1, 1,
            domainX, 1, 1, 1, true, 2, 0, 0, 0, 0, 0, inputCap);
        var discovery = new RawAccelSettingsService.Discovery(
            "settings.json", true, "self-test fixture", null, null, null, false, "fixture");
        return new RawAccelSettingsService.State(
            discovery, "valid", "1.7.0", false, false, defaultDpi, 0,
            new[] { profile }, devices ?? Array.Empty<RawAccelSettingsService.Device>(), null);
    }

    static RawAccelSettingsService.Profile CreateProfile(
        double outputDpi,
        double defaultDpi,
        double domainX = 1,
        double inputCap = 0,
        double syncSpeed = 5)
    {
        return CreateState(outputDpi, defaultDpi, domainX: domainX, inputCap: inputCap, syncSpeed: syncSpeed).Profiles[0];
    }
}
