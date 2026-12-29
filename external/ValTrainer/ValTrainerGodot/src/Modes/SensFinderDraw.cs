using Godot;
using ValTrainer.Core;
using ValTrainer.UI;

namespace ValTrainer.Modes;

/// <summary>Sens Finder HUD overlay: intro, "SETTING A/B" rest screens, progress, and the end-of-test result chart.</summary>
public sealed partial class SensFinderMode
{
    static readonly Color ColA = UiTheme.Teal, ColB = UiTheme.Warn;
    static float RealNow => Time.GetTicksMsec() / 1000f;

    public override void Draw2D(CanvasItem c, Vector2 size)
    {
        if (cfg == null) return;
        float k = UiTheme.S(size);
        switch (phase)
        {
            case Ph.Intro: DrawSetup(c, size, k); break;
            case Ph.CompareSetup: DrawCompareSetup(c, size, k); break;
            case Ph.Rest: DrawRest(c, size, k); break;
            case Ph.Summary: if (compareMode) DrawCompareSummary(c, size, k); else DrawSummary(c, size, k); break;
        }
        if (phase is Ph.Rest or Ph.Flick or Ph.TrackReady or Ph.Track) DrawProgress(c, size, k);
    }

    static void Dim(CanvasItem c, Vector2 size, float a) => c.DrawRect(new Rect2(Vector2.Zero, size), new Color(0.03f, 0.05f, 0.08f, a));

    void DrawProgress(CanvasItem c, Vector2 size, float k)
    {
        int total = compareMode && stage != null ? stage.Order.Length : (cfg.Steps + 1) * cfg.BlocksPerStage;
        float f = Mathf.Clamp(doneBlocks / (float)total, 0, 1);
        float h = 5 * k;
        c.DrawRect(new Rect2(0, size.Y - h, size.X, h), new Color(0, 0, 0, 0.45f));
        c.DrawRect(new Rect2(0, size.Y - h, size.X * f, h), UiTheme.Accent);
    }

    void DrawRest(CanvasItem c, Vector2 size, float k)
    {
        Dim(c, size, 0.6f);
        var st = stage!;
        char label = block!.Label;
        var col = label == 'A' ? ColA : ColB;
        float cx = size.X / 2, cy = size.Y * 0.42f;
        Gfx.TextC(c, UiTheme.HudWide, "NEXT ROUND", cx, cy - 150 * k, UiTheme.Fs(18, k), UiTheme.Dim);
        Gfx.TextC(c, UiTheme.Display, L.F($"SETTING {label}"), cx, cy + 40 * k, UiTheme.Fs(150, k), col);
        string sub = st.Compare ? L.F($"COMPARISON · ROUND {blockIdx + 1} / {st.Order.Length}")
            : st.Confirm ? L.F($"FINAL CHECK · ROUND {blockIdx + 1} / {st.Order.Length}")
            : L.F($"STEP {st.Step + 1} / {cfg.Steps} · ROUND {blockIdx + 1} / {st.Order.Length}");
        Gfx.TextC(c, UiTheme.HudWide, sub, cx, cy + 100 * k, UiTheme.Fs(18, k), UiTheme.Text);
        string what = cfg.Micro ? L.F($"{cfg.FlicksPerBlock} flicks, {cfg.MicroPerBlock} micro-adjustments, then {cfg.TrackSec:0} s tracking")
            : L.F($"{cfg.FlicksPerBlock} flicks, then {cfg.TrackSec:0} s tracking");
        Gfx.TextC(c, UiTheme.Body, L.F($"{what}. Move your mouse to get a feel for it."), cx, cy + 140 * k, UiTheme.Fs(19, k), UiTheme.Dim);
        float left = Mathf.Max(0, cfg.RestSec - phaseT);
        float bw = 360 * k, by = cy + 178 * k;
        c.DrawRect(new Rect2(cx - bw / 2, by, bw, 4 * k), new Color(1, 1, 1, 0.12f));
        c.DrawRect(new Rect2(cx - bw / 2, by, bw * (cfg.RestSec > 0 ? left / cfg.RestSec : 0), 4 * k), col);
        Gfx.TextC(c, UiTheme.Hud, $"{Mathf.CeilToInt(left)}", cx, by + 44 * k, UiTheme.Fs(28, k), UiTheme.Text);
        if (Now < noticeUntil) Gfx.TextC(c, UiTheme.Body, notice, cx, by + 84 * k, UiTheme.Fs(18, k), UiTheme.Warn);
    }

    // =====================================================================================
    // Summary: the bisection funnel (L vs H per step on a log sens axis) + the recommendation
    // =====================================================================================

    void DrawSummary(CanvasItem c, Vector2 size, float k)
    {
        Dim(c, size, 0.9f);
        // between the HUD's top bar (≈ 90 px) and its health plate (bottom 104 px)
        float pw = Mathf.Min(size.X - 40 * k, 1500 * k), top = 100 * k, ph = Mathf.Max(400 * k, size.Y - 114 * k - top);
        var r = new Rect2(size.X / 2 - pw / 2, top, pw, ph);
        Gfx.Plate(c, r, 24 * k, new Color(0.06f, 0.1f, 0.14f, 0.97f), new Color(UiTheme.Text, 0.14f));
        c.DrawRect(new Rect2(r.Position, new Vector2(60 * k, 3 * k)), UiTheme.Accent);
        float x0 = r.Position.X + 44 * k, x1 = r.End.X - 44 * k, y = r.Position.Y;

        // header
        int hs = UiTheme.Fs(13, k);
        string tagText = aborted ? L.N("ABORTED") : L.N("SENS FINDER RESULT");
        var tag = new Rect2(x0, y + 30 * k, Gfx.TextW(UiTheme.HudWide, tagText, hs) + 18 * k, 22 * k);
        c.DrawRect(tag, aborted ? UiTheme.Warn : UiTheme.Accent);
        Gfx.Text(c, UiTheme.HudWide, tagText, tag.Position.X + 9 * k, Gfx.Mid(tag.GetCenter().Y, hs), hs, aborted ? Colors.Black : UiTheme.Text);
        if (range.Strict) Gfx.TextR(c, UiTheme.Body, RangeLine(), x1, Gfx.Mid(tag.GetCenter().Y, UiTheme.Fs(16, k)), UiTheme.Fs(16, k), UiTheme.Dim);
        string title = aborted
            ? L.F($"PROVISIONAL BEST CANDIDATE: {BestObservedSens:0.000}")
            : L.F($"BEST OBSERVED CANDIDATE: {BestObservedSens:0.000}");
        Gfx.TextFit(c, UiTheme.Display, title, x0, y + 100 * k, UiTheme.Fs(46, k), UiTheme.Text, x1 - x0);
        Gfx.TextFit(c, UiTheme.Body, PerformanceBandDetailText(), x0, y + 137 * k,
            UiTheme.Fs(16, k), UiTheme.Good, x1 - x0);
        c.DrawRect(new Rect2(x0, y + 158 * k, x1 - x0, 1), new Color(UiTheme.Text, 0.1f));

        // columns
        float split = x0 + (x1 - x0) * 0.62f;
        var chart = new Rect2(x0, y + 178 * k, split - x0 - 30 * k, ph - 178 * k - 140 * k);
        DrawFunnel(c, chart, k);
        DrawNumbers(c, new Rect2(split + 10 * k, y + 178 * k, x1 - split - 10 * k, chart.Size.Y), k);

        // notes
        float ny = r.End.Y - 100 * k;
        c.DrawRect(new Rect2(x0, ny - 22 * k, x1 - x0, 1), new Color(UiTheme.Text, 0.1f));
        int ns = UiTheme.Fs(18, k);
        string n1 = aborted ? abortWhy
            : L.N("VALORANT isn't changed automatically: set it yourself in VALORANT › Settings › General › Mouse › Sensitivity: Aim.");
        Gfx.TextFit(c, UiTheme.Body, n1, x0, ny, ns, aborted ? UiTheme.Warn : UiTheme.Text, x1 - x0);
        string n2 = atLimit
            ? L.F($"Every step pointed {L.T(lastDir < 0 ? "lower" : "higher")}: your best may be beyond one run's reach (±50%). Use this for a few days, then run the finder again.")
            : L.N("Run the Sens Finder again on another day. If both runs agree within 10%, use the average of the two.");
        Gfx.TextFit(c, UiTheme.Body, n2, x0, ny + 30 * k, ns, atLimit ? UiTheme.Warn : UiTheme.Dim, x1 - x0);
        if (phaseT > 3f)
        {
            float a = 0.55f + 0.45f * Mathf.Sin(RealNow * 4f);
            Gfx.TextC(c, UiTheme.HudWide, "CLICK TO CONTINUE", r.GetCenter().X, r.End.Y - 26 * k, UiTheme.Fs(18, k), new Color(UiTheme.Accent, a));
        }
    }

    /// <summary>"Wrist aimer · 40 cm pad: searched 20–40 cm/360" (only shown when a style or pad was picked).</summary>
    string RangeLine() => range.PadCm > 0
        ? L.F($"{L.T(SfRange.AimerName(range.Style))} · {range.PadCm} cm pad: searched {range.Lo:0}–{range.Hi:0} cm/360")
        : L.F($"{L.T(SfRange.AimerName(range.Style))}: searched {range.Lo:0}–{range.Hi:0} cm/360");

    void DrawNumbers(CanvasItem c, Rect2 r, float k)
    {
        float x = r.Position.X, y = r.Position.Y + 10 * k, w = r.Size.X;
        int ls = UiTheme.Fs(12, k), vs = UiTheme.Fs(32, k), ss = UiTheme.Fs(14, k);
        int rows = cfg.Micro ? 6 : 5;
        float step = Mathf.Min(92 * k, (r.Size.Y - (cfg.Micro ? 30 : 10) * k) / rows);
        void Row(string label, string value, string sub, Color vc)
        {
            Gfx.Text(c, UiTheme.HudWide, label, x, y + 12 * k, ls, UiTheme.Dim);
            Gfx.TextFit(c, UiTheme.Display, value, x, y + 48 * k, vs, vc, w);
            var subs = sub.Split('\n');
            for (int i = 0; i < subs.Length; i++)
                Gfx.TextFit(c, UiTheme.Body, subs[i], x, y + (70 + 18 * i) * k, ss, UiTheme.Dim, w);
            y += step;
        }

        var best = performanceProfile?.Candidates.FirstOrDefault(v => Mathf.Abs(v.Sensitivity - BestObservedSens) < 0.0005f);
        string bestDetail = best == null
            ? L.N("block-level performance data unavailable")
            : L.F($"mean {best.MeanScore:+0.00;-0.00} ± {best.StandardError:0.00} · {best.BlockCount} blocks");
        Row("TOP OBSERVED CANDIDATE", BestObservedSens.ToString("0.000", Inv), bestDetail,
            aborted ? UiTheme.Warn : UiTheme.Good);
        Row("NEAR-BEST TESTED RANGE", PerformanceRangeText(),
            L.F($"all tested: {TestedValuesText()} · near-best: {CompetitiveValuesText()}"), UiTheme.Good);
        Row("SEARCH CENTRE · EDPI · CM/360",
            L.F($"{rec:0.000} · {rec * dpi:0} · {Cm(rec):0.0} cm"),
            L.F($"starting {current:0.000} · {current * dpi:0} eDPI · {Cm(current):0.0} cm/360 · {dpi} DPI"), UiTheme.Text);
        Row("SEARCH CENTRE CHANGE", $"{ChangePct:+0.0;-0.0}%",
            KeepSens ? L.N("within 2% of the starting sens") : ChangePct < 0 ? L.N("search moved lower") : L.N("search moved higher"),
            KeepSens ? UiTheme.Good : UiTheme.Text);
        var cc = confidence == "High" ? UiTheme.Good : confidence == "Medium" ? UiTheme.Warn : UiTheme.Accent;
        Row("SEARCH CONFIDENCE", L.Upper(L.C("confidence", confidence)), confidenceWhyUi, cc);
        if (cfg.Micro) MicroRow(Row);
    }

    string PerformanceBandDetailText()
    {
        if (performanceProfile is not { Available: true } p)
            return L.N("The block-level candidate profile is unavailable; the search centre is shown for reference.");
        if (!p.HasCompetitiveRange)
            return L.F($"One tested candidate is within one standard error: {BestObservedSens:0.000}. This is not a precision mandate.");
        float cmA = Cm(p.RangeMinSensitivity), cmB = Cm(p.RangeMaxSensitivity);
        return L.F($"NEAR-BEST TESTED BAND · {p.RangeMinSensitivity:0.000}–{p.RangeMaxSensitivity:0.000} sens · {Math.Min(cmA, cmB):0.0}–{Math.Max(cmA, cmB):0.0} cm/360 · {p.CompetitiveCandidates.Count} candidates");
    }

    /// <summary>"MICRO VS FLICKS": the sens each one preferred on its own, with the micro-adjustment numbers behind it.</summary>
    void MicroRow(Action<string, string, string, Color> row)
    {
        string F(float s) => s.ToString("0.000", Inv);
        bool same = microBest != null && flickBest != null && Mathf.Abs(BestSens(microBest) - BestSens(flickBest)) < 0.0005f;
        string value = microBest == null && flickBest == null ? L.N("NO CLEAR SPLIT")
            : same ? L.F($"BOTH BEST AT {F(BestSens(microBest))}")
            : L.F($"MICRO {(microBest != null ? F(BestSens(microBest)) : "—")} · FLICKS {(flickBest != null ? F(BestSens(flickBest)) : "—")}");
        string sub;
        if (microBest is { } mb)
        {
            var a = SfStats.MicroStats(mb.Stage, mb.Cond);
            var b = SfStats.MicroStats(mb.Stage, 1 - mb.Cond);
            sub = L.F($"micro {F(mb.Stage.Sens[mb.Cond])} vs {F(mb.Stage.Sens[1 - mb.Cond])}: settle {a.SettleMs:0} vs {b.SettleMs:0} ms · overshoot {a.OverPct:0} vs {b.OverPct:0}%") + "\n"
                + L.F($"click error {a.ErrR:0.00} vs {b.ErrR:0.00} head radii · hits {a.HitPct:0} vs {b.HitPct:0}%");
        }
        else sub = microBest == null && flickBest == null ? L.N("flicks and micro-adjustments were close at every step")
            : L.N("micro-adjustments were close at every step");
        row(L.N("MICRO-ADJUSTMENTS VS FLICKS"), value, sub, same ? UiTheme.Good : UiTheme.Text);
    }

    void DrawFunnel(CanvasItem c, Rect2 r, float k)
    {
        var rows = stages.Where(s => s.Result != null).ToList();
        int ls = UiTheme.Fs(12, k), ts = UiTheme.Fs(15, k);
        Gfx.Text(c, UiTheme.HudWide, "WHAT WON EACH STEP (HIGHER SENS →)", r.Position.X, r.Position.Y + 12 * k, ls, UiTheme.Dim);
        if (rows.Count == 0) return;

        // log-sens axis over everything tested
        var all = rows.SelectMany(s => s.Sens).Append(current).Append(rec).Append(BestObservedSens).ToList();
        float lo = Mathf.Log(all.Min()) - 0.08f, hi = Mathf.Log(all.Max()) + 0.08f;
        float labelW = 120 * k, verdictW = (rows.Any(s => s.Result!.HasMicro) ? 230 : 170) * k; // room for "flicks · micro · tracking"
        float ax0 = r.Position.X + labelW, ax1 = r.End.X - verdictW;
        float X(float sens) => ax0 + (Mathf.Log(sens) - lo) / (hi - lo) * (ax1 - ax0);
        float top = r.Position.Y + 56 * k;
        float rowH = Mathf.Min(78 * k, (r.End.Y - 60 * k - top) / Math.Max(1, rows.Count));
        float bottom = top + rowH * rows.Count;

        // Shade the empirically competitive tested band; it is discrete, not an interpolated confidence interval.
        if (performanceProfile is { Available: true, HasCompetitiveRange: true } band)
        {
            float bx0 = X(band.RangeMinSensitivity), bx1 = X(band.RangeMaxSensitivity);
            c.DrawRect(new Rect2(Mathf.Min(bx0, bx1), top - 8 * k,
                Math.Max(1, Mathf.Abs(bx1 - bx0)), bottom - top + 16 * k), new Color(UiTheme.Good, 0.08f));
            c.DrawLine(new Vector2(bx0, top - 8 * k), new Vector2(bx0, bottom + 8 * k),
                new Color(UiTheme.Good, 0.55f), Mathf.Max(1, 1.5f * k));
            c.DrawLine(new Vector2(bx1, top - 8 * k), new Vector2(bx1, bottom + 8 * k),
                new Color(UiTheme.Good, 0.55f), Mathf.Max(1, 1.5f * k));
        }

        // Reference lines: current, search centre and top observed candidate.
        float xs = X(current), xr = X(rec), xBest = X(BestObservedSens);
        for (float yy = top - 6 * k; yy < bottom + 12 * k; yy += 12 * k)
            c.DrawLine(new Vector2(xs, yy), new Vector2(xs, Mathf.Min(bottom + 12 * k, yy + 6 * k)), new Color(UiTheme.Text, 0.35f), Mathf.Max(1, 1.5f * k));
        c.DrawLine(new Vector2(xr, top - 6 * k), new Vector2(xr, bottom + 12 * k), new Color(UiTheme.Accent, 0.9f), Mathf.Max(1, 2.5f * k));
        c.DrawLine(new Vector2(xBest, top - 6 * k), new Vector2(xBest, bottom + 12 * k), new Color(UiTheme.Good, 0.9f), Mathf.Max(1, 2.0f * k));

        for (int i = 0; i < rows.Count; i++)
        {
            var s = rows[i];
            float cy = top + rowH * (i + 0.5f);
            if (i % 2 == 0) c.DrawRect(new Rect2(r.Position.X, cy - rowH / 2, r.Size.X, rowH), new Color(1, 1, 1, 0.025f));
            string name = s.Confirm ? L.N("CHECK") : L.F($"STEP {s.Step + 1} ±{(s.HalfWidth - 1) * 100:0}%");
            Gfx.Text(c, UiTheme.HudWide, name, r.Position.X + 8 * k, Gfx.Mid(cy, ls), ls, UiTheme.Text);
            float xa = X(s.Sens[0]), xb = X(s.Sens[1]);
            c.DrawLine(new Vector2(Mathf.Min(xa, xb), cy), new Vector2(Mathf.Max(xa, xb), cy), new Color(UiTheme.Text, 0.25f), Mathf.Max(1, 2 * k));
            float t = (float)s.Result!.T;
            int win = s.Confirm ? (t >= -0.5f ? 0 : 1) : s.Winner;
            if (!s.Confirm)
            {
                // centre tick and the move to the new centre
                float xc = X(s.Centre), xn = X(s.NewCentre);
                c.DrawLine(new Vector2(xc, cy - 9 * k), new Vector2(xc, cy + 9 * k), new Color(UiTheme.Text, 0.6f), Mathf.Max(1, 1.5f * k));
                if (Mathf.Abs(xn - xc) > 2)
                {
                    c.DrawLine(new Vector2(xc, cy + 14 * k), new Vector2(xn, cy + 14 * k), UiTheme.Accent, Mathf.Max(1, 2 * k));
                    float d = Mathf.Sign(xn - xc);
                    c.DrawLine(new Vector2(xn, cy + 14 * k), new Vector2(xn - d * 6 * k, cy + 10 * k), UiTheme.Accent, Mathf.Max(1, 2 * k));
                    c.DrawLine(new Vector2(xn, cy + 14 * k), new Vector2(xn - d * 6 * k, cy + 18 * k), UiTheme.Accent, Mathf.Max(1, 2 * k));
                }
            }
            for (int cnd = 0; cnd < 2; cnd++)
            {
                var p = new Vector2(cnd == 0 ? xa : xb, cy);
                bool w = win == cnd;
                if (w) { c.DrawCircle(p, 9 * k, UiTheme.Good); c.DrawArc(p, 9 * k, 0, Mathf.Tau, 24, new Color(1, 1, 1, 0.8f), Mathf.Max(1, 1.5f * k), true); }
                else c.DrawArc(p, 6.5f * k, 0, Mathf.Tau, 24, win < 0 ? UiTheme.Warn : UiTheme.Faint, Mathf.Max(1, 2 * k), true);
                string lbl = s.Confirm ? (cnd == 0 ? L.N("new") : L.N("current")) : s.Sens[cnd].ToString("0.00", Inv);
                Gfx.TextC(c, UiTheme.Body, lbl, p.X, cy - 13 * k, UiTheme.Fs(13, k), w ? UiTheme.Text : UiTheme.Dim);
            }
            string verdict = s.Confirm ? (win == 0 ? L.F($"NEW HOLDS {t:+0.0;-0.0}σ") : L.F($"SPLIT {t:+0.0;-0.0}σ"))
                : win == 0 ? L.F($"LOWER {t:+0.0;-0.0}σ") : win == 1 ? L.F($"HIGHER {t:+0.0;-0.0}σ") : L.F($"TIE {t:+0.0;-0.0}σ");
            var vc = win < 0 || (s.Confirm && win == 1) ? UiTheme.Warn : UiTheme.Good;
            Gfx.TextR(c, UiTheme.HudWide, verdict, r.End.X - 8 * k, Gfx.Mid(cy - 8 * k, ts), ts, vc);
            var res = s.Result;
            string parts = res.HasMicro ? L.F($"flicks {res.DFlick:+0.00;-0.00} · micro {res.DMicro:+0.00;-0.00} · tracking {res.DTrack:+0.00;-0.00}")
                : L.F($"flicks {res.DFlick:+0.00;-0.00} · tracking {res.DTrack:+0.00;-0.00}");
            Gfx.TextR(c, UiTheme.Body, parts, r.End.X - 8 * k, Gfx.Mid(cy + 12 * k, UiTheme.Fs(12, k)),
                UiTheme.Fs(12, k), UiTheme.Faint);
        }

        // axis: Valorant sens ticks (cm/360 below)
        float ay = bottom + 12 * k;
        c.DrawLine(new Vector2(ax0, ay), new Vector2(ax1, ay), new Color(UiTheme.Text, 0.3f), 1);
        for (int i = 0; i <= 4; i++)
        {
            float s = Mathf.Exp(lo + (hi - lo) * (0.1f + 0.8f * i / 4f));
            float xx = X(s);
            c.DrawLine(new Vector2(xx, ay), new Vector2(xx, ay + 5 * k), new Color(UiTheme.Text, 0.3f), 1);
            Gfx.TextC(c, UiTheme.Body, s.ToString("0.000", Inv), xx, ay + 22 * k, UiTheme.Fs(13, k), UiTheme.Dim);
            Gfx.TextC(c, UiTheme.Body, L.F($"{Cm(s):0} cm"), xx, ay + 40 * k, UiTheme.Fs(12, k), UiTheme.Faint);
        }
        Gfx.TextC(c, UiTheme.HudWide, "CURRENT", xs, top - 14 * k, UiTheme.Fs(11, k), UiTheme.Dim);
        Gfx.TextC(c, UiTheme.HudWide, "SEARCH CENTRE", xr,
            Mathf.Abs(xr - xs) < 90 * k ? top - 28 * k : top - 14 * k, UiTheme.Fs(10, k), UiTheme.Accent);
        Gfx.TextC(c, UiTheme.HudWide, "TOP OBSERVED", xBest,
            Mathf.Abs(xBest - xr) < 90 * k ? top - 40 * k : top - 14 * k, UiTheme.Fs(10, k), UiTheme.Good);
    }
}
