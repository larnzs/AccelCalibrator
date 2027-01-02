using Godot;
using ValTrainer.Analysis;
using ValTrainer.Core;
using ValTrainer.Game;

namespace ValTrainer.Modes;

internal sealed record MotorSample(string Task, int Direction, double X, double Y, double Along,
    double Cross, double Seconds, bool Hit, double Reaction, int Corrections, double Speed,
    double Weight, double AimX, double AimY, double TargetX, double TargetY, double Jitter,
    double Acceleration, bool Probe);

internal sealed record MotorReport(double[] Loss, MotorSample[] Samples, string Source,
    RawAccelOriginalInputSpeedDistribution? Original, RawAccelOriginalInputTaskSummary[] Exposure)
{
    internal static readonly string[] Directions = { "Right", "Up-right", "Up", "Up-left", "Left", "Down-left", "Down", "Down-right" };
    public RawAccelSyncProfile? Curve { get; init; }
    public static double Mean(IEnumerable<MotorSample> rows, Func<MotorSample, double> value)
    {
        double total = 0, weight = 0;
        foreach (var s in rows) { total += s.Weight * value(s); weight += s.Weight; }
        return total / Math.Max(weight, 1e-10);
    }

    public static double Rms(IEnumerable<MotorSample> rows, Func<MotorSample, double> value) =>
        Math.Sqrt(Mean(rows, s => Math.Pow(value(s), 2)));

    public static MotorReport Analyze(List<MotorSample> samples, RawAccelOriginalInputSummary? raw)
    {
        var core = samples.Where(s => !s.Probe).ToArray();
        double Click(string task) => Mean(core.Where(s => s.Task == task), s =>
            .48 * (s.Hit ? 0 : 1) + .27 * Math.Min(1, Math.Sqrt(s.X * s.X + s.Y * s.Y) / 3) +
            .18 * Math.Min(1, s.Seconds / 1.6) + .07 * Math.Min(1, s.Corrections / 4d));
        var tracking = core.Where(s => s.Task == "Tracking").ToArray();
        if (core.Count(s => s.Task == "Flick") < 8 || core.Count(s => s.Task == "Micro") < 8 ||
            core.Any(s => !double.IsFinite(s.X + s.Y + s.Speed + s.Weight + s.Acceleration)) ||
            tracking.Sum(s => s.Weight) < 9 || tracking.Length < 180 ||
            tracking.Max(s => s.Speed) < 1 || core.Count(s => s.Task != "Tracking" && s.Reaction >= 0) < 12)
            throw new InvalidDataException("Insufficient movement or tracking coverage. Repeat this block.");
        double error = Math.Sqrt(Mean(tracking, s => s.X * s.X + s.Y * s.Y));
        double trackingLoss = .85 * error / (1 + error) + .15 * Mean(tracking, s => Math.Min(1, s.Jitter / 40));
        bool consent = raw is { ConsentGranted: true, ConsentRevoked: false, TrustedPackets: > 0, DistinctDevices: 1 };
        return new(new[] { Click("Flick"), Click("Micro"), trackingLoss }, samples.ToArray(),
            raw == null ? "Unavailable" : $"{raw.Status} · trusted {raw.TrustedPackets} / {raw.CandidatePackets} · {raw.TimingConfidence}",
            consent && raw!.Speed.Available ? raw.Speed : null,
            consent ? raw!.Devices.SelectMany(d => d.Tasks).Where(t => t.Speed.Available).ToArray()
                : Array.Empty<RawAccelOriginalInputTaskSummary>());
    }

    public string Priority() => new[] { "Flick", "Micro", "Tracking" }[Array.IndexOf(Loss, Loss.Max())];

    public IEnumerable<string> Findings()
    {
        foreach (var group in Samples.Where(s => s.Task != "Tracking" && !s.Probe).GroupBy(s => s.Task))
        {
            var n = group.Count();
            int over = group.Count(s => s.Along > 1), under = group.Count(s => s.Along < -1);
            yield return $"{group.Key} · {group.Count(s => s.Hit)}/{n} hits · long {over} · short {under} · corrections {group.Average(s => s.Corrections):0.0} · onset {group.Where(s => s.Reaction >= 0).Select(s => (double?)s.Reaction * 1000).Average():0} ms";
            if (Math.Max(over, under) >= n * .2 && over != under)
                yield return $"{group.Key} · {(over > under ? "Overshoot" : "Underreach")} hypothesis. Compare {(group.Key == "Micro" ? "low-speed response and sensitivity" : Curve?.IsJump==true ? "Jump Input and Output, one at a time" : "Sync Speed and stopping control")} on matched targets.";
            if (group.Average(s => s.Corrections) > 2) yield return "Frequent corrections. Inspect stopping and low-speed stability.";
        }
        var tr = Samples.Where(s => s.Task == "Tracking" && !s.Probe).ToArray();
        double bias = Mean(tr, s => s.Along);
        yield return $"Pursuit · signed error {bias:+0.00;-0.00;0} R · cross-axis RMS {Rms(tr, s => s.Cross):0.00} R · velocity residual {Mean(tr, s => s.Jitter):0.0}°/s";
        if (Math.Abs(bias) > .4) yield return bias < 0 ? "Trailing the target. Check delay and smoothing." : "Leading the target. Check reversals and speed gain.";
        foreach (var task in Samples.Where(s => !s.Probe).GroupBy(s => s.Task))
        {
            double x = Rms(task, s => s.X), y = Rms(task, s => s.Y);
            yield return $"{task.Key} · X {x:0.00} R / Y {y:0.00} R" +
                (Math.Max(x, y) > 1.4 * Math.Min(x, y) + .1 ? $" · inspect {(x > y ? "horizontal" : "vertical")} response before adjusting." : "");
        }
    }
}

internal sealed class IntelligentCalibrationMode : TrainingMode
{
    readonly CalibrationStudy study;
    readonly CalibrationStep step;
    readonly RawAccelTrial file;
    internal IntelligentCalibrationMode(CalibrationStudy study, CalibrationStep step, RawAccelTrial file)
    {
        this.study = study; this.step = step; this.file = file;
    }
    public override string Key => study.Jump ? "jump_sens_finder" : "intelligent_calibration";
    public override string Name => study.Jump ? "Jump Sens Finder" : "Intelligent Calibration V4";
    public override string Description => "Confirm the active profile with P. Return to the centre between clicks. Follow moving targets without firing.";
    public override bool Timed => false;
    public override bool ShowScore => false;
    public override bool UsesStandardRunHistory => false;
    public override bool SkinFxAllowed => false;
    public override bool Done => done;
    internal string? Error { get; private set; }
    internal MotorReport? Report { get; private set; }
    internal string InputTask => current?.Task ?? "Preparation";
    internal sealed record Trial(string Task, int Direction, float Distance, int Pattern, bool Probe);
    readonly List<MotorSample> samples = new();
    readonly Queue<Trial> plan = new();
    Target target = null!;
    Trial? current;
    bool started, done, tracking;
    int index, total, changes, trackingFrames;
    float start, anchor, onset, speed, stable, lastCheck, lastSigned, lastVelocity, travel;
    Vector2 previous, centre, direction, previousAim, previousTarget;
    const float Radius = .14f;
    const float Depth = 18f;
    public override AimFocus? Focus => target == null ? null : new AimFocus(index, target.GlobalPosition, target.Radius);
    public override string? Prompt => !started ? "Verify active profile · P to warm up" :
        current == null ? "Aim at centre · hold without clicking" :
        tracking ? "TRACK · no shooting" : current.Pattern == -1 ? "WARM UP · click" : "CLICK";
    public override IEnumerable<string> HudLines()
    {
        yield return $"{(study.Jump?"JUMP":"V4")} · {step.Stage} · {index}/{total} · {InputTask}";
        yield return "F9 · optional original input   /   I · discard block";
    }

    internal static Trial[] Design(bool advanced, int seed, string focus)
    {
        var random = new Random(seed);
        var list = new List<Trial>();
        foreach (string task in new[] { "Flick", "Micro" })
            for (int repeat = 0; repeat < (advanced ? 2 : 1); repeat++)
                foreach (int d in Enumerable.Range(0, 8).OrderBy(_ => random.Next()))
                    list.Add(new(task, d, task == "Micro" ? 1.65f : repeat == 0 ? 6 : 8, repeat == 1 ? 1 : 0, false));
        for (int k = 0; k < (advanced ? 8 : 4); k++)
            list.Add(new("Tracking", new[] { 0, 2, 1, 3 }[k % 4], 4, (seed + k) % 6, false));
        if (focus != "Balanced")
        {
            if (focus == "Tracking")
                foreach (int d in new[] { 0, 2 }) list.Add(new(focus, d, 4, 5, true));
            else
                foreach (int d in new[] { 0, 4, 2, 6 }) list.Add(new(focus, d, focus == "Micro" ? 1.2f : 8, 2, true));
        }
        return list.ToArray();
    }

    protected override void Setup()
    {
        var (x, y) = study.Controls(step.Values);
        G.TrialSens = x; G.View.VerticalRatio = y / x;
        target = G.SpawnTarget(Radius);
        target.Visible = false;
        plan.Enqueue(new("Flick", 0, 5, -1, true));
        plan.Enqueue(new("Micro", 4, 2, -1, true));
        foreach (var item in Design(study.Advanced, step.Seed, study.Focus)) plan.Enqueue(item);
        total = plan.Count;
    }

    void Place(Vector2 p) => target.Position = G.View.Eye + PlayerView.Dir(anchor + p.X, 8 + p.Y) * Depth;
    Vector2 Aim() => new(Mathf.Wrap(G.View.ViewYaw - anchor, -180f, 180f), G.View.ViewPitch - 8);
    void Centre()
    {
        current = null;
        if (plan.Count == 0)
        {
            try
            {
                if (!file.Unchanged() || study.Context != CalibrationStudy.SetupKey(file.FilePath))
                    throw new IOException("Setup changed. Block discarded.");
                var snapshot = System.Text.Encoding.UTF8.GetString(file.Snapshot()).TrimStart((char)0xfeff);
                Report = MotorReport.Analyze(samples, G.RawAccelOriginalInputSummary) with
                { Curve = RawAccelSyncProfile.ParseCatalog(snapshot).Single(p => p.Name == file.ProfileName) };
            }
            catch (Exception e) { Error = e.Message; }
            done = true;
            return;
        }
        stable = 0;
        target.Visible = true;
        target.SetRadius(Radius);
        Place(Vector2.Zero);
    }

    static float Wave(int pattern, float t) => pattern switch
    {
        0 => Mathf.Sin(2.6f * t),
        1 => 2 / Mathf.Pi * Mathf.Asin(Mathf.Sin(3.2f * t)),
        2 => Mathf.Sin(t * (1.5f + .65f * t)),
        3 => Mathf.Sin(t * (4.7f - .55f * t)),
        4 => .65f * Mathf.Sin(2 * t) + .35f * Mathf.Sin(5 * t),
        _ => .62f * Mathf.Sin(3.7f * t) + .38f * Mathf.Sin(6.7f * t)
    };

    internal void Confirm()
    {
        if (started || done) return;
        started = true;
        anchor = G.View.ViewYaw;
        Centre();
    }

    internal void Interrupt()
    {
        if (!started || done) return;
        Error = "Paused during capture. Resume to return, then repeat the round.";
        done = true;
    }

    public override void Update(float dt)
    {
        if (done) return;
        if (Input.IsKeyPressed(Godot.Key.I)) { Error = "Discarded. No observation added."; done = true; return; }
        if (!started)
        {
            if (!Input.IsKeyPressed(Godot.Key.P)) return;
            Confirm(); return;
        }
        if (Now - lastCheck > 1)
        {
            lastCheck = Now;
            try { if (!file.Unchanged()) throw new IOException("External file change. Repeat with matched settings."); }
            catch (Exception e) { Error = e.Message; done = true; return; }
        }
        if (dt <= 0) return;
        if (current == null)
        {
            stable = Aim().Length() < .32f ? stable + dt : 0;
            if (stable < .16f) return;
            current = plan.Dequeue(); index++;
            tracking = current.Task == "Tracking";
            target.SetRadius(current.Pattern == 2 && !tracking ? .095f : Radius);
            direction = Vector2.FromAngle(current.Direction * Mathf.Pi / 4);
            centre = direction * current.Distance;
            previousAim = Aim(); previousTarget = Vector2.Zero;
            start = Now; onset = -1; speed = 0; travel = 0; changes = 0; trackingFrames = 0;
            lastVelocity = 0; lastSigned = 0;
            target.SpawnTime = Now;
            Place(tracking ? Vector2.Zero : centre);
            return;
        }
        float t = Now - start;
        if (dt > .1f || G.View.Zoom > 1.001f)
        {
            Error = "Frame interruption or zoom. Repeat without ADS."; done = true; return;
        }
        Vector2 position = tracking ? centre * Wave(current.Pattern, t) :
            centre + (current.Pattern == 1 ? direction.Orthogonal() * Mathf.Sin(t * 4) * .65f : Vector2.Zero);
        Place(position);
        Vector2 aim = Aim(), move = aim - previousAim;
        float velocity = move.Length() / dt;
        travel += move.Length();
        if (onset < 0 && travel > .22f) onset = t;
        float signed = move.Dot(direction);
        if (Math.Abs(signed) > .025)
        {
            if (signed * lastSigned < 0) changes++;
            lastSigned = signed;
        }
        speed = Math.Max(speed, velocity);
        if (tracking && t >= .5f)
        {
            var axis = (position - previousTarget).Dot(direction) < 0 ? -direction : direction;
            int d = axis == direction ? current.Direction : current.Direction + 4;
            Capture(aim, position, axis, d, false, dt, velocity, ((move - (position - previousTarget)) / dt).Length(), (velocity - lastVelocity) / dt);
            trackingFrames++;
        }
        previous = position; previousAim = aim; previousTarget = position; lastVelocity = velocity;
        if (tracking && t >= 3.2f)
        {
            if (trackingFrames < 54) { Error = "Low tracking coverage. Retry."; done = true; }
            else Centre();
        }
        else if (!tracking && t >= 1.6f) EndClick(false);
    }

    void Capture(Vector2 aim, Vector2 pos, Vector2 axis, int d, bool hit, float weight, float velocity, float jitter, float accel)
    {
        var e = (aim - pos) / AimPlusMath.RadiusDeg(target.Radius, Depth);
        samples.Add(new(current!.Task, d, e.X, e.Y, e.Dot(axis), e.Dot(axis.Orthogonal()), Now - start, hit,
            onset, changes, velocity, weight, aim.X, aim.Y, pos.X, pos.Y, jitter, accel, current.Probe));
    }

    void EndClick(bool hit)
    {
        if (current!.Pattern != -1) Capture(Aim(), previous, direction, current.Direction, hit, 1, speed, 0, 0);
        Centre();
    }

    public override float OnBullet(Vector3 origin, Vector3 dir, bool accurate)
    {
        if (done || current == null || tracking || Now - start < .10f) return float.PositiveInfinity;
        Shots++;
        float distance = target.Ray(origin, dir);
        bool hit = float.IsFinite(distance) && distance < G.BulletWallDist;
        if (hit) Hits++;
        EndClick(hit);
        return hit ? distance : float.PositiveInfinity;
    }
}
