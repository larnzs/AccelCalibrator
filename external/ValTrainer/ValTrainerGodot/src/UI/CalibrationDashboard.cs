using Godot;
using ValTrainer.Modes;

namespace ValTrainer.UI;

public partial class SensFinderHubScreen
{
    void PlotHistory(VBoxContainer body, CalibrationStudy m)
    {
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Text));
        var accepted = m.Search();
        if (accepted.Length < 2) return;
        Text("Fatigue / comfort · self ratings 1–7");
        body.AddChild(new CalibrationPlot(m.Blocks.Select(b => (double)b.Fatigue).ToArray(),
            m.Blocks.Select(b => (double)b.Comfort).ToArray()));
        var leader = m.Leader()!;
        Text($"Weighted loss · baseline {accepted[0].Score(m.Weights):0.000} → best eligible {leader.Score(m.Weights):0.000}. A smaller value is better. A task loss increase above 0.045 disqualifies a candidate.");
        foreach (var b in m.Validation())
            Text($"{b.Step.Stage} · target set {b.Step.Seed} · weighted loss {b.Score(m.Weights):0.000}");
        Text("Observed tradeoffs · horizontal Flick loss / vertical Micro loss. Teal marks the 3-task Pareto frontier. Bubble size increases with Tracking loss.");
        body.AddChild(new CalibrationScatter(accepted.Select(b => new CalibrationDot(b.Report.Loss[0], b.Report.Loss[1],
            !accepted.Any(a => CalibrationSearch.Dominates(a.Report.Loss, b.Report.Loss)), 3 + 7 * b.Report.Loss[2])).ToArray()));
        var selector = new OptionButton();
        foreach (var f in m.Fields) selector.AddItem(f.Name);
        body.AddChild(selector);
        Text("Parameter value vs weighted loss · descriptive only when multiple controls change");
        var holder = VBox(4 * K);
        body.AddChild(holder);
        void Plot(int index)
        {
            foreach (var node in holder.GetChildren()) { holder.RemoveChild(node); node.QueueFree(); }
            holder.AddChild(new CalibrationScatter(accepted.Select(b => new CalibrationDot(
                m.Fields[index].Game ? Units(b.Step.Values[index]) : b.Step.Values[index], b.Score(m.Weights), b == leader)).ToArray()));
        }
        selector.ItemSelected += i => Plot((int)i);
        Plot(0);
        if (accepted[0].Report.Curve is not { } a || leader.Report.Curve is not { } best) return;
        var current = m.Blocks[^1].Report.Curve ?? a;
        double max = 3 * a.ReferenceInputSpeed();
        if (a.IsJump)
            max = 3 * new[] { a, best, current }.Max(p => Math.Max(
                p.X.Enabled ? p.X.JumpInput / p.DomainX : 0,
                p.Y.Enabled ? p.Y.JumpInput / p.DomainY : 0));
        if (!double.IsFinite(max) || max <= 0) return;
        var speeds = Enumerable.Range(1, 128).Select(i => max * i / 128).ToArray();
        foreach (int heading in new[] { 0, 90 })
        {
            double[] Response(RawAccelSyncProfile p) => speeds.Select(x => p.StaticDirectionalResponse(x, heading)).ToArray();
            Text($"{(heading == 0 ? "Right" : "Down")} · static multiplier over 0–{max:0.##} driver speed units · baseline / last measured / leader");
            var curves = new[] { Response(a), Response(current), Response(best) };
            if (curves.Any(c => c.Any(x => !double.IsFinite(x)))) continue;
            body.AddChild(new CalibrationPlot(curves));
            double[] Gain(double[] c) => c.Select((v, i) => v * (i + 1) - (i == 0 ? 0 : c[i - 1] * i)).ToArray();
            Text("Output speed slope · finite differences, excludes temporal filters and rounding");
            body.AddChild(new CalibrationPlot(curves.Select(Gain).ToArray()));
        }
    }

    void PlotMotor(VBoxContainer body, MotorReport report)
    {
        void Text(string s) => body.AddChild(Paragraph(s, UiTheme.Body, 15, UiTheme.Text));
        var endpoints = report.Samples.Where(s => s.Task != "Tracking" && !s.Probe).ToArray();
        Text("Endpoint error in radii · right / up positive · overshoot (teal), short (amber), within ±1 along approach (white)");
        body.AddChild(new CalibrationScatter(endpoints.Select(s => new CalibrationDot(s.X, s.Y,
            s.Along > 1, 5, Math.Abs(s.Along) <= 1)).ToArray()));
        Text("Peak camera speed (°/s) vs endpoint error (R) · Flick / Micro");
        body.AddChild(new CalibrationScatter(endpoints.Select(s => new CalibrationDot(s.Speed, Math.Sqrt(s.X * s.X + s.Y * s.Y),
            s.Task == "Flick")).ToArray()));
        var tr = report.Samples.Where(s => s.Task == "Tracking" && !s.Probe).ToArray();
        Text($"Pursuit · mean {MotorReport.Mean(tr, s => s.Speed):0.0}°/s · mean acceleration {MotorReport.Mean(tr, s => Math.Max(0, s.Acceleration)):0}°/s² · mean braking {MotorReport.Mean(tr, s => Math.Max(0, -s.Acceleration)):0}°/s²");
        var max = Math.Max(1, tr.Max(s => s.Speed));
        var bins = new double[20];
        foreach (var s in tr) bins[Math.Min(19, (int)(s.Speed / max * 20))] += s.Weight;
        Text($"Pursuit speed distribution · time (s) per bin from 0 to {max:0.#}°/s");
        body.AddChild(new CalibrationPlot(bins));
        Text("Direction · RMS errors by angle in radii · Flick (teal), Micro (amber), Tracking (white)");
        body.AddChild(new DirectionRadar(report));
    }
}

internal sealed record CalibrationDot(double X, double Y, bool Primary, double Size = 4, bool Neutral = false);

internal sealed partial class CalibrationScatter : Control
{
    readonly CalibrationDot[] dots;
    internal CalibrationScatter(CalibrationDot[] points)
    {
        dots = points;
        CustomMinimumSize = new Vector2(0, 200);
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += QueueRedraw;
    }
    public override void _Draw()
    {
        if (dots.Length == 0 || Size.X < 150) return;
        double left = dots.Min(d => d.X), right = dots.Max(d => d.X);
        double top = dots.Max(d => d.Y), bottom = Math.Min(0, dots.Min(d => d.Y));
        if (right == left) { left -= .01; right += .01; }
        if (top == bottom) top += .01;
        float X(double v) => 70 + (float)((v - left) / (right - left)) * (Size.X - 112);
        float Y(double v) => 17 + (float)((top - v) / (top - bottom)) * (Size.Y - 52);
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("10222f"));
        for (int i = 0; i < 5; i++)
        {
            double y = bottom + (top - bottom) * i / 4, x = left + (right - left) * i / 4;
            DrawLine(new(66, Y(y)), new(Size.X - 32, Y(y)), new Color("324653"));
            DrawString(ThemeDB.FallbackFont, new(4, Y(y) + 4), y.ToString("0.###"), HorizontalAlignment.Left, 58, 12);
            DrawString(ThemeDB.FallbackFont, new(X(x) - 32, Size.Y - 4), x.ToString("0.###"), HorizontalAlignment.Center, 64, 12);
        }
        foreach (var d in dots) DrawCircle(new(X(d.X), Y(d.Y)), (float)d.Size, d.Neutral ? Colors.White : d.Primary ? UiTheme.Teal : UiTheme.Warn);
    }
}

internal sealed partial class DirectionRadar : Control
{
    readonly double[][] values;
    internal DirectionRadar(MotorReport report)
    {
        CustomMinimumSize = new Vector2(0, 280);
        values = new[] { "Flick", "Micro", "Tracking" }.Select(task => Enumerable.Range(0, 8).Select(i =>
            Math.Sqrt(MotorReport.Mean(report.Samples.Where(s => s.Task == task && s.Direction == i && !s.Probe),
                s => s.X * s.X + s.Y * s.Y))).ToArray()).ToArray();
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += QueueRedraw;
    }
    public override void _Draw()
    {
        if (Size.X < 220) return;
        double max = Math.Max(1, values.Max(v => v.Max()));
        var c = Size / 2;
        float r = Math.Min(100, c.X - 75);
        Vector2 At(int i, float scale) => c + Vector2.FromAngle(-Mathf.Pi / 4 * i) * scale;
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("10222f"));
        DrawString(ThemeDB.FallbackFont, new(6, 16), $"Max {max:0.00} R");
        for (int i = 0; i < 8; i++)
        {
            DrawLine(c, At(i, r), new Color("324653"));
            DrawLine(At(i, r), At(i + 1, r), new Color("324653"));
            DrawString(ThemeDB.FallbackFont, At(i, r + 26) + new Vector2(-42, 4), MotorReport.Directions[i], HorizontalAlignment.Center, 84, 12);
        }
        var palette = new[] { UiTheme.Teal, UiTheme.Warn, Colors.White };
        for (int j = 0; j < 3; j++)
            DrawPolyline(Enumerable.Range(0, 9).Select(i => At(i, r * (float)(values[j][i % 8] / max))).ToArray(), palette[j], 2, true);
    }
}
