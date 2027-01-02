using ValTrainer.Core;

namespace ValTrainer.Modes;

/// <summary>RawAccelOfficial/rawaccel 53a7213, common/accel-jump.hpp. No second application to live deltas.</summary>
internal static class JumpCalibration
{
    internal const string Input = "Jump Input";
    internal const string Output = "Jump Output";
    internal const string Minimum = "Min · sensitivity multiplier";
    internal static bool IsJump(RawAccelSettingsService.Profile profile) =>
        string.Equals(profile.Horizontal.Mode, "jump", StringComparison.OrdinalIgnoreCase) ||
        profile.CombinedInput == false && string.Equals(profile.Vertical.Mode, "jump", StringComparison.OrdinalIgnoreCase);

    internal static void Validate(RawAccelSettingsService.Axis axis, List<string> errors, List<string> warnings)
    {
        if (axis.JumpInput is not double threshold || !double.IsFinite(threshold) || threshold <= 0)
            errors.Add("Jump Input (Cap / Jump.x) must be a positive speed.");
        if (axis.JumpOutput is not double output || !double.IsFinite(output) || output <= 0)
            errors.Add("Jump Output (Cap / Jump.y) must be a positive multiplier.");
        if (axis.Smooth is not double smooth || !double.IsFinite(smooth) || smooth < 0 || smooth > 1)
            errors.Add("Jump Smooth must be between 0 and 1.");
        if (axis.JumpOutput == 1) warnings.Add("Output 1× is flat. Input and Smooth alone have no effect.");
        if (axis.JumpOutput < 1) warnings.Add("Output below 1× reduces sensitivity above the threshold.");
    }

    internal static RawAccelSyncCurveResponse Response(RawAccelSyncAxis axis, double speed, double range)
    {
        double threshold = axis.JumpInput, output = axis.JumpOutput;
        double sensitivity = axis.EvaluateMultiplier(speed, range);
        double width = axis.Smooth * threshold;
        double k = width < 1 ? 0 : Math.Tau / width;
        double activation = k == 0 ? (speed < threshold ? 0 : 1) : 1 / (1 + Math.Exp(k * (threshold - speed)));
        double span = (output - 1) * range;
        // At a discontinuity use the right-side slope and withhold elasticity.
        double gain = axis.Gain ? 1 + span * activation :
            sensitivity + speed * span * k * activation * (1 - activation);
        double progress = span == 0 ? 0 : Math.Clamp((sensitivity - 1) / span, 0, 1);
        double? elasticity = speed <= 0 || sensitivity <= 0 || k == 0 && speed == threshold ? null : gain / sensitivity;
        return new(speed, speed * sensitivity, sensitivity, gain, elasticity, progress);
    }

    internal static string Describe(RawAccelSyncAxis axis) =>
        $"Input {axis.JumpInput:0.####} · Output {axis.JumpOutput:0.####}× · Smooth {axis.Smooth:0.####} · " +
        (axis.Smooth * axis.JumpInput < 1 ? "sharp" : "sigmoid") + (axis.Gain ? " · Gain ON" : " · Gain OFF");

    internal static IEnumerable<string> Explain(RawAccelSyncProfile p)
    {
        foreach (bool vertical in new[] { false, true })
        {
            var axis = vertical ? p.Y : p.X;
            string label = vertical ? "Y" : "X";
            if (!axis.Enabled) { yield return label + " · NoAccel"; continue; }
            if (axis.Mode != "jump") continue;
            double low = p.OutputDpi / 1000 * (vertical ? p.YxOutputDpiRatio : 1);
            double high = low * (1 + (axis.JumpOutput - 1) * (vertical ? p.RangeY : p.RangeX));
            double threshold = axis.JumpInput / (vertical ? p.DomainY : p.DomainX);
            yield return $"{label} · {Describe(axis)} · nominal base {low:0.####}× → limit {high:0.####}× · axis threshold {threshold:0.####}";
            if (p.InputSpeedCap > 0 && p.InputSpeedCap < threshold)
                yield return $"{label} · Input speed cap prevents reaching the threshold on this axis.";
        }
    }

    internal static IReadOnlyList<RawAccelSyncDiagnosis> Diagnose(RawAccelSyncTaskMetrics metrics)
    {
        var results = new List<RawAccelSyncDiagnosis>();
        void Add(string issue, string cause, string test) => results.Add(new(issue, new[] { cause }, test, "Hypothesis · compare matched trials"));
        if (metrics.FlickOvershootRate >= .20)
            Add("Flick overshoot", "The high-speed response may be too strong or start too early.",
                "For Output above 1×, test higher Jump Input first, then lower Output in a separate comparison.");
        if (metrics.FlickUnderreachRate >= .20)
            Add("Flick underreach", "The upper plateau may be weak or unreachable.",
                "Check the cap and threshold exposure. With Output above 1× try lower Input, keeping Output fixed.");
        if (metrics.MedianMicroEndpointErrorRadii >= .55)
            Add("Micro precision", "Fine corrections may cross the activation band.",
                "Check low-speed errors and test Min separately from Jump Input.");
        if (metrics.TrackingNormalizedErrorRms >= .5)
            Add("Tracking instability", "Repeated threshold crossings can disrupt pursuit.",
                "Compare Smooth on matched reversals. Smooth × Input below 1 leaves the step sharp.");
        if (results.Count == 0)
            Add("No isolated Jump pattern", "No single parameter is implicated.", "Repeat the baseline before adopting a change.");
        return results;
    }
}
