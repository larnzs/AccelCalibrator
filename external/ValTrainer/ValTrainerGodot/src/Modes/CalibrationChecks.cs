using System.Text;
using System.Text.Json;
using ValTrainer.Analysis;
using ValTrainer.Core;

namespace ValTrainer.Modes;

// Minimal deterministic rig. Godot still owns the live target, projection and ray hit test.
internal class CalibrationRig : System.Reflection.DispatchProxy
{
    internal readonly Game.PlayerView View = new();
    internal Game.Target Target = null!;
    internal float Time;
    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
        method!.Name switch
        {
            "get_View" => View,
            "get_Now" => Time,
            "SpawnTarget" => Target,
            "set_TrialSens" or "get_RawAccelOriginalInputSummary" => null,
            "get_BulletWallDist" => float.PositiveInfinity,
            _ => throw new NotSupportedException(method.Name)
        };
}

internal static class CalibrationChecks
{
    internal static RawAccelTrial MenuTrial()
    {
        var temp = Directory.CreateTempSubdirectory("v4-layout-");
        try
        {
            string file = Path.Combine(temp.FullName, "settings.json");
            File.WriteAllText(file, """{"profiles":[{"name":"p","Output DPI":900,"Whole or horizontal accel parameters":{"mode":"synchronous","syncSpeed":4,"gamma":1,"motivity":1.5,"smooth":0.5}}]}""");
            return new RawAccelTrial(file, "p");
        }
        finally { temp.Delete(true); }
    }

    internal static bool Play(Main app, bool jump = false, int axes = 0, bool advanced = false)
    {
        var temp = Directory.CreateTempSubdirectory("v4-game-");
        var game = System.Reflection.DispatchProxy.Create<Game.IGame, CalibrationRig>();
        var rig = (CalibrationRig)game;
        rig.Target = Game.Target.Create(.14f, Godot.Colors.Red, false);
        app.AddChild(rig.Target);
        try
        {
            string path = Path.Combine(temp.FullName, "settings.json");
            File.WriteAllText(path, jump ? JumpCalibrationChecks.Fixture : """{"profiles":[{"name":"p","Output DPI":730,"Whole or horizontal accel parameters":{"mode":"synchronous","syncSpeed":4,"gamma":1,"motivity":1.5,"smooth":0.5}}]}""");
            var file = new RawAccelTrial(path, jump ? "default" : "p");
            var study = new CalibrationStudy
            {
                Jump = jump, Progressive = axes != 0, Horizontal = axes != 2, Vertical = axes != 1, Advanced = advanced, Context = CalibrationStudy.SetupKey(path),
                Fields = new[] { SearchField.Range(SearchField.GameY, .4, 10) }
            };
            var mode = new IntelligentCalibrationMode(study, study.Next()!, file);
            mode.Begin(game);
            mode.Confirm();
            for (int i = 0; i < 8000 && !mode.Done; i++)
            {
                const float dt = 1f / 90;
                rig.Time += dt;
                (rig.View.Yaw, rig.View.Pitch) = AimPlusMath.Angles(rig.View.Eye, rig.Target.Position);
                mode.Update(dt);
                if (rig.Time - rig.Target.SpawnTime > .32f)
                    mode.OnBullet(rig.View.Eye, rig.View.Forward, true);
            }
            if (mode.Error != null) Console.WriteLine(mode.Error);
            if (axes != 0)
                return mode.Done && mode.Report != null && mode.Hits == (advanced ? 40 : 20) &&
                    mode.Report.Samples.Select(s => s.RangeIndex).Distinct().Count() == 5 &&
                    mode.Report.Samples.All(s => axes == 3 || (axes == 1 ? s.TargetY == 0 : s.TargetX == 0));
            return mode.Done && mode.Hits == 18 && mode.Report?.Samples.Count(r => r.Task == "Tracking") > 800 &&
                mode.Report.Samples.Count(r => r.Task == "Flick") == 8 && mode.Report.Curve?.IsJump == jump;
        }
        finally { rig.Target.Free(); temp.Delete(true); }
    }

    internal static MotorReport Fixture(RawAccelOriginalInputSummary? raw = null)
    {
        var samples = new List<MotorSample>();
        foreach (var task in new[] { "Flick", "Micro", "Tracking" })
            for (int i = 0; i < (task == "Tracking" ? 360 : 8); i++)
                samples.Add(new(task, i % 8, .3, -.4, .3, -.4, .65, true, .20, 1, 7,
                    task == "Tracking" ? 1d / 30 : 1, 1, 2, 2, 1, 4, 0, false));
        return MotorReport.Analyze(samples, raw);
    }

    internal static void Run(Action<string, bool> check, RawAccelTrial file)
    {
        void Test(string name, bool ok) => check("V4 · " + name, ok);
        var fields = file.Fields.Where(f => f.Key == "syncSpeed").Select(f => SearchField.Range(f.Label, f.Value, 20)).ToArray();
        CalibrationStudy Study(bool advanced = false) => new()
        {
            Fields = fields,
            Budget = 4,
            Profile = file.ProfileName,
            Original = file.OriginalHash,
            Current = file.CurrentHash,
            Advanced = advanced
        };
        var study = Study();
        byte[] bytes = study.Preview(file, new[] { 4.5, 5.5 })!;
        var p = RawAccelSettingsService.ParseProfiles(Encoding.UTF8.GetString(bytes)).First();
        Test("two-axis atomic preview respects locks", p.Horizontal.SyncSpeed == 4.5 && p.Vertical.SyncSpeed == 5.5 &&
            p.OutputDpi == 750 && file.Unchanged() && Encoding.UTF8.GetString(bytes).Contains("preserve"));
        bool rejected = false;
        try { study.Preview(file, new[] { 8d, 5d }); } catch (InvalidDataException) { rejected = true; }
        Test("reject outside approved range", rejected);
        Test("exact 3D hypervolume", Math.Abs(CalibrationSearch.Volume(new[] { new[] { .5, .5, .5 }, new[] { .25, .75, .5 } }) - .15625) < 1e-10);
        Test("Sobol coordinates", CalibrationSearch.Sobol(2, 2).SequenceEqual(new[] { .75, .25 }) &&
            Enumerable.Range(1, 63).All(i => CalibrationSearch.Sobol(i, 6).All(x => x >= 0 && x <= 1)));
        var packet = new Game.RawInputMouseSample
        {
            OriginalInputConsentActive = true,
            OriginalInputTrusted = true,
            OriginalDx = -4,
            OriginalDy = 0,
            OutputDx = -6,
            OutputDy = 1
        };
        var motion = RawAccelOriginalInputAnalyzer.MeasureMotion(new[] { (packet, 2d) }, 2000);
        Test("trusted X/Y input, output and zero-axis handling", motion is
        {
            InputMeanX: 1, InputPeakX: 1,
            OutputCountsPerMsX: 3, TravelRatioX: 1.5, TravelRatioY: null
        });
        packet.ClearOriginalInput();
        Test("revoked packet yields no travel", RawAccelOriginalInputAnalyzer.MeasureMotion(new[] { (packet, 2d) }, 2000) == null);
        var report = Fixture();
        Test("directional metrics", Math.Abs(MotorReport.Rms(report.Samples, s => s.X) - .3) < 1e-6);
        Test("no physical speed fallback", report.Original == null &&
            Fixture(new() { ConsentGranted = true, ConsentRevoked = true, TrustedPackets = 1, DistinctDevices = 1, Speed = new() { Available = true } }).Original == null);
        Test("consent and trust", Fixture(new() { ConsentGranted = true, TrustedPackets = 55, DistinctDevices = 1, Speed = new() { Available = true } }).Original != null);
        foreach (bool advanced in new[] { false, true })
        {
            var design = IntelligentCalibrationMode.Design(advanced, 17, "Tracking");
            Test("all 8 directions · advanced=" + advanced, new[] { "Flick", "Micro" }.All(task => design.Where(t => t.Task == task)
                .Select(t => t.Direction).Distinct().Count() == 8));
            Test("paired targets and held-out order · advanced=" + advanced,
                design.SequenceEqual(IntelligentCalibrationMode.Design(advanced, 17, "Tracking")) &&
                !design.SequenceEqual(IntelligentCalibrationMode.Design(advanced, 401, "Tracking")));
            foreach (string scenario in new[] { "improve", "regress", "flat" })
            {
                var m = Study(advanced);
                int guard = 0;
                while (m.Next() is { } step && guard++ < 20)
                {
                    bool candidate = step.Stage is "Search" or "Check B";
                    double value = !candidate || scenario == "flat" ? .35 : scenario == "regress" && step.Stage == "Check B" ? .45 : .21;
                    var measurement = report with { Loss = new[] { value, value, value }, Samples = Array.Empty<MotorSample>() };
                    m.Record(step, measurement, 5, 1);
                    m = JsonSerializer.Deserialize<CalibrationStudy>(JsonSerializer.Serialize(m))!;
                }
                Test($"{scenario} validation after restart · advanced={advanced}", guard < 20 && m.Confirmed() == (scenario == "improve")
                    && m.Search().Count(x => x.Step.Stage == "Reference") == 1 && m.Search().All(b =>
                        b.Step.Values.Select((v, i) => v >= fields[i].Low && v <= fields[i].High).All(x => x)));
            }
        }
        var empty = report with { Samples = Array.Empty<MotorSample>() };
        var speed = SearchField.Range("X · syncSpeed", 4, 35);
        var motivity = SearchField.Range("X · motivity", 1.5, 35);
        Test("coarse ticks halve during refinement",
            CalibrationStudy.Grid(speed, 3.1, 0) == 3 &&
            CalibrationStudy.Grid(motivity, 1.47, 0) == 1.5 &&
            CalibrationStudy.Grid(motivity, 1.26, 2) == 1.25 &&
            CalibrationStudy.Grid(motivity, 1.37, 4) == 1.375 &&
            CalibrationStudy.Grid(motivity, 1.44, 6) == 1.4375);
        var writer = Path.Combine(Path.GetDirectoryName(file.FilePath)!, "writer.exe");
        Test("missing writer offers manual selection", file.NearbyWriter() == null);
        File.WriteAllText(writer, "inert test fixture");
        Test("find sibling writer without executing it", file.NearbyWriter() == writer);
        File.Delete(writer);

        foreach (bool advanced in new[] { false, true })
        {
            var active = Study(advanced);
            active.Progressive = true;
            active.Budget = advanced ? 4 : 2;
            active.Fields = advanced ? file.Fields.Select(f => SearchField.Range(f.Label, f.Value, 35)).ToArray()
                : new[] { speed, motivity };
            var observed = new List<double[]>();
            bool valid = true;
            int initialBudget = active.Budget;
            for (int round = 0; round <= initialBudget + 2; round++)
            {
                if (round == initialBudget + 1)
                {
                    valid &= active.Next() == null;
                    active.Budget += 2;
                }
                var step = active.Next()!;
                valid &= step.Stage == (round == 0 ? "Baseline" : "Search") &&
                    observed.All(v => !v.SequenceEqual(step.Values)) &&
                    active.Fields.Select((field,j) => step.Values[j] >= field.Low && step.Values[j] <= field.High).All(ok => ok);
                if (round == 1)
                {
                    var preview = active.Preview(file, step.Values);
                    valid &= preview != null && file.Unchanged() && (!advanced || active.Fields.Length > 6);
                }
                observed.Add(step.Values);
                double loss = round == 1 ? .19 : .33;
                active.Record(step, empty with { Loss = new[] { loss, loss, loss } }, 4, 2);
                active = JsonSerializer.Deserialize<CalibrationStudy>(JsonSerializer.Serialize(active))!;
            }
            Test($"five-range restart, unique search, extension and best fit · advanced={advanced}",
                valid && observed.Count == (advanced ? 7 : 5) && active.Next() == null &&
                active.Pick()!.Trial.Step.Values.SequenceEqual(observed[1]));
        }

        var grouped = Study();
        void Add(string stage, double[] values, double loss, int fatigue = 1) =>
            grouped.Record(new(stage, values, 17), empty with { Loss = new[] { loss, loss, loss } }, 5, fatigue);
        Add("Baseline", grouped.Initial(), .3);
        Add("Search", new[] { 4.5, 5.5 }, .1);
        Add("Check A", grouped.Initial(), .3);
        Add("Check B", new[] { 4.5, 5.5 }, .6);
        Add("Search", new[] { 3.5, 5.5 }, .05, 7);
        Test("pool repeat measurements and omit fatigue exclusions",
            grouped.Standings().Length == 2 && grouped.Standings().All(x => x.Count == 2)
            && grouped.Pick()?.Trial.Step.Stage == "Baseline");
        Test("fit five ranges to the narrow FOV without shrinking horizontal-only trials",
            IntelligentCalibrationMode.FieldScale(60, 21f/9, true) * 22.6f + 4 < 14 &&
            IntelligentCalibrationMode.FieldScale(60, 21f/9, false) == 1 &&
            IntelligentCalibrationMode.FieldScale(103, 16f/9, true) == 1);
        var ranges = IntelligentCalibrationMode.RangePlan(false, 17, true, true);
        var tracking = ranges.Where(x => x.Task == "Tracking").ToArray();
        Test("all five depths, increasing amplitude and eight click directions",
            tracking.Length == 5 && tracking.Zip(tracking.Skip(1)).All(pair =>
                pair.First.Depth > pair.Second.Depth && pair.First.Distance < pair.Second.Distance) &&
            new[] { "Flick", "Micro" }.All(task => ranges.Where(x => x.Task == task).Select(x => x.Direction).Distinct().Count() == 8));
        Test("diagonal and curved pursuit", tracking.Any(t => t.Direction % 2 != 0) &&
            tracking.Any(t => IntelligentCalibrationMode.RangePosition(t, Godot.Vector2.Right, .45f, true).Y != 0));

        var probe = Study();
        var over = report with { Samples = report.Samples.Select(s => s with { Along = s.Direction is 2 or 6 ? 1.4 : 0 }).ToArray() };
        probe.Record(probe.Next()!, over, 5, 1);
        var initial = probe.Next()!;
        Test("vertical bias probes Y only", initial.Values[0] == 4 && initial.Values[1] > 6);
        study.Record(study.Next()!, report, 4, 7);
        Test("fatigue excludes trial", study.NeedsRest && study.Search().Length == 0);
        Test("guardrails block single-task regression", !CalibrationStudy.Safe(new[] { .1, .1, .6 }, new[] { .2, .2, .3 }));
    }
}
