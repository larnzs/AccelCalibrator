using System.Text;
using ValTrainer.Core;

namespace ValTrainer.Modes;

internal static class JumpCalibrationChecks
{
    internal static readonly RawAccelSyncAxis Axis = new() { Enabled = true, Mode = "jump", JumpInput = 10, JumpOutput = 2, Smooth = 0, Gain = false };
    internal const string Fixture = """
        {"profiles":[{"name":"default","Output DPI":800,
        "Whole or horizontal accel parameters":{"mode":"jump","Cap / Jump":{"x":10,"y":2,"extra":23},"Gain / Velocity":false,"smooth":0,"gamma":99},
        "Vertical accel parameters":{"mode":"jump","Cap / Jump":{"x":7,"y":1.7},"Gain / Velocity":true,"smooth":0.4},
        "Input speed calculation parameters":{"Whole/combined accel (set false for 'by component' mode)":false}},
        {"name":"keep","unrelated":42}]}
        """;
    internal static RawAccelTrial MenuTrial()
    {
        var temp = Directory.CreateTempSubdirectory("jump-layout-");
        try
        {
            var path = Path.Combine(temp.FullName, "settings.json");
            File.WriteAllText(path, Fixture);
            return new RawAccelTrial(path, "default");
        }
        finally { temp.Delete(true); }
    }

    internal static void Run(Action<string, bool> check, RawAccelSettingsService.State state)
    {
        void Test(string label, bool ok) => check("Jump · " + label, ok);
        static RawAccelSyncCurveResponse Sample(double v, double s = 0, bool gain = false, double range = 1) =>
            RawAccelSynchronousSettingsFinder.EvaluateCurve(Axis with { Smooth = s, Gain = gain }, v, range);
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-8;
        Test("sharp activation", Sample(9.999).EffectiveSensitivity == 1 && Sample(10).EffectiveSensitivity == 2 &&
            Sample(11).OutputVelocity == 22 && Sample(10).ResponseElasticity == null);
        Test("smoothing starts at Input times Smooth = 1", Sample(10, .099).EffectiveSensitivity == 2 && Sample(10, .1).EffectiveSensitivity == 1.5);
        Test("integrated gain", Sample(0, 0, true).EffectiveSensitivity == 1 && Sample(10, 0, true).EffectiveSensitivity == 1 &&
            Sample(20, 0, true).EffectiveSensitivity == 1.5 && Sample(20, 0, true).ActualGain == 2 &&
            Sample(20, 0, true).TransitionProgress == .5);
        Test("smooth gain and legacy slope", Near(Sample(10, .5, true).EffectiveSensitivity,
            1 + (Math.Log(2) - Math.Log(1 + Math.Exp(-4 * Math.PI))) / (4 * Math.PI)) &&
            Near(Sample(10, .5, true).ActualGain, 1.5) && Near(Sample(10, .5).ActualGain, 1.5 + Math.PI));
        Test("range applied once", Sample(15, 0, false, .5).EffectiveSensitivity == 1.5);
        Test("flat curve has no transition", RawAccelSynchronousSettingsFinder.EvaluateCurve(Axis with { JumpOutput = 1 }, 15).TransitionProgress == 0);
        var profiles = RawAccelSettingsService.ParseProfiles(Fixture);
        var original = profiles[0];
        var p = RawAccelSyncProfile.FromSettingsProfile(original);
        bool Ready(RawAccelSettingsService.Profile source, bool jump = true) => RawAccelSynchronousSettingsFinder.BuildPreflight(
            1600, .33, state with { Profiles = new[] { source } }, "default", true, jump).CanRun;
        Test("Both modes accept independent Jump settings with no sync fields", Ready(original) && Ready(original with { CombinedInput = true }));
        Test("Wrong family blocked", !Ready(original, false) && !Ready(state.Profiles[0]));
        var noAccel = original.Horizontal with { Mode = "noaccel" };
        Test("inactive X uses Y threshold", Ready(original with { Horizontal = noAccel }) &&
            RawAccelSyncProfile.FromSettingsProfile(original with { Horizontal = noAccel }).ReferenceInputSpeed() == 7);
        Test("invalid curve rejected", !Ready(original with { Horizontal = original.Horizontal with { JumpInput = 0 } }) &&
            !Ready(original with { Vertical = original.Vertical with { Smooth = 1.01 } }));
        Test("Whole uses vector magnitude, components use separate speeds",
            Near((p with { Combined = true }).EvaluateCombinedMultiplier(8, 8), 2) && p.EvaluateAxisMultiplier(8, false) == 1);
        Test("directional weight and speed cap", Near((p with { DomainX = 2, RangeX = .5 }).StaticDirectionalResponse(5, 0), 1.2)
            && Near((p with { InputSpeedCap = 5 }).StaticDirectionalResponse(10, 0), .4));
        Test("profile sampling uses Jump Input", RawAccelSynchronousSettingsFinder.BuildProfileCurve(original, false).Count == 129);
        var step = p with { Y = p.Y with { JumpInput = 8 } };
        Test("controlled field and interpolation", RawAccelSynchronousSettingsFinder.OnlyOneControlledParameterChanged(p, step, out var field) &&
            field == "Y Jump Input" && RawAccelSynchronousSettingsFinder.NumericLevel(step, field) == 8);
        var dir = Directory.CreateTempSubdirectory("jump-change-");
        try
        {
            string file = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(file, Fixture);
            var trial = new RawAccelTrial(file, "default");
            var fields = trial.Fields.Where(f => f.JumpPoint || f.Key == "smooth" || f.Key == "Output DPI").ToList();
            Test("Min and both active Jump curves", fields.Count == 7 && fields.Single(x => x.Key == "Output DPI").Value == .8 &&
                !trial.Fields.Any(x => x.Key is "syncSpeed" or "gamma" or "motivity"));
            var saved = UI.RawAccelEditor.SavedChange(trial, original, step);
            Test("load Y threshold from History", saved.Item1.Label == "Y · Jump Input" && saved.Item2 == 8);
            var proposal = trial.PreviewMany(new[]{(saved.Item1,8d),(fields.Single(f=>f.Label=="X · Jump Output"),1.8),
                (fields.Single(f=>f.Key=="Output DPI"),.95)});
            var text = Encoding.UTF8.GetString(proposal);
            var edited = RawAccelSettingsService.ParseProfiles(text)[0];
            Test("nested JSON preserves siblings and unknown profile fields", edited.Horizontal.JumpInput == 10 && edited.Horizontal.JumpOutput == 1.8 &&
                edited.Vertical.JumpInput == 8 && edited.Vertical.JumpOutput == 1.7 && edited.OutputDpi == 950 && edited.Horizontal.Gamma == 99 &&
                text.Contains("extra") && text.Contains("unrelated") && trial.Unchanged());
            trial.Apply(proposal, _ => Task.FromResult(true)).GetAwaiter().GetResult();
            new RawAccelTrial(file, "default").Apply(null, _ => Task.FromResult(true)).GetAwaiter().GetResult();
            Test("driver restore after restart", File.ReadAllText(file) == Fixture);
            var model = new CalibrationStudy { Jump = true, Fields = fields.Where(f => f.Key != "Output DPI").Select(f => SearchField.Range(f.Label, f.Value, 12)).ToArray(), Budget = 4 };
            var report = CalibrationChecks.Fixture();
            model.Record(model.Next()!, report with { Curve = p, Samples = report.Samples.Select(s => s with { Along = s.Direction is 2 or 6 ? 1.4 : 0 }).ToArray() }, 4, 1);
            var next = model.Next()!;
            Test("isolated vertical threshold probe", next.Values[0] == 10 && next.Values[3] > 7 && next.Values[4] == 1.7);
            Test("histories separated", CalibrationStudy.Folder(true) != CalibrationStudy.Folder(false));
        }
        finally { dir.Delete(true); }
    }
}
