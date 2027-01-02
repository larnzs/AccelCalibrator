using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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

        Check("Missing response times are JSON-safe and cannot bias a finite median",
            RawAccelSyncTrialAnalyzer.Median(new[] { double.NaN, double.NaN }) == null
            && RawAccelSyncTrialAnalyzer.Median(new[] { double.NaN, 10d, 20d, double.PositiveInfinity }) == 15d);
        Check("OA72 keeps requested pitch displacement at both floor and ceiling",
            new[] { -80f, -3f, 0f, 16f, 80f }.All(start =>
                new[] { -14.15f, -8f, 0f, 8f, 14.15f }.All(offset =>
                {
                    float anchor = RawAccelSynchronousSettingsFinderMode.FeasibleStartPitch(start, offset, -2f);
                    return anchor >= -2f && anchor <= 16f && anchor + offset >= -2.0001f
                        && anchor + offset <= 16.0001f;
                })));
        var timingMode = new RawAccelSynchronousSettingsFinderMode();
        Check("Synchronous Finder is phase-completed and cannot be truncated by the generic timed-drill duration",
            !timingMode.Timed && timingMode.Done == false);

        var baseState = CreateState(outputDpi: 1000, defaultDpi: 0);
        var sourceView = new Game.PlayerView { BaseFov = Game.PlayerView.HorizontalFov(true, 90, 16f / 9), VerticalRatio = 0.5f };
        sourceView.Look(new Godot.Vector2(100, 100), Game.PlayerView.CanonicalSens(2, true), 1);
        Check("Source yaw and independent vertical scale", Math.Abs(sourceView.Yaw - 4.4) < 1e-5 && Math.Abs(sourceView.Pitch + 2.2) < 1e-5);
        Check("Source Hor+ and VALORANT FOV", Math.Abs(sourceView.HFov - 106.2602) < 0.001
            && Math.Abs(Game.PlayerView.HorizontalFov(true, 90, 4f / 3) - 90) < 0.001
            && Game.PlayerView.HorizontalFov(false, 90, 4f / 3) == 103);
        Check("Changing units preserves physical sensitivity", Math.Abs(Game.PlayerView.DisplaySens(
            Game.PlayerView.CanonicalSens(1.85f, true), true) - 1.85) < 1e-6);

        JumpCalibrationChecks.Run(Check, baseState);
        var temp = Directory.CreateTempSubdirectory("vt-raw-");
        try
        {
            string file = Path.Combine(temp.FullName, "settings.json");
            const string fixture = """
                {"profiles":[{"name":"p","Output DPI":750,"Whole or horizontal accel parameters":{"mode":"synchronous","syncSpeed":4,"gamma":1,"motivity":1.5,"smooth":0.5},
                "Vertical accel parameters":{"mode":"synchronous","syncSpeed":6,"gamma":1,"motivity":1.5,"smooth":0.5},
                "Input speed calculation parameters":{"Whole/combined accel (set false for 'by component' mode)":false}},
                {"name":"keep","custom":123}],"deviceExtra":"preserve"}
                """;
            File.WriteAllText(file, fixture);
            var trial = new RawAccelTrial(file, "p");
            CalibrationChecks.Run(Check,trial);
            var axisY = trial.Fields.Single(f => f.Label == "Y · syncSpeed");
            var scale = trial.Fields.Single(f => f.Key == "Output DPI");
            var scaled = RawAccelSettingsService.ParseProfiles(Encoding.UTF8.GetString(trial.Preview(scale, 1.25))).First();
            Check("Sensitivity 1.25 writes Output DPI 1250 while preserving both axes",
                scale.Value == 0.75 && scaled.OutputDpi == 1250 && scaled.Horizontal.SyncSpeed == 4 && scaled.Vertical.SyncSpeed == 6);
            foreach (string key in new[] { "motivity", "gamma", "syncSpeed" })
            {
                var field = trial.Fields.Single(f => f.Key == key && f.Label.StartsWith("X "));
                var changedProfile = RawAccelSettingsService.ParseProfiles(Encoding.UTF8.GetString(trial.Preview(field, 2.5))).First();
                Check($"One-field {key} preview round-trips into the loader",
                    (key == "motivity" ? changedProfile.Horizontal.Motivity :
                        key == "gamma" ? changedProfile.Horizontal.Gamma : changedProfile.Horizontal.SyncSpeed) == 2.5
                    && changedProfile.Vertical.SyncSpeed == 6 && changedProfile.OutputDpi == 750);
            }
            var bytes = trial.Preview(axisY, 7);
            Check("Preview leaves live profile untouched", File.ReadAllText(file) == fixture);
            bool rejected = false;
            try { trial.Apply(bytes, _ => Task.FromResult(false)).GetAwaiter().GetResult(); }
            catch (IOException) { rejected = true; }
            Check("Rejected writer rolls back the exact file", rejected && File.ReadAllText(file) == fixture);
            trial.Apply(bytes, _ => Task.FromResult(true)).GetAwaiter().GetResult();
            var updated = RawAccelSettingsService.ParseProfiles(File.ReadAllText(file));
            Check("One Y change preserves X, other profiles and unknown fields",
                updated[0].Horizontal.SyncSpeed == 4 && updated[0].Vertical.SyncSpeed == 7 &&
                updated[1].Name == "keep" && File.ReadAllText(file).Contains("preserve"));
            var next = new RawAccelTrial(file, "p");
            var savedProfile = RawAccelSyncProfile.FromSettingsProfile(updated[0]);
            var savedY = UI.RawAccelEditor.SavedChange(next, updated[0], savedProfile with
                { Y = savedProfile.Y with { SyncSpeed = 6 } });
            Check("History selects the exact saved vertical field and level", savedY.Item1 == next.Fields.Single(f => f.Label == axisY.Label)
                && savedY.Item2 == 6);
            next.Apply(next.Preview(next.Fields.Single(f => f.Label == axisY.Label), 8), _ => Task.FromResult(true)).GetAwaiter().GetResult();
            new RawAccelTrial(file, "p").Apply(null, _ => Task.FromResult(true)).GetAwaiter().GetResult();
            Check("Restart and two candidates retain original settings", File.ReadAllText(file) == fixture);
            File.AppendAllText(file, " ");
            bool stale = false;
            try { trial.Apply(bytes, _ => Task.FromResult(true)).GetAwaiter().GetResult(); }
            catch (IOException) { stale = true; }
            Check("Stale settings previews cannot overwrite external changes", stale && File.ReadAllText(file) == fixture + " ");
        }
        finally { temp.Delete(true); }

        foreach (var (dpi, min, max) in new[]
        {
            (400, 1.0, 5.0),
            (800, 2.0, 10.0),
            (1600, 4.0, 20.0),
            (3200, 8.0, 40.0),
        })
        {
            var preflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
                dpi, 0.41, baseState, "default");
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
            1600, 0.41, normalizedState, "default");
        Check("device DPI normalization uses the fixed 1000-DPI reference without multiplying sensor DPI again",
            normalized.CanRun
            && normalized.Dpi.Normalization == RawAccelDpiNormalizationState.Enabled
            && Math.Abs((normalized.Dpi.SyncSpeedMinimum ?? -1) - 2.5) < 1e-9
            && Math.Abs((normalized.Dpi.SyncSpeedMaximum ?? -1) - 12.5) < 1e-9
            && normalized.Dpi.Unit == RawAccelSyncSpeedUnit.NormalizedInchesPerSecond);

        var missingMatchedDpi = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 1000,
                devices: new[] { new RawAccelSettingsService.Device("mouse", "device-inherit", "default", false, null, 1000) }),
            "default");
        Check("a matched device with missing Device DPI remains Unknown instead of inheriting default",
            !missingMatchedDpi.CanRun && !missingMatchedDpi.Dpi.IsKnown);
        var defaultDeviceDpi = RawAccelSynchronousSettingsFinder.BuildPreflight(
            1600, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 1000, defaultDeviceDisabled: false), "default");
        Check("enabled default-device DPI resolves normalization when no per-device override exists",
            defaultDeviceDpi.CanRun
            && defaultDeviceDpi.Dpi.Normalization == RawAccelDpiNormalizationState.Enabled
            && Math.Abs((defaultDeviceDpi.Dpi.SyncSpeedMinimum ?? -1) - 2.5) < 1e-9
            && Math.Abs((defaultDeviceDpi.Dpi.SyncSpeedMaximum ?? -1) - 12.5) < 1e-9);
        var disabledDefault = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 1000, defaultDeviceDisabled: true), "default");
        Check("disabled default-device DPI is not used as a fallback",
            !disabledDefault.CanRun && !disabledDefault.Dpi.IsKnown);

        var explicitZero = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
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
            800, 0.41, ambiguousState, "default");
        Check("multiple devices sharing a profile do not guess which Device DPI applies",
            !ambiguous.CanRun && !ambiguous.Dpi.IsKnown
            && ambiguous.Dpi.Normalization == RawAccelDpiNormalizationState.Unknown);

        foreach (var output in new[] { 250d, 750d, 1000d, 1200d, 2400d })
        {
            var component = CreateState(outputDpi: output, defaultDpi: 0, combinedInput: false);
            var componentProfile = component.Profiles.Single();
            var custom = RawAccelSynchronousSettingsFinder.BuildPreflight(
                800, Game.PlayerView.CanonicalSens(1.4f, true), component, "default");
            Check($"Component mode accepts CS2 1.4 and Output DPI {output}", custom.CanRun);
            foreach (var xActive in new[] { true, false })
            {
                var mixed = xActive ? componentProfile with { Vertical = componentProfile.Vertical with { Mode = "noaccel" } }
                    : componentProfile with { Horizontal = componentProfile.Horizontal with { Mode = "noaccel" } };
                Check($"One active component (X active {xActive}) at {output} supports both tracking axes",
                    RawAccelSynchronousSettingsFinder.BuildPreflight(800, 0.33, component with
                        { Profiles = new[] { mixed } }, "default").CanRun);
            }
        }
        Check("Invalid output scale stays blocked", !RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41, CreateState(outputDpi: 0, defaultDpi: 0), "default").CanRun);

        var invalidTimeClampState = CreateState(outputDpi: 1000, defaultDpi: 0)
            with { DefaultMinimumTimeMs = 0.0, DefaultMaximumTimeMs = 100.0 };
        var invalidTimeClamp = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41, invalidTimeClampState, "default");
        Check("invalid effective Raw Accel time clamps block the Finder",
            !invalidTimeClamp.CanRun
            && invalidTimeClamp.BlockingReasons.Any(x => x.Contains("time clamp", StringComparison.OrdinalIgnoreCase)));

        var unconfirmedSensorDpi = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41, baseState, "default",
            mouseSensorDpiConfirmed: false);
        Check("legacy 800-DPI display default cannot be used until the hardware DPI is explicitly confirmed",
            !unconfirmedSensorDpi.CanRun
            && unconfirmedSensorDpi.BlockingReasons.Any(x => x.Contains("not been explicitly confirmed", StringComparison.OrdinalIgnoreCase)));

        var wrongGameSens = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, double.NaN, baseState, "default");
        Check("game sensitivity is validated but never mutated",
            !wrongGameSens.CanRun
            && wrongGameSens.BlockingReasons.Any(x => x.Contains("Game Sensitivity", StringComparison.OrdinalIgnoreCase)));

        var gainOn = RawAccelSyncAxis.Create(true, 1.5, 1.0, 5.0, 0.5);
        var lowSpeed = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, 0);
        Check("Gain ON has a finite, non-zero low-speed limit and matching derivative",
            lowSpeed.EffectiveSensitivity > 0 && double.IsFinite(lowSpeed.EffectiveSensitivity)
            && Math.Abs(lowSpeed.ActualGain - lowSpeed.EffectiveSensitivity) < 1e-10);
        var stableSample = new RawAccelSyncTaskMetrics(
            "stable-sample", FlickTrials: 18, FlickHits: 16,
            MedianFlickStableAcquisitionMs: 350, FlickStableAcquisitionCount: 12);
        Check("stable acquisition median and rate preserve the successful dwell count",
            Math.Abs((stableSample.FlickStableAcquisitionRate ?? 0) - (12.0 / 18.0)) < 1e-10
            && stableSample.MedianFlickStableAcquisitionMs == 350);
        var officialGainGolden = new[]
        {
            (Speed: 0.0, Sens: 0.666666686535, Gain: 0.666666686535),
            (Speed: 0.125, Sens: 0.666666686535, Gain: 0.666666686535),
            (Speed: 1.37, Sens: 0.666839980731, Gain: 0.667498111725),
            (Speed: 3.7, Sens: 0.687878505604, Gain: 0.772958755493),
            (Speed: 5.0, Sens: 0.742576742172, Gain: 1.073933124542),
            (Speed: 14.0, Sens: 1.163962091718, Gain: 1.494159698486),
        };
        bool goldenMatch = true;
        foreach (var expected in officialGainGolden)
        {
            var actual = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, expected.Speed);
            if (Math.Abs(actual.EffectiveSensitivity - expected.Sens) > 3e-6
                || Math.Abs(actual.ActualGain - expected.Gain) > 3e-6) goldenMatch = false;
        }
        Check("Gain ON matches official Raw Accel LUT golden values", goldenMatch);
        bool gainOnDerivativeMatches = true;
        foreach (double speed in new[] { 0.0, 0.19, 0.73, 1.37, 3.7, 6.5, 14.0 })
        {
            double derivativeStep = Math.Max(1e-7, speed * 1e-8);
            var response = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, speed);
            double at = response.OutputVelocity;
            double ahead = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, speed + derivativeStep).OutputVelocity;
            // At exact LUT knots the derivative is the slope of the segment beginning at that knot.
            if (Math.Abs((ahead - at) / derivativeStep - response.ActualGain) > 2e-4)
                gainOnDerivativeMatches = false;
        }
        Check("Gain ON Actual Gain is the derivative of driver-LUT output velocity", gainOnDerivativeMatches);

        var rangedResponse = RawAccelSynchronousSettingsFinder.EvaluateCurve(gainOn, 3.7, 0.5);
        double expectedLow = 1 + (1.0 / gainOn.Motivity - 1) * 0.5;
        double expectedHigh = 1 + (gainOn.Motivity - 1) * 0.5;
        double expectedProgress = Math.Clamp(
            (rangedResponse.EffectiveSensitivity - expectedLow) / (expectedHigh - expectedLow), 0, 1);
        Check("Gain ON transition progress uses integrated, Range-adjusted Effective Sensitivity",
            Math.Abs(rangedResponse.TransitionProgress - expectedProgress) < 1e-10);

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

        var scaledDomain = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 0, domainX: 2, domainY: 2), "default");
        Check("equal Whole-mode Domain weights scale the Sync Speed bracket once",
            scaledDomain.CanRun
            && Math.Abs((scaledDomain.Dpi.SyncSpeedMinimum ?? -1) - 4.0) < 1e-9
            && Math.Abs((scaledDomain.Dpi.SyncSpeedMaximum ?? -1) - 20.0) < 1e-9
            && Math.Abs(scaledDomain.Dpi.DomainScale - 2.0) < 1e-9);
        var unequalDomain = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 0, domainX: 2, domainY: 1), "default");
        Check("Unified preflight accepts unequalDomain", unequalDomain.CanRun);
        var unequalRange = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 0, rangeX: 1, rangeY: 0.8), "default");
        Check("Unified preflight accepts unequalRange", unequalRange.CanRun);

        var byComponent = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 0, combinedInput: false), "default");
        Check("Unified preflight accepts byComponent", byComponent.CanRun);
        var cappedPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(outputDpi: 1000, defaultDpi: 0, inputCap: 10), "default");
        Check("Unified preflight accepts cappedPreflight", cappedPreflight.CanRun);

        var domainProfile = CreateProfile(outputDpi: 1000, defaultDpi: 0,
            domainX: 2, domainY: 3, inputCap: 2, syncSpeed: 5);
        var cappedCurve = RawAccelSynchronousSettingsFinder.BuildProfileCurve(domainProfile, vertical: false);
        var cappedVerticalCurve = RawAccelSynchronousSettingsFinder.BuildProfileCurve(domainProfile, vertical: true);
        Check("profile curve uses X and Y Domain independently for the input speed cap",
            cappedCurve.Count > 0 && Math.Abs(cappedCurve[^1].InputSpeed - 4.0) < 1e-9
            && cappedVerticalCurve.Count > 0 && Math.Abs(cappedVerticalCurve[^1].InputSpeed - 6.0) < 1e-9);

        var baseline = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(
            outputDpi: 1000, defaultDpi: 0, syncSpeed: 5));
        var changed = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(
            outputDpi: 1000, defaultDpi: 0, syncSpeed: 6));
        var labPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41,
            CreateState(1000, 0, domainX: 2, domainY: 3, rangeY: 0.8, inputCap: 10,
                combinedInput: false), "default");
        Check("Unified preflight resolves both active axes",
            labPreflight.CanRun && byComponent.CanRun && labPreflight.Dpi.Bracket is { } xDomain
            && RawAccelSynchronousSettingsFinder.VerticalBracket(xDomain, 2, 3) is { } yDomain
            && Math.Abs(yDomain.Minimum - 1.5 * xDomain.Minimum) < 1e-10
            && Math.Abs(yDomain.Maximum - 1.5 * xDomain.Maximum) < 1e-10);
        var axisProbe = baseline with
        {
            Combined = false, X = baseline.X with { Gain = false }, Y = baseline.X with { Gain = false, SyncSpeed = 7 },
            DomainX = 2, DomainY = 3, RangeY = 0.8, InputSpeedCap = 5
        };
        double componentX = axisProbe.X.EvaluateMultiplier(6, 1);
        double componentY = axisProbe.Y.EvaluateMultiplier(12, 0.8);
        double expectedCapped = Math.Sqrt(9 * componentX * componentX + 16 * componentY * componentY) / 10;
        Check("3:4 vector cap precedes separate X/Y Domain and Range",
            Math.Abs(axisProbe.StaticDirectionalResponse(10, Math.Atan2(4, 3) * 180 / Math.PI) - expectedCapped) < 1e-9);
        var ratioProbe = baseline with { RangeX = 0, RangeY = 0, YxOutputDpiRatio = 2,
            LrOutputDpiRatio = 3, UdOutputDpiRatio = 4, SnapDegrees = 5, RotationDegrees = 90 };
        Check("Lab rotation then snapping preserves the correct signed direction for output ratios",
            Math.Abs(ratioProbe.StaticDirectionalResponse(5, 3) - 2) < 1e-9
            && Math.Abs(ratioProbe.StaticDirectionalResponse(5, 92) - 3) < 1e-9
            && Math.Abs(ratioProbe.StaticDirectionalResponse(5, 179) - 8) < 1e-9
            && Math.Abs(ratioProbe.StaticDirectionalResponse(5, 268) - 1) < 1e-9);
        var lpProbe = baseline with { LpNorm = 1, DomainX = 2, DomainY = 3, RangeX = 0.5, RangeY = 1 };
        Check("Combined L1 uses weighted speed and the pre-Domain reference angle for Range",
            Math.Abs(lpProbe.StaticDirectionalResponse(Math.Sqrt(2), 45) - lpProbe.X.EvaluateMultiplier(5, 0.75)) < 1e-8);
        Check("Controlled comparisons distinguish Y-only changes and reject coupled directional edits",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(axisProbe,
                axisProbe with { Y = axisProbe.Y with { Gamma = 1.4 } }, out string yOnly) && yOnly == "Y Gamma"
            && !RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(baseline,
                baseline with { DomainX = 2, DomainY = 3 }, out _)
            && !RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(baseline,
                baseline with { LrOutputDpiRatio = 1.1, UdOutputDpiRatio = 0.8 }, out _));
        Check("Local follow-up selects the nearest tested level on each side and avoids extrapolation",
            RawAccelSynchronousSettingsFinder.LocalAlternatives(baseline, "X Sync Speed",
                new[] { baseline, changed, baseline with { X = baseline.X with { SyncSpeed = 3 } },
                    baseline with { X = baseline.X with { SyncSpeed = 9 } } }).SequenceEqual(new[] { 4.0, 5.5 })
            && RawAccelSynchronousSettingsFinder.LocalAlternatives(baseline, "Input Speed Cap",
                new[] { baseline with { InputSpeedCap = 7 } }).Count == 0);
        var snapChanged = baseline with { SnapDegrees = 5 };
        Check("Angle Snapping is recognized as a single controlled parameter",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, snapChanged, out string snapParameter)
            && snapParameter == "Angle Snapping");
        var snapAndSpeedChanged = changed with { SnapDegrees = 5 };
        Check("Sync Speed plus Angle Snapping changes are rejected as confounded",
            !RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, snapAndSpeedChanged, out string confounded)
            && confounded.Contains("Confounded", StringComparison.Ordinal));
        Check("Whole/Combined mode ignores a change to the inactive Y profile axis",
            !RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, baseline with { Y = baseline.Y with { SyncSpeed = 6.0 } }, out string inactiveYParameter)
            && inactiveYParameter == "No change");
        Check("controlled-variable guard treats equal X/Y Domain changes as one shared parameter",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, baseline with { DomainX = 1.25, DomainY = 1.25 }, out string domainParameter)
            && domainParameter == "Domain");
        Check("controlled-variable guard treats equal X/Y Range changes as one shared parameter",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, baseline with { RangeX = 0.8, RangeY = 0.8 }, out string rangeParameter)
            && rangeParameter == "Range");
        Check("controlled-variable guard accepts an isolated Sync Speed change",
            RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(
                baseline, changed, out string parameter)
            && parameter == "X Sync Speed");

        var candidateA = new RawAccelSyncTaskMetrics(
            "A", FlickTrials: 20, FlickHits: 18, MedianFlickSpawnToClickMs: 300,
            FlickOvershootRate: 0.10, MicroTrials: 20, MicroHits: 16,
            MedianMicroEndpointErrorRadii: 0.30, MicroCorrectionCount: 2,
            MicroPathEfficiency: 0.75, TrackingNormalizedErrorRms: 0.45,
            TrackingJitterRms: 0.20, ValidBlocks: 4);
        var candidateB = new RawAccelSyncTaskMetrics(
            "B", FlickTrials: 20, FlickHits: 16, MedianFlickSpawnToClickMs: 330,
            FlickOvershootRate: 0.15, MicroTrials: 20, MicroHits: 19,
            MedianMicroEndpointErrorRadii: 0.18, MicroCorrectionCount: 1,
            MicroPathEfficiency: 0.85, TrackingNormalizedErrorRms: 0.35,
            TrackingJitterRms: 0.15, ValidBlocks: 4);
        var dominated = new RawAccelSyncTaskMetrics(
            "C", FlickTrials: 20, FlickHits: 12, MedianFlickSpawnToClickMs: 420,
            FlickOvershootRate: 0.35, MicroTrials: 20, MicroHits: 11,
            MedianMicroEndpointErrorRadii: 0.55, MicroCorrectionCount: 4,
            MicroPathEfficiency: 0.50, TrackingNormalizedErrorRms: 0.70,
            TrackingJitterRms: 0.35, ValidBlocks: 4);
        var frontier = RawAccelSynchronousSettingsFinder.ParetoFrontier(
            new[] { candidateA, candidateB, dominated });
        var invalidCandidate = candidateA with { CandidateId = "invalid", ValidBlocks = 0 };
        var frontierWithInvalid = RawAccelSynchronousSettingsFinder.ParetoFrontier(
            new[] { candidateA, candidateB, dominated, invalidCandidate });
        Check("session quality gate excludes invalid runs from the Pareto frontier",
            frontierWithInvalid.Count == 2 && frontierWithInvalid.All(x => x.CandidateId != "invalid"));
        Check("Pareto selection preserves Flick-vs-Micro/Tracking trade-offs and removes a dominated candidate",
            frontier.Count == 2
            && frontier.Any(x => x.CandidateId == "A")
            && frontier.Any(x => x.CandidateId == "B")
            && frontier.All(x => x.CandidateId != "C"));

        // Section 9: deterministic target-relative geometry and sequence-level analysis.
        var discrete = new[]
        {
            AimSample(0, 0.00, 3.0, 0.00),
            AimSample(0, 0.10, 1.5, 0.00),
            AimSample(0, 0.20, 0.0, 0.00),
            AimSample(0, 0.30, -0.5, 0.05),
            AimSample(0, 0.40, -0.8, 0.05),
            AimSample(0, 0.50, -1.5, 0.10),
            AimSample(0, 0.60, 0.5, 0.10),
            AimSample(0, 0.70, 0.2, 0.10, clicked: true, colliderHit: true),
        };
        var geometry = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(discrete, 0.08);
        Check("discrete trial capture derives normalized error and angular edge margin",
            geometry.NormalizedErrorRms is > 0 && geometry.EdgeMarginMinimumDeg is < 0);
        Check("target entry, centre crossing, exit and re-entry are distinct geometric events",
            geometry.FirstEntryTimeMs is > 0
            && geometry.FirstCentreCrossingTimeMs is > 0
            && geometry.TargetExitCount == 1
            && geometry.TargetReentryCount == 1);
        Check("stable acquisition requires the declared 80 ms dwell and click dwell is measured separately",
            geometry.StableAcquisitionTimeMs is > 0
            && geometry.FirstEntryToClickMs is > 0
            && geometry.OnTargetDwellBeforeClickMs is > 0);
        var microStable = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(discrete, 0.20);
        var microNotStable = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(discrete, 0.30);
        Check("Micro stable acquisition uses its separately declared continuous dwell and is reset by an exit",
            microStable.StableAcquisitionTimeMs is > 0
            && microStable.FirstEntryToStableMs is > 0
            && microNotStable.StableAcquisitionTimeMs == null);
        var gapSeparatedDwell = new[]
        {
            AimSample(22, 0.00, 0, 0), AimSample(22, 0.01, 0, 0), AimSample(22, 0.02, 0, 0),
            AimSample(22, 0.20, 0, 0), AimSample(22, 0.21, 0, 0),
        };
        var gapDwell = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(gapSeparatedDwell, 0.05);
        Check("a missing-sample interval breaks continuous dwell instead of fabricating stable acquisition",
            gapDwell.TimestampGapCount > 0 && gapDwell.StableAcquisitionTimeMs == null
            && gapDwell.LongestOnTargetDwellMs is < 50);
        var gapTransitionSamples = new[]
        {
            AimSample(24, 0.00, 3, 0), AimSample(24, 0.01, 3, 0), AimSample(24, 0.02, 3, 0),
            AimSample(24, 0.20, 0, 0), AimSample(24, 0.21, 0, 0), AimSample(24, 0.22, 0, 0),
            AimSample(24, 0.23, 3, 0), AimSample(24, 0.24, 3, 0),
            AimSample(24, 0.25, 0, 0), AimSample(24, 0.26, 0, 0),
        };
        var gapTransitions = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(gapTransitionSamples, 0.05);
        Check("target exits and re-entries are counted only across observed adjacent samples",
            gapTransitions.TimestampGapCount > 0
            && gapTransitions.TargetExitCount == 1
            && gapTransitions.TargetReentryCount == 1);
        Check("signed along-axis overshoot and orthogonal cross-track error are not conflated",
            geometry.AlongAxisOvershootDepthRadii is > 0
            && geometry.CrossTrackMissRadii is > 0
            && geometry.UndershootDepthRadii == 0);
        Check("path efficiency uses net displacement over the complete captured path",
            geometry.PathEfficiency is > 0 and <= 1
            && geometry.AngularPathLengthDeg is { } pathLength
            && geometry.NetAngularDisplacementDeg is { } netDisplacement
            && pathLength > netDisplacement);
        Check("movement onset, movement time, peak speed and braking are independently estimated",
            geometry.MovementOnsetLatencyMs is >= 0
            && geometry.MovementTimeToClickMs is > 0
            && geometry.PeakAngularSpeedDegPerSec is > 0);

        RawAccelSyncAimSample SelectionSample(int id, double time, double yaw, double pitch,
            double initialAmplitude, bool clicked = false) =>
            new(id, "Flick", time, yaw, pitch, 1.0, 18, initialAmplitude,
                "medium", "small", "short", "Horizontal Right", Clicked: clicked);
        var selectionNear = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(new[]
        {
            SelectionSample(10, 0, 3.0, 0, 3.0),
            SelectionSample(10, 0.1, 0.2, 0.1, 3.0, clicked: true),
        }, null);
        var selectionFar = RawAccelSyncTrialAnalyzer.AnalyzeDiscrete(new[]
        {
            SelectionSample(11, 0, 5.0, 0, 5.0),
            SelectionSample(11, 0.1, 0.2, 0.1, 5.0, clicked: true),
        }, null);
        Check("Fitts selection coordinate is the signed endpoint residual, independent of initial amplitude",
            selectionNear.ClickSelectionCoordinateDeg is { } nearX
            && selectionFar.ClickSelectionCoordinateDeg is { } farX
            && Math.Abs(nearX - farX) < 1e-9
            && Math.Abs(Math.Abs(nearX) - 0.2) < 1e-9);

        var fittsCaptures = new List<RawAccelSyncTrialCapture>();
        for (int i = 0; i < 5; i++)
        {
            var selected = new RawAccelSyncTrialAnalysis
            {
                ClickSelectionCoordinateDeg = new[] { 0.7, 0.9, 1.0, 1.1, 1.3 }[i],
                MovementTimeToClickMs = 250 + i * 5,
            };
            fittsCaptures.Add(new RawAccelSyncTrialCapture(
                "Flick", i, true, "hit", 20, 0.4, 4.0,
                "medium", "small", "medium", "Horizontal Right", selected,
                Array.Empty<RawAccelSyncAimSample>()));
        }
        var insufficientFitts = RawAccelSyncTrialAnalyzer.AnalyzeFittsSequences(fittsCaptures.Take(4).ToArray());
        var fitts = RawAccelSyncTrialAnalyzer.AnalyzeFittsSequences(fittsCaptures);
        Check("Fitts throughput is withheld below five successful comparable selections",
            insufficientFitts.Count == 0);
        Check("Fitts throughput is sequence-level and includes effective width, effective ID and movement time",
            fitts.Count == 1 && fitts[0].SuccessfulSelections == 5
            && fitts[0].EffectiveTargetWidthDeg > 0
            && fitts[0].EffectiveIndexOfDifficultyBits > 0
            && fitts[0].ThroughputBitsPerSecond > 0);
        var frameFixture = fittsCaptures[0] with { Samples = gapTransitionSamples };
        var reducedFixture = frameFixture.ForReview();
        Check("History projection preserves counts and exact pooled error percentiles without retaining full aim frames",
            reducedFixture.Samples.Count == 0 && reducedFixture.ReviewSampleCount == gapTransitionSamples.Length
            && RawAccelSyncTrialAnalyzer.SummarizeStrata(new[] { frameFixture }).SequenceEqual(
                RawAccelSyncTrialAnalyzer.SummarizeStrata(new[] { reducedFixture })));
        var strata = RawAccelSyncTrialAnalyzer.SummarizeStrata(fittsCaptures);
        Check("stratum reporting distinguishes task, angular size, distance, amplitude and direction margins",
            strata.Any(x => x.SummaryDimension == "overall")
            && strata.Any(x => x.SummaryDimension == "angular size")
            && strata.Any(x => x.SummaryDimension == "distance")
            && strata.Any(x => x.SummaryDimension == "amplitude")
            && strata.Any(x => x.SummaryDimension == "direction"));

        // Tracking: 256 samples at 60 Hz, with a known 50 ms delayed camera pursuit and high-frequency residual.
        var trackingSamples = new List<RawAccelSyncAimSample>();
        for (int i = 0; i < 256; i++)
        {
            double t = i / 60.0;
            double targetPhase = Math.PI * t;
            double delayedPhase = Math.PI * (t - 0.05);
            double targetYaw = 4 * Math.Sin(targetPhase);
            double targetPitch = 2.2 * Math.Sin(targetPhase * 0.63);
            double targetYawVelocity = 4 * Math.PI * Math.Cos(targetPhase);
            double targetPitchVelocity = 2.2 * Math.PI * 0.63 * Math.Cos(targetPhase * 0.63);
            double viewYaw = 4 * Math.Sin(delayedPhase);
            double viewPitch = 2.2 * Math.Sin(delayedPhase * 0.63);
            double errorYaw = viewYaw - targetYaw + 0.18 * Math.Sin(2 * Math.PI * 5 * t);
            double errorPitch = viewPitch - targetPitch + 0.12 * Math.Sin(2 * Math.PI * 4 * t);
            trackingSamples.Add(new RawAccelSyncAimSample(
                1, "Tracking", t, errorYaw, errorPitch, 0.35, 18, 4,
                "medium", "single", "periodic", "sinusoidal",
                targetYawVelocity, targetPitchVelocity, viewYaw, viewPitch));
        }
        var tracking = RawAccelSyncTrialAnalyzer.AnalyzeTracking(trackingSamples);
        Console.WriteLine($"[rawaccel-sync-check] tracking diagnostic: reversals={tracking.TargetReversalCount}, before={tracking.MedianReversalErrorBeforeRadii}, after={tracking.MedianReversalErrorAfterRadii}, lag={tracking.MedianCrosshairResponseLagMs}, reacquisition={tracking.MedianReacquisitionAfterReversalMs}");
        Check("tracking spectrum is produced only for sufficiently long, uniformly timed samples",
            tracking.SpectrumValid
            && tracking.SpectralSampleRateHz is > 50 and < 70
            && tracking.Spectrum.Count >= 64
            && tracking.TotalSpectralPower is > 0);
        Check("tracking reports target-reversal error, response lag and reacquisition separately",
            tracking.TargetReversalCount >= 4
            && tracking.MedianReversalErrorBeforeRadii.HasValue
            && tracking.MedianReversalErrorAfterRadii.HasValue
            && tracking.MedianCrosshairResponseLagMs.HasValue
            && tracking.MedianReacquisitionAfterReversalMs.HasValue);
        Check("tracking high-frequency jitter is a timestamped target-relative residual, not a physical HID claim",
            tracking.JitterResidualRmsRadii is > 0
            && tracking.JitterResidualP95Radii is > 0);
        var irregularTracking = trackingSamples.Select((x, i) => x with
            { TimeSeconds = i / 60.0 + (i % 2 == 0 ? 0 : 0.006) }).ToArray();
        var irregularSpectrum = RawAccelSyncTrialAnalyzer.AnalyzeTracking(irregularTracking);
        Check("irregular sample timing withholds frequency-domain jitter analysis",
            !irregularSpectrum.SpectrumValid
            && irregularSpectrum.SpectrumStatus.Contains("irregular", StringComparison.OrdinalIgnoreCase));

        var taskTrackingSamples = new List<RawAccelSyncAimSample>();
        for (int i = 0; i <= 160; i++)
        {
            double time = i / 80.0;
            double error = time < 0.35 ? 0.30 : 0.02;
            taskTrackingSamples.Add(new RawAccelSyncAimSample(
                23, "Tracking", time, error, 0, 0.14, 18, 1,
                "medium", "single", "sinusoidal", "horizontal", i < 20 ? 1 : -1, 0, 0, 0));
        }
        var taskTracking = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
            taskTrackingSamples, stableDwellSeconds: 0.05, reacquisitionDwellSeconds: 0.05);
        Check("Tracking stable acquisition starts after first entry plus its own uninterrupted dwell",
            taskTracking.Geometry.FirstEntryTimeMs is > 0
            && taskTracking.Geometry.StableAcquisitionTimeMs is > 0
            && taskTracking.Geometry.FirstEntryToStableMs is > 0);
        Check("Tracking stable re-acquisition requires a real post-reversal exit and a complete dwell",
            taskTracking.MedianReacquisitionAfterReversalMs is > 0
            && taskTracking.MedianStableReacquisitionAfterReversalMs.HasValue
            && taskTracking.MedianReacquisitionAfterReversalMs.HasValue
            && taskTracking.MedianStableReacquisitionAfterReversalMs.Value
                > taskTracking.MedianReacquisitionAfterReversalMs.Value
            && taskTracking.StableReacquisitionCount > 0);
        var longReacquisition = new List<RawAccelSyncAimSample>();
        for (int i = 0; i <= 300; i++)
        {
            double time = i / 80.0;
            double error = time < 0.35 ? 0.30 : 0.02;
            longReacquisition.Add(new RawAccelSyncAimSample(
                26, "Tracking", time, error, 0, 0.14, 18, 1,
                "medium", "single", "sinusoidal", "horizontal", i < 20 ? 1 : -1, 0, 0, 0));
        }
        var delayedStableTracking = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
            longReacquisition, stableDwellSeconds: 0.10, reacquisitionDwellSeconds: 2.10);
        Check("Tracking stable re-acquisition may finish after the first-entry event window when fully observed",
            delayedStableTracking.MedianReacquisitionAfterReversalMs is > 0
            && delayedStableTracking.MedianStableReacquisitionAfterReversalMs is > 2_000
            && delayedStableTracking.StableReacquisitionCount > 0);
        var reacquisitionWithBriefEntry = new List<RawAccelSyncAimSample>();
        for (int i = 0; i <= 160; i++)
        {
            double time = i / 80.0;
            double error = time < 0.35 || (time >= 0.375 && time < 0.4375) ? 0.30 : 0.02;
            reacquisitionWithBriefEntry.Add(new RawAccelSyncAimSample(
                25, "Tracking", time, error, 0, 0.14, 18, 1,
                "medium", "single", "sinusoidal", "horizontal", i < 20 ? 1 : -1, 0, 0, 0));
        }
        var delayedStableReacquisition = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
            reacquisitionWithBriefEntry, stableDwellSeconds: 0.05, reacquisitionDwellSeconds: 0.05);
        Check("Tracking can become stably reacquired on a later entry after an earlier brief re-entry",
            delayedStableReacquisition.MedianReacquisitionAfterReversalMs is > 0
            && delayedStableReacquisition.MedianStableReacquisitionAfterReversalMs.HasValue
            && delayedStableReacquisition.MedianReacquisitionAfterReversalMs.HasValue
            && delayedStableReacquisition.MedianStableReacquisitionAfterReversalMs.Value
                > delayedStableReacquisition.MedianReacquisitionAfterReversalMs.Value
            && delayedStableReacquisition.StableReacquisitionCount > 0);

        // Section 10: uncertainty calculations use independent sessions, never the frames in one run.
        Check("95% confidence intervals are withheld below three independent sessions",
            RawAccelSyncStatistics.MeanConfidenceInterval(new[] { 0.4, 0.5 }) == null);
        Check("zero-variance session samples do not fabricate a zero-width confidence interval",
            RawAccelSyncStatistics.MeanConfidenceInterval(new[] { 0.5, 0.5, 0.5 }) == null
            && RawAccelSyncStatistics.IndependentMeanDifferenceConfidenceInterval(
                new[] { 0.5, 0.5, 0.5 }, new[] { 0.7, 0.7, 0.7 }) == null);
        var ci = RawAccelSyncStatistics.MeanConfidenceInterval(new[] { 0.4, 0.5, 0.6 });
        Check("95% t confidence interval is calculated from three independent sessions",
            ci is { IndependentSessions: 3 } && ci.Lower95 < ci.Mean && ci.Upper95 > ci.Mean);
        var largeN = RawAccelSyncStatistics.MeanConfidenceInterval(
            Enumerable.Range(0, 31).Select(x => (double)x));
        Check("Student-t critical value remains above 1.96 at 30 degrees of freedom",
            largeN is not null
            && (largeN.Upper95 - largeN.Mean) / largeN.StandardError > 2.0);
        Check("independent effect size is withheld unless both baseline and candidate have three sessions",
            RawAccelSyncStatistics.IndependentCohenD(new[] { 1.0, 2.0 }, new[] { 2.0, 3.0, 4.0 }) == null);
        var effect = RawAccelSyncStatistics.IndependentCohenD(
            new[] { 1.0, 1.1, 0.9 }, new[] { 2.0, 2.1, 1.9 });
        var difference = RawAccelSyncStatistics.IndependentMeanDifferenceConfidenceInterval(
            new[] { 1.0, 1.1, 0.9 }, new[] { 2.0, 2.1, 1.9 });
        Check("independent Cohen's d and Welch difference interval use session-level observations",
            effect is { CohenD: > 0 } && difference is { CandidateMinusBaselineMean: > 0 }
            && difference.Lower95 > 0);

        Check("non-inferiority accepts a small harmful point estimate when its full CI remains inside the registered margin",
            RawAccelSyncNonInferiority.Evaluate(-0.08, -0.02, higherIsBetter: true, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.NonInferior);
        Check("non-inferiority rejects a CI wholly beyond the harmful margin",
            RawAccelSyncNonInferiority.Evaluate(-0.13, -0.11, higherIsBetter: true, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.Inferior
            && RawAccelSyncNonInferiority.Evaluate(0.11, 0.13, higherIsBetter: false, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.Inferior);
        Check("non-inferiority remains inconclusive when the adjusted interval overlaps its margin boundary",
            RawAccelSyncNonInferiority.Evaluate(-0.12, -0.08, higherIsBetter: true, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.Inconclusive
            && RawAccelSyncNonInferiority.Evaluate(0.08, 0.12, higherIsBetter: false, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.Inconclusive);
        Check("non-inferiority treats an interval touching the boundary as inconclusive",
            RawAccelSyncNonInferiority.Evaluate(-0.10, -0.02, higherIsBetter: true, margin: 0.10)
                == RawAccelSyncNonInferiorityDecision.Inconclusive);
        Check("non-inferiority rejects invalid intervals and negative or non-finite margins",
            RawAccelSyncNonInferiority.Evaluate(0.1, 0.0, higherIsBetter: true, margin: 0.1)
                == RawAccelSyncNonInferiorityDecision.Invalid
            && RawAccelSyncNonInferiority.Evaluate(0.0, 0.1, higherIsBetter: true, margin: double.NaN)
                == RawAccelSyncNonInferiorityDecision.Invalid
            && RawAccelSyncNonInferiority.Evaluate(0.0, 0.1, higherIsBetter: true, margin: -0.1)
                == RawAccelSyncNonInferiorityDecision.Invalid);

        var recommendationState = CreateState(outputDpi: 1000, defaultDpi: 0);
        var recommendationPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41, recommendationState, "default");
        var baselineProfile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0, syncSpeed: 5));
        var winningProfile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0, syncSpeed: 6));
        var baselineMetrics = new RawAccelSyncTaskMetrics(
            "baseline", FlickTrials: 18, FlickHits: 9, MedianFlickSpawnToClickMs: 400,
            FlickOvershootRate: 0.35, MedianFlickOvershootRadii: 0.35,
            FlickUnderreachRate: 0.20, MedianFlickUnderreachRadii: 0.25,
            MicroTrials: 24, MicroHits: 12, MedianMicroEndpointErrorRadii: 0.80,
            MicroCorrectionCount: 4, MicroPathEfficiency: 0.40,
            TrackingNormalizedErrorRms: 0.80, TrackingJitterRms: 0.50,
            TrackingReversalError: 0.70, ValidBlocks: 1);
        var winningMetrics = new RawAccelSyncTaskMetrics(
            "winner", FlickTrials: 18, FlickHits: 17, MedianFlickSpawnToClickMs: 300,
            FlickOvershootRate: 0.10, MedianFlickOvershootRadii: 0.20,
            FlickUnderreachRate: 0.02, MedianFlickUnderreachRadii: 0.05,
            MicroTrials: 24, MicroHits: 22, MedianMicroEndpointErrorRadii: 0.20,
            MicroCorrectionCount: 1, MicroPathEfficiency: 0.85,
            TrackingNormalizedErrorRms: 0.25, TrackingJitterRms: 0.10,
            TrackingReversalError: 0.20, ValidBlocks: 1);
        var orderPatternA = RawAccelSyncProfileOrder.Sequence("ABBA-BAAB");
        var orderPatternB = RawAccelSyncProfileOrder.Sequence("BAAB-ABBA");
        int PositionSum(string sequence, char condition) =>
            sequence.Select((value, index) => (value, index))
                .Where(x => x.value == condition).Sum(x => x.index + 1);
        Check("profile order supports both valid 8-session ABBA/BAAB rotations",
            RawAccelSyncProfileOrder.IsValidPattern("ABBA-BAAB")
            && RawAccelSyncProfileOrder.IsValidPattern("BAAB-ABBA")
            && orderPatternA == "ABBABAAB" && orderPatternB == "BAABABBA");
        Check("counterbalanced conditions have four sessions each and equal summed order positions",
            orderPatternA.Count(x => x == 'A') == 4 && orderPatternA.Count(x => x == 'B') == 4
            && PositionSum(orderPatternA, 'A') == PositionSum(orderPatternA, 'B')
            && PositionSum(orderPatternB, 'A') == PositionSum(orderPatternB, 'B'));
        Check("profile order alternates schedule patterns and rejects malformed patterns",
            RawAccelSyncProfileOrder.PatternForOrdinal(0) == "ABBA-BAAB"
            && RawAccelSyncProfileOrder.PatternForOrdinal(1) == "BAAB-ABBA"
            && RawAccelSyncProfileOrder.PatternForOrdinal(2) == "ABBA-BAAB"
            && !RawAccelSyncProfileOrder.IsValidPattern("AAAA-BBBB")
            && !RawAccelSyncProfileOrder.IsValidPattern("ABBA-BAA"));
        Check("warm-up and rest durations require finite positive user-entered values",
            RawAccelSyncProfileOrder.IsValidTiming(5, 30)
            && !RawAccelSyncProfileOrder.IsValidTiming(0, 30)
            && !RawAccelSyncProfileOrder.IsValidTiming(5, 0)
            && !RawAccelSyncProfileOrder.IsValidTiming(double.NaN, 30)
            && !RawAccelSyncProfileOrder.IsValidTiming(5, double.PositiveInfinity));

        string orderTestGroup = "profile-order-test-" + Guid.NewGuid().ToString("N");
        DateTimeOffset orderPreviewTime = DateTimeOffset.UtcNow.AddMinutes(-2);
        var orderBaselinePreview = CreateRunRecord("order-baseline", baselineProfile, baselineMetrics,
            recommendationPreflight.Dpi, orderPreviewTime, orderTestGroup, false, true);
        var orderCandidatePreview = CreateRunRecord("order-candidate", winningProfile, winningMetrics,
            recommendationPreflight.Dpi, orderPreviewTime.AddSeconds(1), orderTestGroup, false, false);
        var orderTestRecords = new List<RawAccelSyncSettingsRunRecord>
        {
            orderBaselinePreview,
            orderCandidatePreview,
        };
        var priorPilot = orderBaselinePreview with
        {
            RunId = "previous-pilot", ExperimentGroupId = "previous-pilot", CreatedUtc = orderPreviewTime.AddDays(-1),
            Metrics = orderBaselinePreview.Metrics with { FlickTrials = 10, FlickHits = 6 }
        };
        var currentPilot = orderBaselinePreview with
        {
            Metrics = orderBaselinePreview.Metrics with { FlickTrials = 10, FlickHits = 8 }
        };
        var pilotRuns = RawAccelSyncCrossFactorPowerPlanning.PilotBaselines(new[]
        {
            currentPilot, priorPilot, orderCandidatePreview, priorPilot,
            priorPilot with { RunId = "ordered", ExperimentGroupId = "scheduled", OrderScheduleId = "other" },
            priorPilot with { RunId = "next", ExperimentGroupId = "future", CreatedUtc = orderPreviewTime.AddDays(1) }
        }, currentPilot);
        var pilotSds = RawAccelSyncCrossFactorPowerPlanning.PilotDeviations(pilotRuns, false);
        Check("Pilot helper uses independent previews and percentage points, withholding constant or missing SDs",
            pilotRuns.Length == 2 && pilotSds.Count == 1 && pilotSds.TryGetValue("FlickHitRate", out var pilotHitSd)
            && Math.Abs(pilotHitSd - Math.Sqrt(200)) < 1e-8
            && RawAccelSyncCrossFactorPowerPlanning.PilotDeviations(new[] { currentPilot }, false).Count == 0);
        var powerEndpointInputs = RawAccelSyncPowerPlanning.EndpointDefinitions
            .Select(x => new RawAccelSyncPowerEndpointInput(x.MetricKey, 0.1, 0.25))
            .ToArray();
        Check("power plan requires positive pilot SD and MDE in all six declared metric units",
            RawAccelSyncPowerPlanning.EndpointDefinitions.Count == 6
            && RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(3) == 4
            && RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(4) == 4
            && RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(5) == 8
            && RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(9) == 12
            && RawAccelSyncPowerPlanning.RoundToBalancedSessionsPerCondition(0) == null);
        Check("power plan requires all six endpoints and rejects missing, zero or non-finite pilot inputs",
            !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                orderTestRecords, 0.05, 0.8, "synthetic test fixture", "synthetic test-only MDE rationale",
                powerEndpointInputs.Take(5).ToArray(), out _, out _)
            && !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                orderTestRecords, 0.05, 0.8, "synthetic test fixture", "synthetic test-only MDE rationale",
                powerEndpointInputs.Select(x => x with { PilotStandardDeviation = 0 }).ToArray(), out _, out _)
            && !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                orderTestRecords, 0.05, 0.8, "synthetic test fixture", "synthetic test-only MDE rationale",
                powerEndpointInputs.Select(x => x with { SmallestMeaningfulDifference = double.NaN }).ToArray(), out _, out _));

        string orderStartedGroup = "power-plan-started-" + Guid.NewGuid().ToString("N");
        var orderStartedBaseline = orderBaselinePreview with { ExperimentGroupId = orderStartedGroup };
        var orderStartedCandidate = orderCandidatePreview with
        {
            ExperimentGroupId = orderStartedGroup,
            OrderScheduleId = "already-started-order",
        };
        Check("power plan cannot be registered after a scheduled session has started",
            !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                new[] { orderStartedBaseline, orderStartedCandidate },
                0.05, 0.8, "synthetic test fixture", "synthetic test-only rationale",
                powerEndpointInputs, out _, out _));
        string contextDriftGroup = "power-plan-context-drift-" + Guid.NewGuid().ToString("N");
        var contextBaseline = orderBaselinePreview with { ExperimentGroupId = contextDriftGroup };
        var contextCandidate = orderCandidatePreview with { ExperimentGroupId = contextDriftGroup };
        var driftedCandidatePreview = contextCandidate with
        {
            RunId = Guid.NewGuid().ToString("N"),
            CreatedUtc = contextCandidate.CreatedUtc.AddMinutes(1),
            ExperimentContextId = "different-device-time-context",
        };
        Check("power plan rejects repeated candidate previews with changed device/game context",
            !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                new[] { contextBaseline, contextCandidate, driftedCandidatePreview },
                0.05, 0.8, "synthetic test fixture", "synthetic test rationale",
                powerEndpointInputs, out _, out _));

        string baselineDriftGroup = "power-plan-baseline-drift-" + Guid.NewGuid().ToString("N");
        var contextBaselineFirst = orderBaselinePreview with { ExperimentGroupId = baselineDriftGroup };
        var driftedBaselinePreview = contextBaselineFirst with
        {
            RunId = Guid.NewGuid().ToString("N"),
            CreatedUtc = contextBaselineFirst.CreatedUtc.AddMinutes(1),
            ExperimentContextId = "different-device-time-context",
        };
        var baselineDriftCandidate = orderCandidatePreview with { ExperimentGroupId = baselineDriftGroup };
        Check("power plan rejects repeated baseline previews with changed device/game context",
            !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                new[] { contextBaselineFirst, driftedBaselinePreview, baselineDriftCandidate },
                0.05, 0.8, "synthetic test fixture", "synthetic test rationale",
                powerEndpointInputs, out _, out _));

        int? singleComparisonN = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            0.1, 0.25, 0.05, 0.8, simultaneousComparisons: 6);
        int? expandedFamilyN = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            0.1, 0.25, 0.05, 0.8, simultaneousComparisons: 12);
        Check("Bonferroni multiplicity accounts for the candidate × endpoint family",
            singleComparisonN.HasValue && expandedFamilyN.HasValue && expandedFamilyN.Value >= singleComparisonN.Value
            && RawAccelSyncPowerPlanning.FixedNStoppingRule.Contains("no interim efficacy looks", StringComparison.Ordinal)
            && RawAccelSyncPowerPlanning.FixedNStoppingRule.Contains("invalid attempts do not count", StringComparison.Ordinal));

        bool powerPlanCreated = RawAccelSyncSettingsHistory.TrySavePowerPlan(
            orderTestRecords,
            familywiseAlpha: 0.05,
            targetPower: 0.8,
            pilotDataSource: "synthetic deterministic regression fixture (not a production default)",
            mdeRationale: "synthetic values used only to exercise plan persistence and fixed-N enforcement",
            endpointInputs: powerEndpointInputs,
            out var powerPlan,
            out string powerPlanReason);
        Check("power plan is persisted, validated and locks candidate multiplicity before schedules",
            powerPlanCreated && powerPlan != null
            && RawAccelSyncSettingsHistory.LoadPowerPlan(orderTestGroup)?.PlanId == powerPlan!.PlanId
            && powerPlan.CandidateIds.SequenceEqual(new[] { "order-candidate" }, StringComparer.Ordinal)
            && powerPlan.SimultaneousHypotheses == 6
            && powerPlan.Endpoints.Count == 6
            && powerPlan.PlannedSessionsPerCondition == 4
            && powerPlan.MaximumRequiredSessionsPerCondition <= powerPlan.PlannedSessionsPerCondition
            && RawAccelSyncPowerPlanning.Validate(powerPlan, orderTestGroup, out _));
        Check("fixed-N planning states the no-interim-look stopping rule",
            powerPlan != null
            && powerPlan.StoppingRule == RawAccelSyncPowerPlanning.FixedNStoppingRule
            && powerPlan.PilotDataSource.Contains("synthetic deterministic regression fixture", StringComparison.Ordinal)
            && powerPlan.MdeRationale.Contains("synthetic values", StringComparison.Ordinal));
        if (powerPlan != null)
        {
            var niFixture = new RawAccelSyncNonInferiorityMargins(1, orderTestGroup, DateTimeOffset.UtcNow,
                0.1, 0.1, 0.1, 0.1, 0.1, 0.1);
            int? niTarget = RawAccelSyncNonInferiority.PlanSessions(powerPlan, niFixture);
            Check("NI planning uses the strictest of six margins, balances N and rejects a zero distance to the boundary",
                niTarget is > 0 && niTarget % 4 == 0
                && RawAccelSyncNonInferiority.PlanSessions(powerPlan, niFixture with { MicroEndpointErrorIncreaseRadii = 0.05 }) > niTarget
                && RawAccelSyncNonInferiority.PlanSessions(powerPlan, niFixture with { FlickHitRateDropPercentagePoints = 0 }) == null
                && RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(
                    niFixture with { SchemaVersion = 3, NiSessionsPerCondition = niTarget }, orderTestGroup, out _)
                && !RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(
                    niFixture with { SchemaVersion = 3, NiSessionsPerCondition = niTarget + 4 }, orderTestGroup, out _));
            var changedPlan = powerPlan with { PlannedSessionsPerCondition = powerPlan.PlannedSessionsPerCondition + 4 };
            Check("power plan rejects a modified fixed-N target after registration",
                !RawAccelSyncPowerPlanning.Validate(changedPlan, orderTestGroup, out _));
            Check("power plan locks its candidate list against post-registration additions",
                !RawAccelSyncSettingsHistory.TrySavePowerPlan(
                    orderTestRecords.Concat(new[] { orderCandidatePreview with { CandidateId = "unplanned-candidate" } }).ToArray(),
                    0.05, 0.8, "synthetic test fixture", "attempted candidate-family change",
                    powerEndpointInputs, out _, out _));
        }

        var roundTripSchedule = new RawAccelSyncProfileOrderSchedule(
            2, "round-trip-schedule", orderTestGroup, "context", "baseline-id", "baseline-signature",
            "candidate-id", "candidate-signature", RawAccelSyncProfileOrder.StageScreening,
            "ABBA-BAAB", 5, 30, DateTimeOffset.UtcNow, Array.Empty<string>(),
            null, 12, "test-power-plan");
        Check("fixed-N order repeats balanced ABBA/BAAB blocks without changing per-block balance",
            RawAccelSyncProfileOrder.TotalSessionCount(roundTripSchedule) == 24
            && RawAccelSyncProfileOrder.ConditionAt(roundTripSchedule.OrderPattern, 0) == "A"
            && RawAccelSyncProfileOrder.ConditionAt(roundTripSchedule.OrderPattern, 8) == "A"
            && RawAccelSyncProfileOrder.ConditionAt(roundTripSchedule.OrderPattern, 15) == "B");

        var orderPriorityPolicy = new RawAccelSyncTaskPriorityPolicy(
            1, orderTestGroup, DateTimeOffset.UtcNow, RawAccelSyncTaskPriority.Balanced,
            100.0 / 3.0, 100.0 / 3.0, 100.0 / 3.0,
            "Synthetic deterministic regression fixture for immutable task-priority registration.");
        bool orderPrioritySaved = RawAccelSyncSettingsHistory.TrySaveTaskPriorityPolicy(
            orderTestRecords, orderPriorityPolicy, out string orderPriorityReason);
        bool orderPriorityCannotBeReplaced = !RawAccelSyncSettingsHistory.TrySaveTaskPriorityPolicy(
            orderTestRecords,
            orderPriorityPolicy with { RegisteredUtc = orderPriorityPolicy.RegisteredUtc.AddSeconds(1), Rationale = "Attempted replacement." },
            out _);
        Check("task-priority policy is persisted immutably after the power plan and before screening schedules",
            orderPrioritySaved && orderPriorityCannotBeReplaced
            && RawAccelSyncSettingsHistory.LoadTaskPriorityPolicy(orderTestGroup) == orderPriorityPolicy);

        bool scheduleBlockedWithoutAcquisitionPolicy = !RawAccelSyncSettingsHistory.TryCreateProfileOrderSchedule(
            orderTestRecords, "order-candidate", RawAccelSyncProfileOrder.StageScreening,
            warmupSeconds: 5, minimumRestSeconds: 30, out _, out _);
        var orderAcquisitionPolicy = new RawAccelSyncAcquisitionPolicy(
            1, orderTestGroup, DateTimeOffset.UtcNow,
            RawAccelSyncAcquisitionPolicyValidation.ExistingFlickStableDwellMs,
            120, 180, 220,
            "Synthetic fixture values exercise the immutable per-task acquisition policy.");
        bool orderAcquisitionPolicySaved = RawAccelSyncSettingsHistory.TrySaveAcquisitionPolicy(
            orderTestRecords, orderAcquisitionPolicy, out _);
        Check("15.5 requires explicit acquisition criteria before any new order schedule",
            scheduleBlockedWithoutAcquisitionPolicy && orderAcquisitionPolicySaved
            && RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(orderTestGroup) == orderAcquisitionPolicy);

        bool orderCreated = RawAccelSyncSettingsHistory.TryCreateProfileOrderSchedule(
            orderTestRecords, "order-candidate", RawAccelSyncProfileOrder.StageScreening,
            warmupSeconds: 5, minimumRestSeconds: 30,
            out var orderSchedule, out string orderCreateReason);
        Check("profile order schedule is persisted from a one-parameter baseline/candidate pair",
            orderCreated && orderSchedule != null
            && RawAccelSyncSettingsHistory.LoadProfileOrderScheduleById(orderSchedule!.ScheduleId) != null
            && orderSchedule.SchemaVersion == 3
            && orderSchedule.AcquisitionPolicy == orderAcquisitionPolicy
            && orderSchedule.TargetSessionsPerCondition == powerPlan?.PlannedSessionsPerCondition
            && orderSchedule.PowerPlanId == powerPlan?.PlanId
            && RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule) == 8
            && RawAccelSyncSettingsHistory.ValidateProfileOrderSchedule(
                orderSchedule with { SchemaVersion = 2, AcquisitionPolicy = null }, out _));
        if (orderCreated && orderSchedule != null)
        {
            Check("exploratory previews are excluded from scheduled screening observations",
                RawAccelSyncSettingsHistory.OrderScreeningRecords(orderTestRecords, orderTestGroup).Count == 0);
            Check("no-interim-look rule withholds inferential intervals until every fixed-N order is complete",
                RawAccelSyncSettingsHistory.Uncertainty(orderTestRecords).Count == 0
                && RawAccelSyncSettingsHistory.Recommendation(orderTestRecords).Status == "Profile order schedule incomplete");

            bool firstSlotMismatchRejected = false;
            var conditionSessionCounts = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["A"] = 0,
                ["B"] = 0,
            };
            for (int slot = 0; slot < RawAccelSyncProfileOrder.SessionCount; slot++)
            {
                string condition = RawAccelSyncProfileOrder.ConditionAt(orderSchedule.OrderPattern, slot);
                int conditionSessionIndex = ++conditionSessionCounts[condition];
                bool isBaseline = condition == "A";
                var template = isBaseline ? orderBaselinePreview : orderCandidatePreview;
                DateTimeOffset sessionTime = orderSchedule.CreatedUtc.AddSeconds((slot + 1) * 120);
                var scheduledRun = template with
                {
                    RunId = "order-session-" + slot + "-" + Guid.NewGuid().ToString("N"),
                    CreatedUtc = sessionTime,
                    IsBaseline = isBaseline,
                    IsHoldout = false,
                    Metrics = SessionMetrics(template.Metrics, template.CandidateId, conditionSessionIndex),
                    OrderScheduleId = orderSchedule.ScheduleId,
                    OrderPairCandidateId = orderSchedule.CandidateId,
                    OrderStage = RawAccelSyncProfileOrder.StageScreening,
                    OrderSlotIndex = slot,
                    OrderCondition = condition,
                    OrderWarmupSeconds = orderSchedule.WarmupSeconds,
                    OrderMinimumRestSeconds = orderSchedule.MinimumRestSeconds,
                    OrderRestElapsedSeconds = slot == 0 ? 0 : orderSchedule.MinimumRestSeconds,
                    OrderRestAcknowledged = true,
                    SchemaVersion = 7,
                    AcquisitionPolicy = orderSchedule.AcquisitionPolicy,
                    HumanFeedback = new[]
                    {
                        new RawAccelSyncTaskExperience("Flick", sessionTime, 5, 5, 5, 3, 2, false, 0),
                        new RawAccelSyncTaskExperience("Micro", sessionTime, 5, 5, 5, 3, 2, false, 0),
                        new RawAccelSyncTaskExperience("Tracking", sessionTime, 5, 5, 5, 3, 2, false, 0),
                    },
                };

                if (slot == 0)
                {
                    var wrongCondition = scheduledRun with { OrderCondition = "B" };
                    firstSlotMismatchRejected = !RawAccelSyncSettingsHistory.TryCompleteProfileOrderSession(
                        orderSchedule.ScheduleId, wrongCondition, sessionTime,
                        out _, out _);
                }
                if (slot == 1)
                {
                    var tooShortRest = scheduledRun with
                    {
                        OrderRestElapsedSeconds = orderSchedule.MinimumRestSeconds - 1,
                    };
                    Check("profile order rejects a session before its configured minimum rest",
                        !RawAccelSyncSettingsHistory.TryCompleteProfileOrderSession(
                            orderSchedule.ScheduleId, tooShortRest, sessionTime, out _, out _));
                }
                if (slot == 2)
                {
                    var invalidSession = scheduledRun with
                    {
                        Metrics = scheduledRun.Metrics with { ValidBlocks = 0 },
                    };
                    Check("profile order does not advance for an invalid session",
                        !RawAccelSyncSettingsHistory.TryCompleteProfileOrderSession(
                            orderSchedule.ScheduleId, invalidSession, sessionTime, out _, out _));
                }

                bool committed = RawAccelSyncSettingsHistory.TryCompleteProfileOrderSession(
                    orderSchedule.ScheduleId, scheduledRun, sessionTime,
                    out var updatedOrderSchedule, out string commitReason);
                if (!committed || updatedOrderSchedule == null)
                {
                    Check("profile order session commits only in its exact next scheduled slot",
                        false);
                    break;
                }
                orderSchedule = updatedOrderSchedule;
                orderTestRecords.Add(scheduledRun);
                if (slot == 0)
                    Check("partial fixed-N collection does not expose interim confidence intervals",
                        RawAccelSyncSettingsHistory.Uncertainty(orderTestRecords).Count == 0);
            }

            Check("profile order rejects a mismatched condition without advancing the slot",
                firstSlotMismatchRejected);
            Check("profile order commits the pre-registered fixed-N sessions and locks completed progress",
                RawAccelSyncSettingsHistory.IsProfileOrderScheduleComplete(orderSchedule)
                && orderSchedule.CompletedRunIds.Count == RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule));
            Check("screening uses only the fixed-N committed sessions, not exploratory previews",
                RawAccelSyncSettingsHistory.OrderScreeningRecords(orderTestRecords, orderTestGroup).Count
                == RawAccelSyncProfileOrder.TotalSessionCount(orderSchedule));
            Check("A complete schedule with a missing slot or mismatched profile cannot release intervals",
                RawAccelSyncSettingsHistory.Uncertainty(orderTestRecords.Where(x => x.OrderSlotIndex != 0).ToArray()).Count == 0
                && RawAccelSyncSettingsHistory.Uncertainty(orderTestRecords.Select(x => x.OrderSlotIndex == 1
                    ? x with { ProfileSignature = "wrong" } : x).ToArray()).Count == 0);
            var completedUncertainty = RawAccelSyncSettingsHistory.Uncertainty(orderTestRecords);
            Check("inferential intervals become available only after the fixed-N order completes",
                completedUncertainty.Count == 2
                && completedUncertainty.All(x => x.IndependentSessions >= orderSchedule.TargetSessionsPerCondition));
            var candidatePowerIntervals = completedUncertainty.FirstOrDefault(x => x.CandidateId == "order-candidate");
            var baselinePowerReference = completedUncertainty.FirstOrDefault(x => x.CandidateId == "order-baseline");
            Check("registered family-wise alpha and candidate × endpoint multiplicity reach all six candidate screening intervals",
                powerPlan != null && candidatePowerIntervals != null
                && candidatePowerIntervals.FlickHitRate95 is { } flickCi
                && flickCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses
                && Math.Abs(flickCi.FamilywiseAlpha - powerPlan.FamilywiseAlpha) < 1e-12
                && candidatePowerIntervals.MicroHitRate95 is { } microCi
                && microCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses
                && candidatePowerIntervals.FlickOvershootRate95 is { } overCi
                && overCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses
                && candidatePowerIntervals.FlickUnderreachRate95 is { } underCi
                && underCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses
                && candidatePowerIntervals.MicroEndpointError95 is { } endpointCi
                && endpointCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses
                && candidatePowerIntervals.TrackingError95 is { } trackingCi
                && trackingCi.SimultaneousComparisons == powerPlan.SimultaneousHypotheses);
            Check("shared baseline reference is not counted as a separate candidate × endpoint family",
                baselinePowerReference != null
                && baselinePowerReference.FlickHitRate95 == null
                && baselinePowerReference.MicroHitRate95 == null
                && baselinePowerReference.FlickOvershootRate95 == null
                && baselinePowerReference.FlickUnderreachRate95 == null
                && baselinePowerReference.MicroEndpointError95 == null
                && baselinePowerReference.TrackingError95 == null);
            string scheduleIdentity = string.Join("|", orderTestGroup, "order-candidate", RawAccelSyncProfileOrder.StageScreening);
            string scheduleKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scheduleIdentity)));
            string schedulePath = Path.Combine(RawAccelSyncSettingsHistory.DirectoryPath, "profile-order-" + scheduleKey + ".json");
            if (File.Exists(schedulePath)) File.Delete(schedulePath);
            string powerPlanPath = RawAccelSyncSettingsHistory.PowerPlanFilePath(orderTestGroup);
            if (File.Exists(powerPlanPath)) File.Delete(powerPlanPath);
        }

        var holdoutBaselineMetrics = baselineMetrics with
        {
            FlickHits = 9,
            FlickOvershootRate = 0.34,
            FlickUnderreachRate = 0.19,
            MicroHits = 12,
            MedianMicroEndpointErrorRadii = 0.79,
            TrackingNormalizedErrorRms = 0.79,
        };
        var holdoutMetrics = winningMetrics with
        {
            FlickHits = 16,
            MedianFlickSpawnToClickMs = 310,
            FlickOvershootRate = 0.11,
            MicroHits = 21,
            MedianMicroEndpointErrorRadii = 0.22,
            MicroPathEfficiency = 0.83,
            TrackingNormalizedErrorRms = 0.27,
            TrackingJitterRms = 0.11,
            TrackingReversalError = 0.22,
        };

        RawAccelSyncTaskMetrics SessionMetrics(RawAccelSyncTaskMetrics metrics, string id, int index)
        {
            int offset = index - 1;
            return metrics with
            {
                CandidateId = id,
                FlickHits = Math.Clamp(metrics.FlickHits + offset, 0, metrics.FlickTrials),
                FlickOvershootRate = metrics.FlickOvershootRate is { } over
                    ? Math.Clamp(over + offset * 0.005, 0, 1) : null,
                FlickUnderreachRate = metrics.FlickUnderreachRate is { } under
                    ? Math.Clamp(under + offset * 0.005, 0, 1) : null,
                MedianMicroEndpointErrorRadii = metrics.MedianMicroEndpointErrorRadii is { } endpoint
                    ? Math.Max(0, endpoint + offset * 0.01) : null,
                MicroHits = Math.Clamp(metrics.MicroHits + offset, 0, metrics.MicroTrials),
                TrackingNormalizedErrorRms = metrics.TrackingNormalizedErrorRms is { } tracking
                    ? Math.Max(0, tracking + offset * 0.01) : null,
            };
        }

        RawAccelSyncSettingsRunRecord[] MakeSessions(
            string id, RawAccelSyncProfile profile, RawAccelSyncTaskMetrics metrics,
            bool holdout, bool baseline, int count, DateTimeOffset firstTime) =>
            Enumerable.Range(0, count).Select(i => CreateRunRecord(
                id, profile, SessionMetrics(metrics, id, i), recommendationPreflight.Dpi,
                firstTime.AddMinutes(i), "sync-speed-stage-1", holdout, baseline)).ToArray();

        var baselineRecords = MakeSessions("baseline", baselineProfile, baselineMetrics,
            holdout: false, baseline: true, count: 3, DateTimeOffset.UtcNow.AddMinutes(-60));
        var winnerRecords = MakeSessions("winner", winningProfile, winningMetrics,
            holdout: false, baseline: false, count: 3, DateTimeOffset.UtcNow.AddMinutes(-50));
        var baselineHoldoutRecords = MakeSessions("baseline", baselineProfile, holdoutBaselineMetrics,
            holdout: true, baseline: true, count: 3, DateTimeOffset.UtcNow.AddMinutes(-40));
        var winnerHoldoutRecords = MakeSessions("winner", winningProfile, holdoutMetrics,
            holdout: true, baseline: false, count: 3, DateTimeOffset.UtcNow.AddMinutes(-30));
        var successfulHistory = baselineRecords.Concat(winnerRecords)
            .Concat(baselineHoldoutRecords).Concat(winnerHoldoutRecords).ToArray();
        var testMargins = new RawAccelSyncNonInferiorityMargins(
            1, "sync-speed-stage-1", DateTimeOffset.UtcNow.AddHours(-2),
            FlickHitRateDropPercentagePoints: 1.0,
            MicroHitRateDropPercentagePoints: 1.0,
            FlickOvershootIncreasePercentagePoints: 1.0,
            FlickUnderreachIncreasePercentagePoints: 1.0,
            MicroEndpointErrorIncreaseRadii: 0.10,
            TrackingNormalizedErrorIncreaseRadii: 0.10);
        Check("non-inferiority margins validate only for their registered group and permitted units",
            RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(testMargins, "sync-speed-stage-1", out _)
            && !RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(
                testMargins with { FlickHitRateDropPercentagePoints = -0.1 }, "sync-speed-stage-1", out _)
            && !RawAccelSyncSettingsHistory.ValidateNonInferiorityMargins(
                testMargins, "another-group", out _));

        var recommendation = RawAccelSyncSettingsHistory.Recommendation(successfulHistory, testMargins);
        Check("history requires one controlled parameter and matched holdout sessions that pass registered non-inferiority margins",
            recommendation.Status == "Holdout reviewed · non-inferiority established"
            && recommendation.CandidateId == "winner"
            && recommendation.Confidence.Contains("non-inferiority", StringComparison.OrdinalIgnoreCase));

        var laterDayMargins = testMargins with { SchemaVersion = 2, RequireLaterDay = true };
        Check("A same-day holdout cannot satisfy a registered later-day confirmation",
            RawAccelSyncSettingsHistory.Recommendation(successfulHistory, laterDayMargins).Status
                == "Later-day confirmation incomplete");
        var missingMarginGroup = "holdout-no-margin-" + Guid.NewGuid().ToString("N");
        var missingMarginHistory = successfulHistory.Select(x => x with
            { ExperimentGroupId = missingMarginGroup }).ToArray();
        var missingMarginRecommendation = RawAccelSyncSettingsHistory.Recommendation(missingMarginHistory);
        Check("holdout history with no margins registered before H cannot recommend a candidate",
            missingMarginRecommendation.Status == "Holdout margins required"
            && missingMarginRecommendation.CandidateId == null);

        var uncertainty = RawAccelSyncSettingsHistory.Uncertainty(
            baselineRecords.Concat(winnerRecords).ToArray());
        Check("screening uncertainty summary contains three independent sessions and baseline-relative effect size",
            uncertainty.First(x => x.CandidateId == "winner").IndependentSessions == 3
            && uncertainty.First(x => x.CandidateId == "winner").FlickHitRate95 != null
            && uncertainty.First(x => x.CandidateId == "winner").FlickHitRateEffectVsBaseline is { CohenD: > 0 });

        var badContextRecords = MakeSessions("bad-context", winningProfile, winningMetrics,
            holdout: false, baseline: false, count: 3, DateTimeOffset.UtcNow)
            .Select(x => x with { MouseSensorDpi = 1600 }).ToArray();
        var contextGuard = RawAccelSyncSettingsHistory.Recommendation(
            baselineRecords.Concat(badContextRecords).ToArray());
        Check("candidate history blocks comparisons when Mouse Sensor DPI changes",
            contextGuard.Status == "Confounded experiment context");

        var timingDriftRecords = MakeSessions("bad-time-context", winningProfile, winningMetrics,
            holdout: false, baseline: false, count: 3, DateTimeOffset.UtcNow)
            .Select(x => x with { DefaultMinimumTimeMs = 0.125 }).ToArray();
        var timingContextGuard = RawAccelSyncSettingsHistory.Recommendation(
            baselineRecords.Concat(timingDriftRecords).ToArray());
        Check("candidate history rejects changed Raw Accel timing clamps",
            timingContextGuard.Status == "Confounded experiment context");
        var sameCandidateContextDrift = winnerRecords.Select((x, i) => i == 2
            ? x with { MatchedMaximumTimeMs = 50.0 }
            : x).ToArray();
        var repeatedContextGuard = RawAccelSyncSettingsHistory.Recommendation(
            baselineRecords.Concat(sameCandidateContextDrift).ToArray());
        Check("every repeated session is checked for device time-context drift, not only the first run",
            repeatedContextGuard.Status == "Confounded experiment context");

        var failingHoldoutRecords = MakeSessions("winner", winningProfile,
            holdoutMetrics with { FlickHits = 2 }, holdout: true, baseline: false,
            count: 3, DateTimeOffset.UtcNow.AddMinutes(2));
        var failingHoldout = RawAccelSyncSettingsHistory.Recommendation(
            baselineRecords.Concat(winnerRecords).Concat(baselineHoldoutRecords)
                .Concat(failingHoldoutRecords).ToArray(), testMargins);
        Check("matched holdout regression prevents a candidate recommendation",
            failingHoldout.Status == "Holdout regression detected" && failingHoldout.CandidateId == null);

        var baselineOnlyNextStage = MakeSessions("winner", winningProfile, winningMetrics,
            holdout: false, baseline: true, count: 3, DateTimeOffset.UtcNow.AddMinutes(100))
            .Select(x => x with { ExperimentGroupId = "motivity-stage-2", ExperimentContextId = "test-context-motivity-stage-2" })
            .ToArray();
        var nextStage = RawAccelSyncSettingsHistory.Recommendation(
            successfulHistory.Concat(baselineOnlyNextStage).ToArray());
        Check("new baseline separates later parameter experiments",
            nextStage.Status == "Baseline required" && nextStage.ParetoCandidateIds.Contains("winner"));

        var intervalPilot = new[] { 0.4, 0.55, 0.65, 0.8, 0.9, 1.05 };
        var nominalInterval = RawAccelSyncStatistics.MeanConfidenceInterval(intervalPilot);
        var familywiseInterval = RawAccelSyncStatistics.MeanConfidenceInterval(
            intervalPilot, familywiseAlpha: 0.05, simultaneousComparisons: 6);
        Check("Bonferroni screening intervals widen to protect the registered candidate × endpoint family",
            nominalInterval != null && familywiseInterval != null
            && familywiseInterval.LowerBound < nominalInterval.LowerBound
            && familywiseInterval.UpperBound > nominalInterval.UpperBound
            && Math.Abs(familywiseInterval.ConfidenceLevel - 0.95) < 1e-12
            && familywiseInterval.SimultaneousComparisons == 6
            && RawAccelSyncStatistics.MeanConfidenceInterval(intervalPilot, 0, 6) == null);

                var insufficientBaseline = baselineRecords.Take(2).Concat(winnerRecords)
            .Concat(baselineHoldoutRecords).Concat(winnerHoldoutRecords).ToArray();
        Check("recommendation withholds uncertainty-based selection when fewer than three baseline sessions exist",
            RawAccelSyncSettingsHistory.Recommendation(insufficientBaseline).Status == "More baseline sessions required");

        Check("power planning rejects missing or invalid preregistered inputs",
            RawAccelSyncStatistics.RequiredSessionsPerCondition(0, 0.1, 0.05, 0.8) == null
            && RawAccelSyncStatistics.RequiredSessionsPerCondition(0.2, 0.1, 0.05, 0.5) == null);
        var plannedSessions = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            pilotStandardDeviation: 0.2,
            smallestMeaningfulDifference: 0.1,
            familywiseAlpha: 0.05,
            targetPower: 0.8,
            simultaneousComparisons: 6);
        Check("power planning returns a balanced per-condition sample count when all design inputs are supplied",
            plannedSessions is >= 3 and < 1000);

        var alreadyInsideAtReversal = Enumerable.Range(0, 161).Select(i =>
        {
            double time = i / 80.0;
            double yaw = 0.02 * Math.Sin(2 * Math.PI * 1.0 * time);
            double targetVelocity = 2 * Math.PI * Math.Cos(2 * Math.PI * time);
            return new RawAccelSyncAimSample(99, "Tracking", time, yaw, 0, 0.14, 18, 1,
                "medium", "single", "sinusoidal", "horizontal", targetVelocity, 0,
                -yaw, 0);
        }).ToArray();
        var reacquisitionCheck = RawAccelSyncTrialAnalyzer.AnalyzeTracking(
            alreadyInsideAtReversal, stableDwellSeconds: 0.05, reacquisitionDwellSeconds: 0.05);
        Check("tracking entry and stable re-acquisition are not recorded when target-relative error never exits",
            reacquisitionCheck.MedianReacquisitionAfterReversalMs == null
            && reacquisitionCheck.MedianStableReacquisitionAfterReversalMs == null);

        var unresolvedHoldoutRecords = MakeSessions("winner", winningProfile,
            holdoutBaselineMetrics, holdout: true, baseline: false, count: 3,
            DateTimeOffset.UtcNow.AddMinutes(3));
        var inconclusiveHoldout = RawAccelSyncSettingsHistory.Recommendation(
            baselineRecords.Concat(winnerRecords).Concat(baselineHoldoutRecords)
                .Concat(unresolvedHoldoutRecords).ToArray(), testMargins);
        Check("matched holdout with overlapping intervals is inconclusive and cannot recommend a winner",
            inconclusiveHoldout.Status == "Holdout inconclusive" && inconclusiveHoldout.CandidateId == null);

        var feedbackUtc = DateTimeOffset.UtcNow;
        var validHumanFeedback = new[]
        {
            new RawAccelSyncTaskExperience("Flick", feedbackUtc, 6, 5, 6, 3, 2, false, 45),
            new RawAccelSyncTaskExperience("Micro", feedbackUtc, 5, 6, 5, 4, 3, true, 0),
            new RawAccelSyncTaskExperience("Tracking", feedbackUtc, 6, 6, 6, 2, 2, false, 90),
        };
        Check("human feedback requires exactly one valid 1–7 report for each Flick/Micro/Tracking block",
            RawAccelSyncTaskExperienceValidation.Validate(validHumanFeedback, out _));
        Check("human feedback rejects incomplete task sets and out-of-range subjective ratings",
            !RawAccelSyncTaskExperienceValidation.Validate(validHumanFeedback.Take(2).ToArray(), out _)
            && !RawAccelSyncTaskExperienceValidation.Validate(
                validHumanFeedback.Select((x, i) => i == 0 ? x with { Fatigue = 8 } : x).ToArray(), out _));
        Check("human feedback rejects negative or non-finite rest durations",
            !RawAccelSyncTaskExperienceValidation.Validate(
                validHumanFeedback.Select((x, i) => i == 0 ? x with { RestDurationSeconds = double.NaN } : x).ToArray(), out _));

        var priorityUtc = DateTimeOffset.UtcNow;
        var priorityPlan = new RawAccelSyncPowerPlan(
            1, "priority-plan", "priority-group", "priority-context", "priority-base", "base-signature",
            new[] { "flick-candidate", "tracking-candidate" },
            new[] { "flick-signature", "tracking-signature" },
            priorityUtc, 0.05, 0.8, 12,
            new[]
            {
                new RawAccelSyncPowerEndpointPlan("FlickHitRate", "Flick hit rate", "pp", true, 1, 10, 4),
                new RawAccelSyncPowerEndpointPlan("MicroHitRate", "Micro hit rate", "pp", true, 1, 10, 4),
                new RawAccelSyncPowerEndpointPlan("FlickOvershootRate", "Flick overshoot rate", "pp", false, 1, 10, 4),
                new RawAccelSyncPowerEndpointPlan("FlickUnderreachRate", "Flick underreach rate", "pp", false, 1, 10, 4),
                new RawAccelSyncPowerEndpointPlan("MicroEndpointError", "Micro endpoint error", "R", false, 0.1, 0.2, 4),
                new RawAccelSyncPowerEndpointPlan("TrackingNormalizedErrorRms", "Tracking normalized-error RMS", "R", false, 0.1, 0.2, 4),
            },
            4, 4, "deterministic test fixture", "test only",
            RawAccelSyncPowerPlanning.SampleSizeMethod, RawAccelSyncPowerPlanning.FixedNStoppingRule);
        var priorityBaseline = new RawAccelSyncTaskMetrics(
            "priority-base", FlickTrials: 100, FlickHits: 70,
            FlickOvershootRate: 0.20, FlickUnderreachRate: 0.15,
            MicroTrials: 100, MicroHits: 70, MedianMicroEndpointErrorRadii: 0.50,
            TrackingNormalizedErrorRms: 0.60, ValidBlocks: 4);
        var flickCandidate = new RawAccelSyncTaskMetrics(
            "flick-candidate", FlickTrials: 100, FlickHits: 80,
            FlickOvershootRate: 0.10, FlickUnderreachRate: 0.10,
            MicroTrials: 100, MicroHits: 70, MedianMicroEndpointErrorRadii: 0.50,
            TrackingNormalizedErrorRms: 0.60, ValidBlocks: 4);
        var trackingCandidate = new RawAccelSyncTaskMetrics(
            "tracking-candidate", FlickTrials: 100, FlickHits: 70,
            FlickOvershootRate: 0.20, FlickUnderreachRate: 0.15,
            MicroTrials: 100, MicroHits: 70, MedianMicroEndpointErrorRadii: 0.50,
            TrackingNormalizedErrorRms: 0.40, ValidBlocks: 4);
        var priorityFrontier = RawAccelSynchronousSettingsFinder.ParetoFrontier(
            new[] { priorityBaseline, flickCandidate, trackingCandidate });
        Check("task-priority selection starts from the objective Pareto frontier, preserving Flick/Tracking trade-offs",
            priorityFrontier.Select(x => x.CandidateId).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(new[] { "flick-candidate", "tracking-candidate" }, StringComparer.Ordinal));
        var flickPriorityPolicy = new RawAccelSyncTaskPriorityPolicy(
            1, "priority-group", priorityUtc.AddSeconds(1), RawAccelSyncTaskPriority.FlickPriority,
            60, 20, 20, "Flick is the principal competitive task.");
        var trackingPriorityPolicy = new RawAccelSyncTaskPriorityPolicy(
            1, "priority-group", priorityUtc.AddSeconds(1), RawAccelSyncTaskPriority.TrackingPriority,
            20, 20, 60, "Tracking endurance is the principal task.");
        var balancedPriorityPolicy = new RawAccelSyncTaskPriorityPolicy(
            1, "priority-group", priorityUtc.AddSeconds(1), RawAccelSyncTaskPriority.Balanced,
            100.0 / 3.0, 100.0 / 3.0, 100.0 / 3.0, "Equal importance across all tasks.");
        Check("task-priority policy accepts equal Balanced weights and valid weighted Flick/Tracking preferences",
            RawAccelSyncTaskPriority.Validate(balancedPriorityPolicy, "priority-group", out _)
            && RawAccelSyncTaskPriority.Validate(flickPriorityPolicy, "priority-group", out _)
            && RawAccelSyncTaskPriority.Validate(trackingPriorityPolicy, "priority-group", out _));
        Check("task-priority policy rejects non-positive weights, sums other than 100%, and a non-dominant requested priority",
            !RawAccelSyncTaskPriority.Validate(flickPriorityPolicy with { MicroWeightPercent = 0 }, "priority-group", out _)
            && !RawAccelSyncTaskPriority.Validate(flickPriorityPolicy with { FlickWeightPercent = 50 }, "priority-group", out _)
            && !RawAccelSyncTaskPriority.Validate(
                flickPriorityPolicy with { FlickWeightPercent = 30, MicroWeightPercent = 40, TrackingWeightPercent = 30 },
                "priority-group", out _));
        var noUniqueObjectiveWinner = new RawAccelSyncRecommendation(
            "No unique winner", null, priorityFrontier.Select(x => x.CandidateId).ToArray(),
            new[] { "Pareto trade-off fixture." }, Array.Empty<string>(), "Low");
        var flickWeightedResult = RawAccelSyncTaskPriority.Apply(
            noUniqueObjectiveWinner, priorityFrontier, priorityBaseline, priorityPlan, flickPriorityPolicy);
        var trackingWeightedResult = RawAccelSyncTaskPriority.Apply(
            noUniqueObjectiveWinner, priorityFrontier, priorityBaseline, priorityPlan, trackingPriorityPolicy);
        Check("Flick-priority and Tracking-priority weights choose different candidates only within the Pareto frontier",
            flickWeightedResult.CandidateId == "flick-candidate"
            && trackingWeightedResult.CandidateId == "tracking-candidate"
            && flickWeightedResult.ParetoCandidateIds.OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(priorityFrontier.Select(x => x.CandidateId).OrderBy(x => x, StringComparer.Ordinal)));
        var tiedTaskScores = RawAccelSyncTaskPriority.Apply(
            noUniqueObjectiveWinner,
            new[] { flickCandidate, flickCandidate with { CandidateId = "tracking-candidate" } },
            priorityBaseline, priorityPlan, balancedPriorityPolicy);
        Check("task-priority selection preserves no-unique-winner when MDE-normalized utilities tie",
            tiedTaskScores.CandidateId == null && tiedTaskScores.Status == "No unique winner");


        // 15.6 · fixed-N 2×2 factorial interaction study.
        var factorialState = CreateState(outputDpi: 1000, defaultDpi: 0);
        var factorialProfile = RawAccelSyncProfile.FromSettingsProfile(factorialState.Profiles[0]);
        var factorialPreflight = RawAccelSynchronousSettingsFinder.BuildPreflight(
            800, 0.41, factorialState, "default");
        var factorialBaseMetrics = new RawAccelSyncTaskMetrics(
            "factorial-source", FlickTrials: 100, FlickHits: 60,
            FlickOvershootRate: 0.20, FlickUnderreachRate: 0.18,
            MicroTrials: 100, MicroHits: 65, MedianMicroEndpointErrorRadii: 0.80,
            TrackingNormalizedErrorRms: 0.70, ValidBlocks: 1);
        string factorialGroupId = "factorial-source-group-" + Guid.NewGuid().ToString("N");
        var rawFactorialBaseline = CreateRunRecord(
            "factorial-source", factorialProfile, factorialBaseMetrics, factorialPreflight.Dpi,
            DateTimeOffset.UtcNow.AddHours(-1), factorialGroupId, isHoldout: false, isBaseline: true);
        string factorialBaselineSignature =
            RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(rawFactorialBaseline, factorialProfile);
        string factorialBaselineId =
            RawAccelSynchronousSettingsFinderMode.BuildCandidateId(factorialBaselineSignature);
        var factorialBaseline = rawFactorialBaseline with
        {
            CandidateId = factorialBaselineId,
            ProfileSignature = factorialBaselineSignature,
            Metrics = factorialBaseMetrics with { CandidateId = factorialBaselineId }
        };
        var factorialAcquisitionPolicy = new RawAccelSyncAcquisitionPolicy(
            1, factorialGroupId, DateTimeOffset.UtcNow,
            RawAccelSyncAcquisitionPolicyValidation.ExistingFlickStableDwellMs,
            120, 180, 220, "Deterministic fixture thresholds for task-specific continuous dwell.");
        Check("15.5 acquisition policy validates explicit Micro and Tracking criteria while keeping Flick at 80 ms",
            RawAccelSyncAcquisitionPolicyValidation.Validate(factorialAcquisitionPolicy, factorialGroupId, out _)
            && !RawAccelSyncAcquisitionPolicyValidation.Validate(
                factorialAcquisitionPolicy with { MicroStableDwellMs = 0 }, factorialGroupId, out _)
            && !RawAccelSyncAcquisitionPolicyValidation.Validate(
                factorialAcquisitionPolicy with { FlickStableDwellMs = 100 }, factorialGroupId, out _)
            && !RawAccelSyncAcquisitionPolicyValidation.Validate(
                factorialAcquisitionPolicy with { TrackingReacquisitionDwellMs = double.NaN }, factorialGroupId, out _));
        var factorialInputs = RawAccelSyncFactorialInteraction.Endpoints.Select(x =>
            new RawAccelSyncPowerEndpointInput(
                x.MetricKey,
                x.Unit == "R" ? 0.02 : 1.0,
                x.Unit == "R" ? 0.08 : 8.0)).ToArray();
        Check("15.5 factorial creation is blocked until the immutable acquisition policy exists",
            !RawAccelSyncFactorialInteraction.TryCreate(
                factorialBaseline, RawAccelSyncFactorPair.SyncSpeedMotivity, RawAccelSyncTuningAxis.X,
                alternativeA: 6.0, alternativeB: 2.0, alpha: 0.05, power: 0.8,
                inputs: factorialInputs, pilotSource: "deterministic regression fixture",
                mdeRationale: "test-only MDEs expressed in each endpoint's registered unit",
                warmupSeconds: 1, restSeconds: 1, out _, out _));
        Check("15.5 acquisition policy is saved as an immutable pre-schedule group registration",
            RawAccelSyncSettingsHistory.TrySaveAcquisitionPolicy(
                new[] { factorialBaseline }, factorialAcquisitionPolicy, out _)
            && RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(factorialGroupId) == factorialAcquisitionPolicy);
        Check("15.5 acquisition policy cannot be overwritten after registration",
            !RawAccelSyncSettingsHistory.TrySaveAcquisitionPolicy(
                new[] { factorialBaseline },
                factorialAcquisitionPolicy with { MicroStableDwellMs = 140 },
                out _)
            && RawAccelSyncSettingsHistory.LoadAcquisitionPolicy(factorialGroupId) == factorialAcquisitionPolicy);
        foreach (var pairOption in Enum.GetValues<RawAccelSyncFactorPair>())
        {
            var (factorA, factorB) = RawAccelSyncFactorialInteraction.Factors(pairOption);
            var pairBaseline=factorialBaseline;
            if(RawAccelSyncFactorialInteraction.ForJump(pairOption))
            {
                var jumpAxis=JumpCalibrationChecks.Axis;
                var jumpProfile=factorialProfile with {X=jumpAxis,Y=jumpAxis};
                string sig=RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(factorialBaseline,jumpProfile);
                string id=RawAccelSynchronousSettingsFinderMode.BuildCandidateId(sig);
                pairBaseline=factorialBaseline with { Profile=jumpProfile,ProfileSignature=sig,CandidateId=id,
                    ExperimentContextId="directional-v3-jump-test",Metrics=factorialBaseline.Metrics with {CandidateId=id}};
            }
            double Alternative(RawAccelSyncFactor factor) => factor switch
            {
                RawAccelSyncFactor.JumpInput => 12,
                RawAccelSyncFactor.JumpOutput => 2.5,
                RawAccelSyncFactor.SyncSpeed => factorialProfile.X.SyncSpeed + 1,
                RawAccelSyncFactor.Motivity => factorialProfile.X.Motivity + 0.2,
                RawAccelSyncFactor.Gamma => factorialProfile.X.Gamma + 0.1,
                _ => factorialProfile.X.Smooth < 0.5 ? 0.8 : 0.2
            };
            Check($"15.6 all four cells preserve the registered factors for {pairOption}",
                RawAccelSyncFactorialInteraction.TryCreate(
                    pairBaseline, pairOption, RawAccelSyncTuningAxis.X,
                    Alternative(factorA), Alternative(factorB), 0.05, 0.8,
                    factorialInputs, "synthetic pilot", "synthetic effects", 1, 1,
                    out var pairPlan, out _)
                && RawAccelSyncFactorialInteraction.Validate(pairPlan, out _)
                && !RawAccelSyncFactorialInteraction.Validate(pairPlan! with { FactorA = factorB }, out _));
        }
        string? schemaSevenPath = null;
        var schemaSevenRun = factorialBaseline with
        {
            SchemaVersion = 7,
            RunId = Guid.NewGuid().ToString("N"),
            CreatedUtc = factorialAcquisitionPolicy.RegisteredUtc.AddSeconds(1),
            AcquisitionPolicy = factorialAcquisitionPolicy
        };
        schemaSevenPath = RawAccelSyncSettingsHistory.Save(schemaSevenRun);
        Check("15.5 schema-v7 sessions remain visible in both History and exact Run-ID lookup",
            schemaSevenPath != null
            && RawAccelSyncSettingsHistory.Load().Any(x => x.RunId == schemaSevenRun.RunId && x.SchemaVersion == 7)
            && RawAccelSyncSettingsHistory.LoadByRunIds(new[] { schemaSevenRun.RunId })
                .Any(x => x.RunId == schemaSevenRun.RunId && x.AcquisitionPolicy == factorialAcquisitionPolicy));
        try { if (schemaSevenPath != null && File.Exists(schemaSevenPath)) File.Delete(schemaSevenPath); } catch { }

        Check("15.6 Sync Speed × Motivity registers a baseline-anchored 00/10/01/11 factorial family",
            RawAccelSyncFactorialInteraction.TryCreate(
                factorialBaseline, RawAccelSyncFactorPair.SyncSpeedMotivity, RawAccelSyncTuningAxis.X,
                alternativeA: 6.0, alternativeB: 2.0, alpha: 0.05, power: 0.8,
                inputs: factorialInputs, pilotSource: "deterministic regression fixture",
                mdeRationale: "test-only MDEs expressed in each endpoint's registered unit",
                warmupSeconds: 1, restSeconds: 1, out var factorialPlan, out _)
            && factorialPlan != null
            && RawAccelSyncFactorialInteraction.Validate(factorialPlan, out _)
            && factorialPlan.AcquisitionPolicy == factorialAcquisitionPolicy
            && RawAccelSyncFactorialInteraction.Validate(
                factorialPlan with { SchemaVersion = 1, AcquisitionPolicy = null }, out _)
            && factorialPlan.Cells.Select(x => x.Code).SequenceEqual(new[] { "00", "10", "01", "11" })
            && factorialPlan.Cells[0].CandidateId == factorialBaseline.CandidateId
            && factorialPlan.Cells[0].ProfileSignature == factorialBaseline.ProfileSignature
            && factorialPlan.Cells.Select(x => x.CandidateId).Distinct(StringComparer.Ordinal).Count() == 4);

        if (factorialPlan != null)
        {
            Check("15.6 fixed-N planning uses the 18-hypothesis family and the √2 interaction variance inflation",
                factorialPlan.SimultaneousHypotheses == 18
                && factorialPlan.Endpoints.All(x =>
                    x.RequiredSessionsPerCell == RawAccelSyncStatistics.RequiredSessionsPerCondition(
                        x.PilotStandardDeviation * Math.Sqrt(2),
                        x.SmallestMeaningfulDifference, factorialPlan.FamilywiseAlpha,
                        factorialPlan.TargetPower, 18))
                && factorialPlan.TargetSessionsPerCell == RawAccelSyncFactorialInteraction.RoundN(
                    factorialPlan.MaximumRequiredSessionsPerCell));

            bool mirroredBlocks = true;
            for (int blockStart = 0; blockStart < factorialPlan.SessionOrder.Count; blockStart += 8)
            {
                int[] block = factorialPlan.SessionOrder.Skip(blockStart).Take(8).ToArray();
                for (int cell = 0; cell < 4; cell++)
                {
                    int[] positions = block.Select((value, index) => (value, index))
                        .Where(x => x.value == cell).Select(x => x.index + 1).ToArray();
                    mirroredBlocks &= positions.Length == 2 && positions.Sum() == 9;
                }
            }
            Check("15.6 every 8-session block contains two mirrored appearances of all four cells",
                mirroredBlocks && factorialPlan.SessionOrder.Count == factorialPlan.TargetSessionsPerCell * 4);

            Check("15.6 immutable plan rejects changed sample-size claims and reordered cell identities",
                !RawAccelSyncFactorialInteraction.Validate(
                    factorialPlan with { Endpoints = factorialPlan.Endpoints.Select((x, i) =>
                        i == 0 ? x with { RequiredSessionsPerCell = x.RequiredSessionsPerCell + 1 } : x).ToArray() }, out _)
                && !RawAccelSyncFactorialInteraction.Validate(
                    factorialPlan with { Cells = factorialPlan.Cells.Reverse().ToArray() }, out _));

            var tamperedCell = factorialPlan.Cells[1];
            var tamperedProfile = tamperedCell.Profile with
            {
                X = tamperedCell.Profile.X with { Gamma = tamperedCell.Profile.X.Gamma + 0.25 },
                Y = tamperedCell.Profile.Y with { Gamma = tamperedCell.Profile.Y.Gamma + 0.25 }
            };
            Check("15.6 validation rejects uncontrolled Gamma changes inside a Sync Speed × Motivity cell",
                !RawAccelSyncFactorialInteraction.Validate(
                    factorialPlan with
                    {
                        Cells = factorialPlan.Cells.Select((x, i) =>
                            i == 1 ? x with { Profile = tamperedProfile } : x).ToArray()
                    }, out _));

            var nonNeutralProfile = factorialProfile with { DomainX = 1.25, RangeX = 1.2 };
            var nonNeutralRaw = factorialBaseline with { Profile = nonNeutralProfile };
            string nonNeutralSignature =
                RawAccelSynchronousSettingsFinderMode.BuildProfileSignature(nonNeutralRaw, nonNeutralProfile);
            nonNeutralRaw = nonNeutralRaw with
            {
                ProfileSignature = nonNeutralSignature,
                CandidateId = RawAccelSynchronousSettingsFinderMode.BuildCandidateId(nonNeutralSignature),
                Metrics = nonNeutralRaw.Metrics with
                {
                    CandidateId = RawAccelSynchronousSettingsFinderMode.BuildCandidateId(nonNeutralSignature)
                }
            };
            Check("15.6 Sync Speed × Motivity refuses a non-neutral Domain/Range anchor",
                !RawAccelSyncFactorialInteraction.TryCreate(
                    nonNeutralRaw, RawAccelSyncFactorPair.SyncSpeedMotivity, RawAccelSyncTuningAxis.X,
                    6, 2, 0.05, 0.8, factorialInputs, "fixture", "fixture MDE rationale",
                    1, 1, out _, out _));

            Check("15.6 Gamma × Smooth permits a separately registered interaction on a non-neutral but fixed Domain/Range context",
                RawAccelSyncFactorialInteraction.TryCreate(
                    nonNeutralRaw, RawAccelSyncFactorPair.GammaSmooth, RawAccelSyncTuningAxis.X,
                    2.0, 0.7, 0.05, 0.8, factorialInputs, "fixture", "fixture MDE rationale",
                    1, 1, out var gammaSmoothPlan, out _)
                && gammaSmoothPlan != null
                && RawAccelSyncFactorialInteraction.Validate(gammaSmoothPlan, out _));

            var interactionRecords = new List<RawAccelSyncSettingsRunRecord>();
            int[] cellReplicates = new int[4];
            DateTimeOffset interactionStart = DateTimeOffset.UtcNow.AddMinutes(1);
            for (int slot = 0; slot < factorialPlan.SessionOrder.Count; slot++)
            {
                int cellIndex = factorialPlan.SessionOrder[slot];
                int replicate = cellReplicates[cellIndex]++;
                bool factorAHigh = cellIndex is 1 or 3;
                bool factorBHigh = cellIndex is 2 or 3;
                int jitter = new[] { -1, 0, 1, 0 }[replicate % 4];
                int flickHits = 55 + (factorAHigh ? 5 : 0) + (factorBHigh ? 7 : 0)
                    + (factorAHigh && factorBHigh ? 14 : 0) + jitter;
                int microHits = 60 + (factorAHigh ? 3 : 0) + (factorBHigh ? 4 : 0)
                    + (factorAHigh && factorBHigh ? 15 : 0) + jitter;
                double overshoot = 0.20 - (factorAHigh ? 0.02 : 0) - (factorBHigh ? 0.03 : 0)
                    - (factorAHigh && factorBHigh ? 0.14 : 0) + jitter * 0.001;
                double underreach = 0.18 - (factorAHigh ? 0.01 : 0) - (factorBHigh ? 0.02 : 0)
                    - (factorAHigh && factorBHigh ? 0.12 : 0) + jitter * 0.001;
                double endpointError = 0.80 - (factorAHigh ? 0.05 : 0) - (factorBHigh ? 0.04 : 0)
                    - (factorAHigh && factorBHigh ? 0.20 : 0) + jitter * 0.001;
                double trackingError = 0.70 - (factorAHigh ? 0.02 : 0) - (factorBHigh ? 0.03 : 0)
                    - (factorAHigh && factorBHigh ? 0.15 : 0) + jitter * 0.001;
                var cell = factorialPlan.Cells[cellIndex];
                var metrics = new RawAccelSyncTaskMetrics(
                    cell.CandidateId, FlickTrials: 100, FlickHits: flickHits,
                    FlickOvershootRate: overshoot, FlickUnderreachRate: underreach,
                    MicroTrials: 100, MicroHits: microHits,
                    MedianMicroEndpointErrorRadii: endpointError,
                    TrackingNormalizedErrorRms: trackingError, ValidBlocks: 1);
                var record = CreateRunRecord(cell.CandidateId, cell.Profile, metrics,
                    factorialPreflight.Dpi, interactionStart.AddMinutes(slot),
                    factorialPlan.StudyId, isHoldout: false, isBaseline: cellIndex == 0);
                interactionRecords.Add(record with
                {
                    SchemaVersion = 7,
                    CandidateId = cell.CandidateId,
                    ProfileSignature = cell.ProfileSignature,
                    Metrics = metrics,
                    ExperimentGroupId = factorialPlan.StudyId,
                    ExperimentContextId = factorialPlan.ExperimentContextId,
                    InteractionStudyId = factorialPlan.StudyId,
                    InteractionConditionIndex = cellIndex,
                    InteractionSlotIndex = slot,
                    OrderScheduleId = factorialPlan.StudyId,
                    OrderPairCandidateId = cell.CandidateId,
                    OrderStage = "FactorialInteraction",
                    OrderSlotIndex = slot,
                    OrderCondition = cell.Code,
                    OrderWarmupSeconds = factorialPlan.WarmupSeconds,
                    OrderMinimumRestSeconds = factorialPlan.MinimumRestSeconds,
                    OrderRestElapsedSeconds = slot == 0 ? 0 : factorialPlan.MinimumRestSeconds,
                    OrderRestAcknowledged = true,
                    AcquisitionPolicy = factorialPlan.AcquisitionPolicy
                });
            }
            var completeFactorialPlan = factorialPlan with
            {
                CompletedRunIds = interactionRecords.Select(x => x.RunId).ToArray(),
                LastCompletedUtc = interactionRecords[^1].CreatedUtc
            };
            var interactionAnalysis = RawAccelSyncFactorialInteraction.Analyze(
                completeFactorialPlan, interactionRecords.Concat(new[] { factorialBaseline }).ToArray());
            Check("15.6 complete fixed-N data yields six endpoints, three adjusted contrasts per endpoint and Pareto cells",
                interactionAnalysis != null && interactionAnalysis.Endpoints.Count == 6
                && interactionAnalysis.Endpoints.All(x => x.FactorA != null && x.FactorB != null && x.Interaction != null)
                && interactionAnalysis.ParetoCells.Count > 0
                && interactionAnalysis.Status == "Meaningful interaction detected");

            var ordinaryWithoutInteractions = RawAccelSyncSettingsHistory.Recommendation(Array.Empty<RawAccelSyncSettingsRunRecord>());
            var ordinaryWithOnlyInteractions = RawAccelSyncSettingsHistory.Recommendation(interactionRecords);
            Check("15.6 factorial sessions never contaminate the legacy single-parameter recommendation pipeline",
                ordinaryWithOnlyInteractions.Status == ordinaryWithoutInteractions.Status
                && ordinaryWithOnlyInteractions.CandidateId == ordinaryWithoutInteractions.CandidateId);
        }
        try
        {
            string policyPath = RawAccelSyncSettingsHistory.AcquisitionPolicyFilePath(factorialGroupId);
            if (File.Exists(policyPath)) File.Delete(policyPath);
        }
        catch { }

        var syntheticContrastCells = new[]
        {
            new[] { 0.0, 0.01, -0.01, 0.0 },
            new[] { 1.0, 1.01, 0.99, 1.0 },
            new[] { 2.0, 2.01, 1.99, 2.0 },
            new[] { 5.0, 5.01, 4.99, 5.0 }
        };
        var syntheticInteractionContrast = RawAccelSyncStatistics.LinearContrastConfidenceInterval(
            syntheticContrastCells, new[] { 1.0, -1.0, -1.0, 1.0 }, 0.05, 18);
        Check("15.6 Welch-Satterthwaite interaction contrast estimates the difference-in-differences",
            syntheticInteractionContrast != null
            && Math.Abs(syntheticInteractionContrast.Estimate - 2.0) < 1e-9
            && syntheticInteractionContrast.LowerBound > 0
            && syntheticInteractionContrast.SimultaneousComparisons == 18);

        double oaReferenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var oaFlickPlan = RawAccelSyncCrossFactorDesign.Build(flick: true, oaReferenceRadius);
        var oaMicroPlan = RawAccelSyncCrossFactorDesign.Build(flick: false, oaReferenceRadius);
        Check("15.7 OA72 design has 72 rows per discrete task and covers all 4 factors",
            oaFlickPlan.Count == RawAccelSyncCrossFactorDesign.RowsPerTask
            && oaMicroPlan.Count == RawAccelSyncCrossFactorDesign.RowsPerTask
            && oaFlickPlan.Select(x => x.DirectionLevel).Distinct().Count() == 8
            && oaFlickPlan.Select(x => x.DistanceLevel).Distinct().Count() == 3
            && oaFlickPlan.Select(x => x.SizeLevel).Distinct().Count() == 3
            && oaFlickPlan.Select(x => x.AmplitudeLevel).Distinct().Count() == 3);
        Check("15.7 all six pairwise factor cross-products are exactly balanced",
            RawAccelSyncCrossFactorDesign.ValidateOrthogonality(out string oaDesignReason));

        var oaSequenceA = RawAccelSyncCrossFactorDesign.BuildBalancedSequence(
            flick: true, oaReferenceRadius, new Random(1729));
        var oaSequenceB = RawAccelSyncCrossFactorDesign.BuildBalancedSequence(
            flick: true, oaReferenceRadius, new Random(1729));
        bool oaPairedSequence = oaSequenceA.Count == 72
            && oaSequenceA.Select(x => x.RowIndex).Distinct().Count() == 72;
        for (int i = 0; i < oaSequenceA.Count && oaPairedSequence; i += 2)
        {
            oaPairedSequence =
                RawAccelSyncCrossFactorDesign.AreOppositeDirections(
                    oaSequenceA[i].DirectionLevel, oaSequenceA[i + 1].DirectionLevel)
                && oaSequenceA[i].AmplitudeLevel == oaSequenceA[i + 1].AmplitudeLevel;
        }
        Check("15.7 run order pairs opposite directions at the same amplitude without dropping OA rows",
            oaPairedSequence);
        Check("15.7 OA72 sequence is deterministic for a fixed run seed",
            oaSequenceA.Select(x => x.RowIndex).SequenceEqual(oaSequenceB.Select(x => x.RowIndex)));

        var oaSyntheticCaptures = new List<RawAccelSyncTrialCapture>();
        for (int session = 0; session < 3; session++)
        {
            foreach (var (task, rows) in new[] { ("Flick", oaFlickPlan), ("Micro", oaMicroPlan) })
            foreach (var row in rows)
            {
                double interaction = row.DistanceLevel == row.SizeLevel ? (session + 1) * 0.15 : 0.0;
                double endpointError = 0.5 + session * 0.1 + interaction
                    + row.AmplitudeLevel * 0.02 + row.DirectionLevel * 0.001;
                var analysis = new RawAccelSyncTrialAnalysis
                {
                    ValidSampleCount = 3,
                    SampleCount = 3,
                    ClickNormalizedError = endpointError,
                    EndpointNormalizedError = endpointError,
                    AlongAxisOvershootDepthRadii = row.DistanceLevel == 2 ? 0.2 : 0,
                    UndershootDepthRadii = row.SizeLevel == 0 ? 0.1 : 0,
                };
                oaSyntheticCaptures.Add(new RawAccelSyncTrialCapture(
                    task, row.RowIndex + (task == "Micro" ? 1000 : 0), true, "hit",
                    (row.DistanceMinimum + row.DistanceMaximum) / 2.0,
                    row.TargetAngularRadiusDeg,
                    (row.AmplitudeMinimumDeg + row.AmplitudeMaximumDeg) / 2.0,
                    row.DistanceStratum, row.SizeStratum, row.AmplitudeStratum,
                    row.DirectionStratum, analysis, Array.Empty<RawAccelSyncAimSample>())
                {
                    TargetDesignId = RawAccelSyncCrossFactorDesign.DesignId,
                    TargetDesignRowIndex = row.RowIndex,
                    PlannedDistanceLevel = row.DistanceLevel,
                    PlannedSizeLevel = row.SizeLevel,
                    PlannedAmplitudeLevel = row.AmplitudeLevel,
                    PlannedDirectionLevel = row.DirectionLevel,
                    PlannedDistanceStratum = row.DistanceStratum,
                    PlannedSizeStratum = row.SizeStratum,
                    PlannedAmplitudeStratum = row.AmplitudeStratum,
                    PlannedDirectionStratum = row.DirectionStratum,
                    PlannedAmplitudeMinimumDeg = row.AmplitudeMinimumDeg,
                    PlannedAmplitudeMaximumDeg = row.AmplitudeMaximumDeg,
                });
            }
        }
        var firstSessionCaptures = oaSyntheticCaptures
            .Where(x => x.TargetId < 1000).Take(72)
            .Concat(oaSyntheticCaptures.Where(x => x.TargetId >= 1000).Take(72))
            .ToArray();
        var oaValidCaptureCheck = RawAccelSyncCrossFactorDesign.ValidateRun(
            firstSessionCaptures, RawAccelSyncCrossFactorDesign.DesignId);
        Check("15.7 each session passes exact row identity, planned factors and observed-geometry validation",
            oaValidCaptureCheck.IsValid
            && oaValidCaptureCheck.FlickRows == 72
            && oaValidCaptureCheck.MicroRows == 72);
        var oaDuplicateRows = firstSessionCaptures.ToArray();
        oaDuplicateRows[1] = oaDuplicateRows[0];
        var oaDuplicateCheck = RawAccelSyncCrossFactorDesign.ValidateRun(
            oaDuplicateRows, RawAccelSyncCrossFactorDesign.DesignId);
        Check("15.7 missing/duplicate OA row IDs invalidate the session",
            !oaDuplicateCheck.IsValid);

        var oaProfile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0));
        var coldAxis = oaProfile.X with { };
        double zeroGain = oaProfile.X.EvaluateGain(0);
        var copiedAxis = oaProfile.X with { Motivity = 2.5 };
        var freshAxis = coldAxis with { Motivity = 2.5 };
        Check("Gain lookup caches remain isolated across record copies and preserve the zero-speed limit",
            coldAxis == oaProfile.X
            && Math.Abs(oaProfile.EvaluateAxisMultiplierAtSyncRatio(0, false) - zeroGain) < 1e-9
            && Math.Abs(copiedAxis.EvaluateGain(0) - freshAxis.EvaluateGain(0)) < 1e-9
            && Math.Abs(copiedAxis.EvaluateGain(0) - zeroGain) > 1e-4);
        var oaRecords = new List<RawAccelSyncSettingsRunRecord>();
        for (int session = 0; session < 3; session++)
        {
            var captures = oaSyntheticCaptures
                .Skip(session * 144).Take(144).ToArray();
            var run = CreateRunRecord(
                "oa-candidate", oaProfile,
                new RawAccelSyncTaskMetrics("oa-candidate", ValidBlocks: 1),
                normalized.Dpi,
                DateTimeOffset.UtcNow.AddMinutes(session),
                "oa72-interaction-check",
                isHoldout: false,
                isBaseline: false) with
            {
                TargetDesignId = RawAccelSyncCrossFactorDesign.DesignId,
                TargetDesignVersion = RawAccelSyncCrossFactorDesign.Version,
                TargetDesignRowsPerTask = RawAccelSyncCrossFactorDesign.RowsPerTask,
                OrderScheduleId = "oa-screening-schedule",
                OrderStage = RawAccelSyncProfileOrder.StageScreening,
                OrderSlotIndex = session,
                TrialCaptures = captures,
            };
            oaRecords.Add(run);
        }
        // A valid exploratory preview must not be pooled into scheduled screening inference.
        oaRecords.Add(oaRecords[0] with
        {
            RunId = "oa-preview-not-screening",
            CreatedUtc = DateTimeOffset.UtcNow.AddHours(1),
            OrderScheduleId = "",
            OrderStage = "",
            OrderSlotIndex = -1,
        });
        var oaInteractionSummaries = RawAccelSyncCrossFactorDesign.Analyze(oaRecords, 0.05);
        Check("15.7 session-level interaction report computes 30 task/metric/pair summaries without treating previews or trials as independent n",
            oaInteractionSummaries.Count == 30
            && oaInteractionSummaries.All(x => x.ValidSessions == 3 && x.PairCells > 0)
            && oaInteractionSummaries.Any(x => x.InteractionRmsInterval != null)
            && oaInteractionSummaries.Any(x =>
                x.Task == "Micro" && x.MetricKey == "EndpointError"
                && x.FactorA == "Distance" && x.FactorB == "Angular size"
                && x.MeanInteractionRms is > 0.01));

        var interactionDefinitions = RawAccelSyncCrossFactorPowerPlanning.EndpointDefinitions;
        const double interactionPilotSd = 0.2;
        const double interactionMde = 0.1;
        const double interactionAlpha = 0.05;
        const double interactionPower = 0.8;
        int interactionHypotheses = 3 * interactionDefinitions.Count;
        int interactionRequired = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            interactionPilotSd, interactionMde, interactionAlpha,
            interactionPower, interactionHypotheses) ?? -1;
        var interactionEndpoints = interactionDefinitions.Select(definition =>
            new RawAccelSyncCrossFactorPowerEndpointPlan(
                definition.MetricKey, definition.Task, definition.Metric,
                definition.FactorA, definition.FactorB, definition.Unit,
                interactionPilotSd, interactionMde, interactionRequired)).ToArray();
        int interactionPlanned = RawAccelSyncCrossFactorPowerPlanning
            .RoundToBalancedSessionsPerCondition(interactionRequired) ?? -1;
        var interactionPlan = new RawAccelSyncCrossFactorPowerPlan(
            1, "cross-factor-power-check", "cross-factor-power-group", "cross-factor-context",
            RawAccelSyncCrossFactorDesign.DesignId, RawAccelSyncCrossFactorDesign.Version,
            "cross-factor-baseline", "baseline-profile-signature",
            new[] { "cross-factor-a", "cross-factor-b", "cross-factor-c" },
            new[] { "profile-signature-a", "profile-signature-b", "profile-signature-c" },
            DateTimeOffset.UtcNow, interactionAlpha, interactionPower, interactionHypotheses,
            interactionEndpoints, interactionRequired, interactionPlanned,
            "synthetic independent-session pilot used only for deterministic regression coverage",
            "synthetic MDE used only for planner validation coverage",
            RawAccelSyncCrossFactorPowerPlanning.SampleSizeMethod,
            RawAccelSyncCrossFactorPowerPlanning.FixedNStoppingRule);
        Check("15.7.1 interaction Power/MDE declares exactly 30 endpoints and candidate × endpoint multiplicity",
            interactionDefinitions.Count == 30
            && interactionHypotheses == 90
            && RawAccelSyncCrossFactorPowerPlanning.Validate(interactionPlan, interactionPlan.ExperimentGroupId, out _)
            && interactionPlanned >= 4
            && interactionPlanned % RawAccelSyncProfileOrder.SessionsPerConditionPerBlock == 0);
        var powerComparisonRecords = new List<RawAccelSyncSettingsRunRecord>();
        for (int session = 0; session < 3; session++)
        {
            var source = oaRecords[session];
            powerComparisonRecords.Add(source with
            {
                RunId = $"power-baseline-{session}",
                CandidateId = interactionPlan.BaselineCandidateId,
                ProfileSignature = interactionPlan.BaselineProfileSignature,
                IsBaseline = true,
                ExperimentGroupId = interactionPlan.ExperimentGroupId,
                ExperimentContextId = interactionPlan.ExperimentContextId,
                OrderScheduleId = "power-fixed-n-screening",
                OrderPairCandidateId = "cross-factor-a",
                OrderStage = RawAccelSyncProfileOrder.StageScreening,
                OrderCondition = "A",
            });
            powerComparisonRecords.Add(source with
            {
                RunId = $"power-candidate-{session}",
                CandidateId = "cross-factor-a",
                ProfileSignature = "profile-signature-a",
                IsBaseline = false,
                ExperimentGroupId = interactionPlan.ExperimentGroupId,
                ExperimentContextId = interactionPlan.ExperimentContextId,
                OrderScheduleId = "power-fixed-n-screening",
                OrderPairCandidateId = "cross-factor-a",
                OrderStage = RawAccelSyncProfileOrder.StageScreening,
                OrderCondition = "B",
            });
        }
        var earlyInteractionComparisons = RawAccelSyncCrossFactorPowerPlanning.Compare(
            powerComparisonRecords, interactionPlan, "cross-factor-a");
        var earlyInteractionSessionValues = RawAccelSyncCrossFactorDesign.GetSessionInteractionValues(powerComparisonRecords);
        Console.WriteLine($"[rawaccel-sync-check] interaction fixed-N diagnostic: planN={interactionPlan.PlannedSessionsPerCondition}, comparisons={earlyInteractionComparisons.Count}, values={earlyInteractionSessionValues.Count}, baselineValues={earlyInteractionSessionValues.Count(x => x.IsBaseline)}, candidateValues={earlyInteractionSessionValues.Count(x => !x.IsBaseline)}, firstBaselineN={earlyInteractionComparisons.FirstOrDefault()?.BaselineSessions}, firstCandidateN={earlyInteractionComparisons.FirstOrDefault()?.CandidateSessions}, firstStatus={earlyInteractionComparisons.FirstOrDefault()?.Status ?? "none"}");
        Check("15.7.1 interaction confidence intervals are withheld until both independent arms reach the registered fixed N",
            interactionPlanned > 3
            && earlyInteractionComparisons.Count == 30
            && earlyInteractionComparisons.All(x => x.BaselineSessions == 3
                && x.CandidateSessions == 3
                && x.Estimate == null && x.LowerBound == null && x.UpperBound == null
                && x.Status.Contains("fixed-N incomplete", StringComparison.Ordinal)));

        int unadjustedInteractionN = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            interactionPilotSd, interactionMde, interactionAlpha, interactionPower, 1) ?? int.MaxValue;
        Check("15.7.1 interaction Power/MDE applies multiplicity before rounding N to complete ABBA blocks",
            interactionRequired > unadjustedInteractionN
            && interactionPlanned >= interactionRequired);

        double trackingReferenceRadius = Math.Atan2(0.14, 18.0) * 180.0 / Math.PI;
        var trackingConditions = RawAccelSyncTrackingCrossFactorDesign.Build(trackingReferenceRadius);
        var trackingSequenceA = RawAccelSyncTrackingCrossFactorDesign.BuildSequence(
            trackingReferenceRadius, new Random(731));
        var trackingSequenceB = RawAccelSyncTrackingCrossFactorDesign.BuildSequence(
            trackingReferenceRadius, new Random(731));
        Check("15.8 Tracking design has 27 balanced 3×3×3 rows and a full-rank 19-column pairwise model",
            trackingConditions.Count == RawAccelSyncTrackingCrossFactorDesign.RowsPerSession
            && RawAccelSyncTrackingCrossFactorDesign.ValidateDesign(out _)
            && trackingConditions.Select(x => x.DistanceLevel).Distinct().Count() == 3
            && trackingConditions.Select(x => x.SpeedLevel).Distinct().Count() == 3
            && trackingConditions.Select(x => x.ReversalLevel).Distinct().Count() == 3);
        Check("15.8 Tracking order is deterministic and preserves every condition row",
            trackingSequenceA.Select(x => x.RowIndex).SequenceEqual(trackingSequenceB.Select(x => x.RowIndex))
            && trackingSequenceA.Select(x => x.RowIndex).Distinct().Count() == 27
            && Math.Abs(RawAccelSyncTrackingCrossFactorDesign.SessionDurationSeconds - 121.5) < 1e-9);

        List<RawAccelSyncAimSample> TrackingFixture(int samplesPerRow)
        {
            var samples = new List<RawAccelSyncAimSample>();
            for (int slot = 0; slot < trackingSequenceA.Count; slot++)
            {
                var condition = trackingSequenceA[slot];
                for (int sampleIndex = 0; sampleIndex < samplesPerRow; sampleIndex++)
                {
                    double localTime = sampleIndex * 4.0 / samplesPerRow;
                    int leg = (int)Math.Floor(localTime / condition.ReversalIntervalSeconds);
                    double velocity = (leg & 1) == 0
                        ? condition.AngularSpeedDegPerSecond
                        : -condition.AngularSpeedDegPerSecond;
                    double legPosition = localTime % (2.0 * condition.ReversalIntervalSeconds);
                    double halfSweep = condition.SweepAmplitudeDeg / 2.0;
                    double observedTargetYaw = legPosition < condition.ReversalIntervalSeconds
                        ? -halfSweep + condition.AngularSpeedDegPerSecond * legPosition
                        : halfSweep - condition.AngularSpeedDegPerSecond
                            * (legPosition - condition.ReversalIntervalSeconds);
                    double normalizedError = 0.15 + condition.DistanceLevel * 0.015
                        + condition.SpeedLevel * 0.01 + condition.ReversalLevel * 0.012
                        + (condition.DistanceLevel == condition.SpeedLevel ? 0.08 : 0.0);
                    samples.Add(new RawAccelSyncAimSample(
                        500 + condition.RowIndex, "Tracking",
                        slot * RawAccelSyncTrackingCrossFactorDesign.SegmentSeconds
                            + RawAccelSyncTrackingCrossFactorDesign.TransitionSecondsPerRow + localTime,
                        normalizedError * trackingReferenceRadius, 0,
                        condition.TargetAngularRadiusDeg, condition.WorldDistance,
                        condition.SweepAmplitudeDeg, $"distance {condition.DistanceLevel + 1}",
                        "constant angular radius", $"sweep {condition.SweepAmplitudeDeg:0.###} deg",
                        "horizontal triangular sweep", velocity, 0, 0, 0)
                    {
                        TrackingDesignId = RawAccelSyncTrackingCrossFactorDesign.DesignId,
                        TrackingDesignRowIndex = condition.RowIndex,
                        TrackingPlannedDistanceLevel = condition.DistanceLevel,
                        TrackingPlannedSpeedLevel = condition.SpeedLevel,
                        TrackingPlannedReversalLevel = condition.ReversalLevel,
                        TrackingPlannedWorldDistance = condition.WorldDistance,
                        TrackingPlannedAngularSpeed = condition.AngularSpeedDegPerSecond,
                        TrackingPlannedReversalInterval = condition.ReversalIntervalSeconds,
                        TrackingObservedTargetYawDeg = observedTargetYaw,
                    });
                }
            }
            return samples;
        }
        var trackingSyntheticSamples = TrackingFixture(160);
        var highRefresh = TrackingFixture(4 * 480);
        var highRefreshAnalysis = RawAccelSyncTrialAnalyzer.AnalyzeTracking(highRefresh);
        var highRefreshValidation = RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(highRefresh, trackingSequenceA);
        Check("480 Hz full Tracking trace fits in capture memory and preserves all 27 segments",
            highRefresh.Count == 51_840 && highRefresh.Count < RawAccelSynchronousSettingsFinderMode.CrossFactorTrackingSampleLimit
            && highRefreshAnalysis.Geometry.ValidSampleCount == highRefresh.Count
            && !highRefreshAnalysis.SpectrumValid && highRefreshValidation.IsValid
            && highRefreshValidation.Cells.Count == 27
            && highRefreshValidation.Cells.All(x => x.SampleCount == 1920 && x.JitterResidualRmsRadii is >= 0 and < 1e-9));
        var trackingSessionValidation = RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
            trackingSyntheticSamples, trackingSequenceA);
        Check("15.8 every Tracking condition validates observed distance, angular size, speed, timestamps and reversals",
            trackingSessionValidation.IsValid
            && trackingSessionValidation.Cells.Count == RawAccelSyncTrackingCrossFactorDesign.RowsPerSession
            && trackingSessionValidation.Cells.All(x => x.SampleCount == 160
                && x.ReversalCount >= 2 && x.JitterResidualRmsRadii.HasValue));
        foreach (var direction in Enum.GetValues<RawAccelTrackingDirection>().Where(d => d != RawAccelTrackingDirection.BothAxes))
        {
            var (vx, vy) = RawAccelSyncTrackingCrossFactorDesign.DirectionVector(direction);
            var rotatedSamples = trackingSyntheticSamples.Select(x => x with
            {
                TargetYawVelocityDegPerSecond = vx * x.TargetYawVelocityDegPerSecond,
                TargetPitchVelocityDegPerSecond = vy * x.TargetYawVelocityDegPerSecond,
                TrackingObservedTargetYawDeg = vx * x.TrackingObservedTargetYawDeg,
                TrackingObservedTargetPitchDeg = 8 + vy * x.TrackingObservedTargetYawDeg
            }).ToArray();
            var rotated = RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
                rotatedSamples, trackingSequenceA, direction: direction);
            Check($"15.8 {direction} preserves sweep and counts each reversal once",
                rotated.IsValid && rotated.Cells.Select(x => x.ReversalCount)
                    .SequenceEqual(trackingSessionValidation.Cells.Select(x => x.ReversalCount)));
        }
        var outOfOrder = trackingSyntheticSamples.ToArray();
        (outOfOrder[1], outOfOrder[2]) = (outOfOrder[2], outOfOrder[1]);
        Check("15.8 invalid capture order and truncated row edges cannot be repaired by sorting",
            !RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(outOfOrder, trackingSequenceA).IsValid
            && !RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
                trackingSyntheticSamples.Skip(18).ToArray(), trackingSequenceA).IsValid);
        var trackingRecords = new List<RawAccelSyncSettingsRunRecord>();
        for (int session = 0; session < 3; session++)
        {
            var cells = trackingSessionValidation.Cells.Select(cell => cell with
            {
                NormalizedErrorRms = cell.NormalizedErrorRms + session * 0.01,
                NormalizedErrorP95 = cell.NormalizedErrorP95 + session * 0.01,
            }).ToArray();
            trackingRecords.Add(CreateRunRecord(
                "tracking-cross-factor-candidate",
                oaProfile,
                new RawAccelSyncTaskMetrics("tracking-cross-factor-candidate", ValidBlocks: 1),
                normalized.Dpi,
                DateTimeOffset.UtcNow.AddMinutes(session),
                "tracking-cross-factor-check-group",
                isHoldout: false,
                isBaseline: false) with
            {
                TargetDesignId = RawAccelSyncCrossFactorDesign.DesignId,
                OrderScheduleId = "tracking-cross-factor-screening",
                OrderStage = RawAccelSyncProfileOrder.StageScreening,
                TrackingCrossFactorDesignId = RawAccelSyncTrackingCrossFactorDesign.DesignId,
                TrackingCrossFactorDesignVersion = RawAccelSyncTrackingCrossFactorDesign.Version,
                TrackingCrossFactorValidationStatus = trackingSessionValidation.Status,
                TrackingCrossFactorCells = cells,
            });
        }
        var trackingInteractions = RawAccelSyncTrackingCrossFactorDesign.Analyze(trackingRecords);
        Check("15.8 Tracking history aggregates 15 metric × factor-pair summaries at independent-session level",
            trackingInteractions.Count == 15
            && trackingInteractions.Where(x => x.MetricKey is "NormalizedErrorRms" or "NormalizedErrorP95" or "JitterResidualRmsRadii")
                .All(x => x.ValidSessions == 3)
            && trackingInteractions.Any(x => x.MeanInteractionRms is > 0));

        var dual = RawAccelSyncTrackingCrossFactorDesign.BuildSequence(trackingReferenceRadius, new Random(731),
            RawAccelTrackingDirection.BothAxes);
        var originalRow = trackingSequenceA.Select((r, slot) => (r.RowIndex, slot)).ToDictionary(r => r.RowIndex, r => r.slot);
        var byRow = trackingSyntheticSamples.ToLookup(s => s.TrackingDesignRowIndex);
        var dualTrace = dual.SelectMany((row, slot) =>
        {
            var direction = RawAccelSyncTrackingCrossFactorDesign.RowDirection(RawAccelTrackingDirection.BothAxes, row.RowIndex);
            var (vx, vy) = RawAccelSyncTrackingCrossFactorDesign.DirectionVector(direction);
            int index = row.RowIndex % 27;
            return byRow[index].Select(s => s with
            {
                TrackingDesignRowIndex = row.RowIndex,
                TimeSeconds = s.TimeSeconds + (slot - originalRow[index]) * RawAccelSyncTrackingCrossFactorDesign.SegmentSeconds,
                TargetYawVelocityDegPerSecond = vx * s.TargetYawVelocityDegPerSecond,
                TargetPitchVelocityDegPerSecond = vy * s.TargetYawVelocityDegPerSecond,
                TrackingObservedTargetYawDeg = vx * s.TrackingObservedTargetYawDeg,
                TrackingObservedTargetPitchDeg = 8 + vy * s.TrackingObservedTargetYawDeg,
                ErrorYawDeg = vx * s.ErrorYawDeg, ErrorPitchDeg = 2 * vy * s.ErrorYawDeg
            });
        }).ToArray();
        var both = RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(dualTrace, dual,
            direction: RawAccelTrackingDirection.BothAxes);
        Check("Every condition runs on both axes in one session", both.IsValid && both.Cells.Count == 54
            && dual.Chunk(2).All(p => Math.Abs(p[0].RowIndex - p[1].RowIndex) == 27));
        var errorXY = RawAccelAxisError.Measure("Tracking", dualTrace);
        Check("Measured vertical error is independent of horizontal error", errorXY is { XRms: > 0 }
            && Math.Abs(errorXY.YRms - 2 * errorXY.XRms) < 1e-7);
        Check("Horizontal-only trace cannot pass both-axis validation",
            !RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
                dualTrace.Where(s => s.TrackingDesignRowIndex < 27).ToArray(), dual,
                direction: RawAccelTrackingDirection.BothAxes).IsValid);
        var pairedRun = trackingRecords[0] with { TrackingDirection = RawAccelTrackingDirection.BothAxes,
            TrackingCrossFactorCells = both.Cells, TrackingCrossFactorValidationStatus = both.Status };
        var combinedInteractions = RawAccelSyncTrackingCrossFactorDesign.Analyze(new[] { pairedRun });
        Check("Both axes produce one independent session per interaction", combinedInteractions.Count == 15
            && combinedInteractions.Any(i => i.ValidSessions == 1) && combinedInteractions.All(i => i.ValidSessions <= 1));
        Check("A dual-axis record cannot reuse one axis twice", !RawAccelSyncTrackingCrossFactorDesign.HasValidCells(pairedRun with
            { TrackingCrossFactorCells = trackingSessionValidation.Cells.Concat(trackingSessionValidation.Cells).ToArray() }));
        var invalidCells = trackingRecords[0].TrackingCrossFactorCells!.ToArray();
        invalidCells[1] = invalidCells[0];
        Check("Tracking duplicate cells fail validation without corrupting History",
            !RawAccelSyncTrackingCrossFactorDesign.HasValidCells(trackingRecords[0] with { TrackingCrossFactorCells = invalidCells }));
        var alteredRadius = trackingRecords[0].TrackingCrossFactorCells!.ToArray();
        alteredRadius[0] = alteredRadius[0] with { TargetAngularRadiusDeg = 2 * trackingReferenceRadius };
        Check("Tracking rejects an altered angular radius or non-finite view samples",
            !RawAccelSyncTrackingCrossFactorDesign.HasValidCells(trackingRecords[0] with { TrackingCrossFactorCells = alteredRadius })
            && !RawAccelSyncTrackingCrossFactorDesign.ValidateAndSummarize(
                trackingSyntheticSamples.Select((s, i) => i == 100 ? s with { ViewPitchDeg = double.NaN } : s).ToArray(),
                trackingSequenceA).IsValid);
        var jointDefinitions = RawAccelSyncCrossFactorPowerPlanning.DefinitionsFor(true);
        int jointHypotheses = jointDefinitions.Count * interactionPlan.CandidateIds.Count;
        int jointN = RawAccelSyncStatistics.RequiredSessionsPerCondition(
            interactionPilotSd, interactionMde, interactionAlpha, interactionPower, jointHypotheses)!.Value;
        var jointPlan = interactionPlan with
        {
            SchemaVersion = 2,
            SampleSizeMethod = RawAccelSyncCrossFactorPowerPlanning.JointSampleSizeMethod,
            SimultaneousHypotheses = jointHypotheses,
            Endpoints = jointDefinitions.Select(d => new RawAccelSyncCrossFactorPowerEndpointPlan(
                d.MetricKey, d.Task, d.Metric, d.FactorA, d.FactorB, d.Unit,
                interactionPilotSd, interactionMde, jointN)).ToArray(),
            MaximumRequiredSessionsPerCondition = jointN,
            PlannedSessionsPerCondition = RawAccelSyncCrossFactorPowerPlanning.RoundToBalancedSessionsPerCondition(jointN)!.Value,
        };
        var jointRecords = powerComparisonRecords.Select(record => record with
        {
            TrackingCrossFactorDesignId = RawAccelSyncTrackingCrossFactorDesign.DesignId,
            TrackingCrossFactorDesignVersion = RawAccelSyncTrackingCrossFactorDesign.Version,
            TrackingCrossFactorValidationStatus = trackingSessionValidation.Status,
            TrackingCrossFactorCells = trackingSessionValidation.Cells
        }).ToArray();
        var jointResults = RawAccelSyncCrossFactorPowerPlanning.Compare(jointRecords, jointPlan, "cross-factor-a");
        Check("Joint registration locks 30 OA72 and 15 Tracking outcomes with a 45 × candidate family",
            jointHypotheses == 135 && jointN >= interactionRequired
            && RawAccelSyncCrossFactorPowerPlanning.Validate(jointPlan, jointPlan.ExperimentGroupId, out _)
            && !RawAccelSyncCrossFactorPowerPlanning.Validate(jointPlan with { SchemaVersion = 1 }, jointPlan.ExperimentGroupId, out _)
            && jointResults.Count == 45 && jointResults.Count(x => x.Task == "Tracking") == 15
            && jointResults.Any(x => x.Task == "Tracking" && x.BaselineSessions == 3 && x.CandidateSessions == 3)
            && jointResults.All(x => x.Estimate == null));

        Console.WriteLine(failures == 0
            ? "[rawaccel-sync-check] RESULT: PASS"
            : $"[rawaccel-sync-check] RESULT: FAIL ({failures})");
        return failures;
    }

    static RawAccelSyncAimSample AimSample(
        int targetId, double time, double yawError, double pitchError,
        bool clicked = false, bool? colliderHit = null) =>
        new(targetId, "Flick", time, yawError, pitchError, 1.0,
            18, 3, "medium", "medium", "short", "Horizontal Right",
            Clicked: clicked, ColliderHit: colliderHit);

    // A small, in-memory archive for the headless menu check. Never write it to player history.
    internal static RawAccelSyncSettingsRunRecord[] MenuRecords(bool jump = false)
    {
        var dpi = RawAccelSynchronousSettingsFinder.BuildPreflight(800,
            0.41, CreateState(1000, 0), "default").Dpi;
        RawAccelSyncSettingsRunRecord Preview(string name, int speed, int day, bool baseline)
        {
            var profile = RawAccelSyncProfile.FromSettingsProfile(CreateProfile(1000, 0, syncSpeed: speed));
            if (jump)
            {
                var axis = JumpCalibrationChecks.Axis with { JumpInput = speed };
                profile = profile with { X = axis, Y = axis };
            }
            return CreateRunRecord(name, profile, new RawAccelSyncTaskMetrics(name, ValidBlocks: 1), dpi,
                DateTimeOffset.UnixEpoch.AddDays(day), $"layout-{day}", false, baseline) with
            {
                SchemaVersion = 4,
                ProfileName = "Long profile name for a wrapped experiment summary · " + name,
                TargetDesignId = RawAccelSyncCrossFactorDesign.DesignId,
            };
        }
        return new[] { Preview("baseline", 5, 2, true), Preview("candidate", 6, 2, false), Preview("older", 4, 1, true) };
    }

    static RawAccelSyncSettingsRunRecord CreateRunRecord(
        string candidateId,
        RawAccelSyncProfile profile,
        RawAccelSyncTaskMetrics metrics,
        RawAccelSyncDpiResolution dpi,
        DateTimeOffset created,
        string experimentGroupId,
        bool isHoldout,
        bool isBaseline) =>
        new(
            3,
            Guid.NewGuid().ToString("N"),
            created,
            candidateId,
            profile.Name + "|" + profile.X.SyncSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            profile.Name,
            800,
            0.41,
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
            1200,
            experimentGroupId,
            isBaseline,
            "test-context-" + experimentGroupId,
            12345,
            false,
            0.0625,
            100.0,
            false,
            0.0625,
            100.0);

    static RawAccelSettingsService.State CreateState(
        double outputDpi,
        double defaultDpi,
        IReadOnlyList<RawAccelSettingsService.Device>? devices = null,
        bool? defaultDeviceDisabled = false,
        double domainX = 1,
        double domainY = 1,
        double rangeX = 1,
        double rangeY = 1,
        double inputCap = 0,
        double syncSpeed = 5,
        bool combinedInput = true)
    {
        var axis = new RawAccelSettingsService.Axis(
            "synchronous", true, null, 0, 0, null, null, 0.5,
            null, null, 1, 1.5, null, null, null, null, syncSpeed, null);
        var profile = new RawAccelSettingsService.Profile(
            "default", axis, axis, outputDpi, 1, 1, 1,
            domainX, domainY, rangeX, rangeY, combinedInput, 2, 0, 0, 0, 0, 0, inputCap);
        var discovery = new RawAccelSettingsService.Discovery(
            "settings.json", true, "self-test fixture", null, null, null, false, "fixture");
        return new RawAccelSettingsService.State(
            discovery, "valid", "1.7.0", defaultDeviceDisabled, false, defaultDpi, 0,
            new[] { profile }, devices ?? Array.Empty<RawAccelSettingsService.Device>(), null);
    }

    static RawAccelSettingsService.Profile CreateProfile(
        double outputDpi,
        double defaultDpi,
        double domainX = 1,
        double domainY = 1,
        double inputCap = 0,
        double syncSpeed = 5)
    {
        return CreateState(outputDpi, defaultDpi, domainX: domainX, domainY: domainY,
            inputCap: inputCap, syncSpeed: syncSpeed).Profiles[0];
    }
}
