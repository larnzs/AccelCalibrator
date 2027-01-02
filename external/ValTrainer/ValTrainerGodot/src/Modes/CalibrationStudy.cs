using System.Text.Json;

using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Modes;

internal sealed record SearchField(string Name, double Start, double Low, double High, bool Switch = false)
{
    public const string GameX = "Game X", GameY = "Game Y";
    public bool Game => Name is GameX or GameY;
    public double Value(double u) => Switch ? (u >= .5 ? 1 : 0) : Low + (High - Low) * u;
    public double Normalize(double v) => (v - Low) / (High - Low);
    public static SearchField Range(string name, double v, int width)
    {
        if (width is < 1 or > 50 || !double.IsFinite(v)) throw new ArgumentOutOfRangeException();
        if (name.EndsWith("Gain (0/1)")) return new(name, v, 0, 1, true);
        double span = Math.Abs(v) * width / 100, min = 0, max = double.MaxValue;
        if (name.EndsWith("· Jump Output") && v>=1) min=1;
        if (name.EndsWith("· motivity")) min = Math.Min(v, 1.00001);
        if (name.EndsWith("· smooth")) { span = width / 100d; max = 1; }
        if (name.Contains("half-life")) span = Math.Max(span, width / 10d);
        if (name.StartsWith("Range ")) span = Math.Max(span, width / 100d);
        if (name == "Lp norm") { min = 1; max = 16; }
        if (name is GameX or GameY) { min = SensInput.Min; max = SensInput.Max; }
        var result = new SearchField(name, v, Math.Max(min, v - span), Math.Min(max, v + span));
        if (!(result.High > result.Low && result.Low <= v && result.High >= v))
            throw new InvalidOperationException("No valid search range for " + name);
        return result;
    }
}

internal sealed record CalibrationStep(string Stage, double[] Values, int Seed, double? Sigma = null,
    double? Gain = null);

internal sealed record CalibrationBlock(CalibrationStep Step, MotorReport Report, int Comfort, int Fatigue,
    DateTimeOffset Time, bool Accepted)
{
    public double Score(double[] weights) => Report.Loss.Zip(weights).Sum(p => p.First * p.Second);
}

internal sealed class CalibrationStudy
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Context { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Original { get; set; } = "";
    public string Current { get; set; } = "";
    // Missing on V4 saves. Never pool the old long-range drill with a five-range trial.
    public bool Progressive { get; set; }
    public bool Horizontal { get; set; } = true;
    public bool Vertical { get; set; } = true;
    public bool Advanced { get; set; }
    public int Budget { get; set; }
    public SearchField[] Fields { get; set; } = Array.Empty<SearchField>();
    public double[] Weights { get; set; } = new double[] { .34, .33, .33 };
    public List<CalibrationBlock> Blocks { get; set; } = new();
    public bool Adopted { get; set; }
    public bool NeedsRest { get; set; }
    public int Cycle { get; set; }
    public int ValidationFrom { get; set; }
    public string Focus { get; set; } = "Balanced";
    public string? Note { get; set; }
    public bool Jump { get; set; }
    public static string Folder(bool jump) => Paths.DataSubDir(jump ? "rawaccel/jump-v4" : "rawaccel/intelligent-v4");
    static string Active(bool jump) => Path.Combine(Folder(jump),"active.json");
    public static CalibrationStudy? Load(bool jump)
    {
        if(!File.Exists(Active(jump))) return null;
        var model=JsonSerializer.Deserialize<CalibrationStudy>(File.ReadAllBytes(Active(jump)));
        if(model==null || model.Jump!=jump) throw new InvalidDataException("Mismatched V4 calibration family.");
        return model;
    }
    public void Save()
    {
        if (!Main.I.SavesData) return;
        string tmp = Active(Jump) + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(tmp, Active(Jump), true);
    }
    public static void Archive(bool jump)
    {
        if (File.Exists(Active(jump))) File.Move(Active(jump), Path.Combine(Folder(jump), Guid.NewGuid().ToString("N") + ".json"));
    }

    public static string SetupKey(string path)
    {
        var app = Main.I;
        var s = app.Settings;
        var size = app.GetViewport().GetVisibleRect().Size;
        return FormattableString.Invariant($"{path}|{s.SourceControls}|{app.Sens:R}|{app.VerticalRatio:R}|{s.Dpi}|{s.PollingHz}|{s.SourceFov:R}|{s.ValorantFov:R}|{size.X / size.Y:R}|{s.AccountId}");
    }

    public double[] Initial() => Fields.Select(f => f.Start).ToArray();
    public CalibrationBlock[] Search() => Blocks.Where(b => b.Accepted && b.Step.Stage is "Baseline" or "Search" or "Reference").ToArray();
    public CalibrationBlock[] Validation() => Blocks.Skip(ValidationFrom).Where(b => b.Accepted && b.Step.Stage.StartsWith("Check")).ToArray();
    public static bool Safe(double[] a, double[] b) =>
        a.Zip(b).All(p => p.First <= p.Second + .045);
    public CalibrationBlock? Leader()
    {
        var rows = Search();
        if (rows.Length == 0) return null;
        if (Progressive) return Pick()?.Trial;
        return rows.Where(b => b.Step.Stage != "Reference" && Safe(b.Report.Loss, rows[0].Report.Loss)
            && b.Comfort >= rows[0].Comfort - 1)
            .OrderBy(b => b.Score(Weights)).FirstOrDefault();
    }

    // A directional hypothesis for one isolated first trial. Subsequent points can
    // change several coordinates together. Terminal error alone is not causal.
    double[]? Probe(MotorReport report)
    {
        var endpoints = report.Samples.Where(s => !s.Probe && s.Task == "Flick").ToArray();
        if (endpoints.Length < 8) return null;
        var options = Fields.Select((f, i) => (f, i)).Where(x => x.f.Name.EndsWith("· syncSpeed")
            || x.f.Game || x.f.Name.StartsWith("Sensitivity multiplier")
            || Jump && (x.f.Name.EndsWith("· Jump Input") || x.f.Name.EndsWith("· Jump Output") || x.f.Name==JumpCalibration.Minimum)).ToList();
        double strength = .20;
        double[]? result = null;
        foreach (var (field, i) in options)
        {
            bool vertical = field.Name.StartsWith("Y ·") || field.Name == SearchField.GameY;
            bool horizontal = field.Name.StartsWith("X ·") || field.Name == SearchField.GameX;
            var rows = endpoints.Where(s => vertical ? s.Direction is 2 or 6 : horizontal ?
                s.Direction is 0 or 4 : true).ToArray();
            if (rows.Length < 2) continue;
            double bias = rows.Average(s => Math.Clamp(s.Along, -1, 1));
            if (Math.Abs(bias) <= strength) continue;
            bool increase = field.Name.EndsWith("· syncSpeed") ? bias > 0 : bias < 0;
            if (Jump && field.Name.EndsWith("· Jump Input"))
            {
                var axis = vertical ? report.Curve?.Y : report.Curve?.X;
                if(axis==null || axis.JumpOutput==1) continue;
                increase = (bias>0)==(axis.JumpOutput>1);
            }
            double trial = (field.Start + (increase ? field.High : field.Low)) / 2;
            if (trial == field.Start) continue;
            strength = Math.Abs(bias); result = Initial(); result[i] = trial;
        }
        return result;
    }

    internal sealed record Standing(CalibrationBlock Trial, int Count, double[] Loss, double Score, double Comfort, bool Eligible);

    // Pool all accepted repeats of each actual setting, including older Reference and
    // Check trials. Never treat a tracking frame as an independent observation.
    internal Standing[] Standings()
    {
        var groups = Blocks.Where(b => b.Accepted)
            .GroupBy(b => string.Join("|", b.Step.Values.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))))
            .Select(g => new Standing(g.First(), g.Count(),
                Enumerable.Range(0, 3).Select(t => g.Average(b => b.Report.Loss[t])).ToArray(),
                g.Average(b => b.Score(Weights)), g.Average(b => b.Comfort), true)).ToArray();
        if (groups.Length == 0) return groups;
        var baseline = groups[0];
        return groups.Select(g => g with {
            Eligible = Safe(g.Loss, baseline.Loss) && g.Comfort >= baseline.Comfort - 1
        }).OrderByDescending(g => g.Eligible).ThenBy(g => g.Score).ToArray();
    }

    internal Standing? Pick()
    {
        var ranked = Standings();
        if (ranked.Length == 0) return null;
        var baseline = ranked.First(x => x.Trial.Step.Stage == "Baseline");
        return ranked[0].Score + .005 < baseline.Score ? ranked[0] : baseline;
    }

    // Start on readable ticks and halve the spacing as evidence accumulates.
    // Work in actual parameter units and never expand beyond the approved interval.
    internal static double Grid(SearchField f, double v, int round)
    {
        if (f.Switch) return v >= .5 ? 1 : 0;
        double width = f.High - f.Low;
        double unit = f.Name.EndsWith("syncSpeed") || f.Name.EndsWith("Jump Input") ? 1 : .5;
        while (unit * 2 > width && unit > 1e-12) unit /= 2;
        unit /= 1 << Math.Min(10, round / 2);
        double low = Math.Ceiling(f.Low / unit), high = Math.Floor(f.High / unit);
        if (low > high) return Math.Clamp(v, f.Low, f.High);
        return Math.Clamp(Math.Clamp(Math.Round(v / unit, MidpointRounding.AwayFromZero), low, high) * unit, f.Low, f.High);
    }

    CalibrationStep? ProgressiveStep(CalibrationBlock[] rows, int n)
    {
        if (n >= Budget) return null;
        var best = Pick()!.Trial.Step.Values;
        double[] Scale(double[] values) => Fields.Select((f, i) => f.Normalize(values[i])).ToArray();
        var x = rows.Select(b => Scale(b.Step.Values)).ToArray();
        var y = rows.Select(b => b.Report.Loss).ToArray();
        if (n == 0 && Probe(rows[0].Report) is { } probe)
        {
            var trial = Fields.Select((f,i) => probe[i] == f.Start ? f.Start : Grid(f, probe[i], 0)).ToArray();
            if (trial.Where((v,i) => Math.Abs(v - Fields[i].Start) > 1e-7).Any())
                return new("Search", trial, 17);
        }
        for (int level = n; level <= n + 8; level += 2)
        {
            double[] Snap(double[] p) => Fields.Select((f,i) =>
                f.Normalize(Grid(f, f.Value(p[i]), level))).ToArray();
            var proposal = CalibrationSearch.TryPropose(x, y, n, Scale(best), Snap, Weights);
            if (proposal == null) continue;
            var values = Fields.Select((f,i) => Grid(f, f.Value(proposal.Point[i]), level)).ToArray();
            return new("Search", values, 17, proposal.Sigma, proposal.Improvement);
        }
        return null;
    }

    public CalibrationStep? Next()
    {
        var rows = Search();
        int n = rows.Count(b => b.Step.Stage == "Search");
        if (rows.Length == 0) return new("Baseline", Initial(), 17);
        if (Progressive) return ProgressiveStep(rows, n);
        if (n == 0 && Probe(rows[0].Report) is { } probe)
            return new("Search", probe, 17);
        var leader = Leader()!;
        if (n > 0 && n % 3 == 0 && rows[^1].Step.Stage != "Reference")
            return new("Reference", Initial(), 17);
        if (n < Budget)
        {
            double[] Scale(double[] a) => Fields.Select((f, i) => f.Normalize(a[i])).ToArray();
            double[] Snap(double[] p) => Fields.Select((f, i) => f.Switch ? f.Value(p[i]) : p[i]).ToArray();
            var proposal = CalibrationSearch.Propose(rows.Select(b => Scale(b.Step.Values)).ToArray(),
                rows.Select(b => b.Report.Loss).ToArray(), n, Scale(leader.Step.Values), Snap);
            return new("Search", Fields.Select((f, i) => f.Value(proposal.Point[i])).ToArray(),
                17, proposal.Sigma, proposal.Improvement);
        }
        int j = Validation().Length;
        if (leader == rows[0] || j >= (Advanced ? 4 : 2)) return null;
        bool original = j is 0 or 3;
        return new(original ? "Check A" : "Check B", original ? Initial() : leader.Step.Values, 401 + Cycle * 29 + j / 2);
    }

    public bool Confirmed()
    {
        var validation = Validation();
        if (NeedsRest || validation.Length != (Advanced ? 4 : 2)) return false;
        var a = validation.Where(b => b.Step.Stage == "Check A").ToArray();
        var b = validation.Where(b => b.Step.Stage == "Check B").ToArray();
        return a.Length == b.Length && a.OrderBy(t => t.Step.Seed).Zip(b.OrderBy(t => t.Step.Seed)).All(pair =>
            pair.First.Step.Seed == pair.Second.Step.Seed &&
            pair.Second.Step.Values.SequenceEqual(Leader()!.Step.Values) &&
            Safe(pair.Second.Report.Loss, pair.First.Report.Loss) &&
            pair.Second.Comfort >= pair.First.Comfort - 1 &&
            pair.Second.Score(Weights) + .005 < pair.First.Score(Weights));
    }

    public void Record(CalibrationStep step, MotorReport report, int comfort, int fatigue)
    {
        bool drift = step.Stage is "Reference" or "Check A" &&
            report.Loss.Zip(Search()[0].Report.Loss).Count(p => p.First > p.Second + .10) >= 2;
        NeedsRest = drift || fatigue >= 6;
        Note = NeedsRest ? "Fatigue or performance drift. Rest and repeat this block. It is excluded." : null;
        Blocks.Add(new(step, report, comfort, fatigue, DateTimeOffset.UtcNow, !NeedsRest));
        if (step.Stage == "Baseline" && !NeedsRest) Focus = report.Priority();
    }

    public (float X, float Y) Controls(double[] values)
    {
        double Read(string name, float fallback)
        {
            int i = Array.FindIndex(Fields, f => f.Name == name);
            return i < 0 ? fallback : values[i];
        }
        var app = Main.I;
        return ((float)Read(SearchField.GameX, app.Sens), (float)Read(SearchField.GameY, app.Sens * app.VerticalRatio));
    }

    public byte[]? Preview(RawAccelTrial trial, double[] values)
    {
        if (Fields.Length < 1 || (!Advanced && Fields.Length > 6) || Fields.Length > trial.Fields.Count + 2 ||
            Fields.Select(f => f.Name).Distinct().Count() != Fields.Length || values.Length != Fields.Length || trial.ProfileName != Profile
            || trial.OriginalHash != Original || trial.CurrentHash != Current || !trial.Unchanged())
            throw new IOException("Profile or settings changed. Restore or archive before restarting.");
        var edits = new List<(RawAccelTrial.Field, double)>();
        for (int i = 0; i < Fields.Length; i++)
        {
            var field = Fields[i];
            double v = values[i];
            if (!double.IsFinite(v) || v < field.Low - 1e-10 || v > field.High + 1e-10)
                throw new InvalidDataException("Outside approved range: " + field.Name);
            if (field.Game) continue;
            var target = trial.Fields.Single(f => f.Label == field.Name);
            if (target.Value != v) edits.Add((target, v));
        }
        return edits.Count == 0 ? null : trial.PreviewMany(edits);
    }
}
