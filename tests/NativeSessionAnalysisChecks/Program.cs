using ValTrainer.Analysis;

int failures = 0;
void Check(string name, bool pass)
{
    Console.WriteLine($"[native-analysis-check] {(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures++;
}

var constant = Enumerable.Range(0, 50)
    .Select(i => new NativeResponseObservation(100.0 * Math.Pow(1.06, i), 1.0))
    .ToArray();
var constantResult = NativeSessionAnalysisMath.FitResponse(constant);
Check("constant response model is sufficient and selected",
    constantResult.Sufficient && constantResult.PreferredModel == "constant");

var smooth = Enumerable.Range(0, 50)
    .Select(i =>
    {
        double speed = 80.0 * Math.Pow(1.075, i);
        double gain = 0.85 + 0.025 * Math.Log(speed);
        return new NativeResponseObservation(speed, gain);
    })
    .ToArray();
var smoothResult = NativeSessionAnalysisMath.FitResponse(smooth);
Check("smooth log-speed trend is detected when supported",
    smoothResult.Sufficient && smoothResult.PreferredModel == "smooth_log_speed_trend");

var lowCoverage = Enumerable.Range(0, 8)
    .Select(i => new NativeResponseObservation(100 + i, 1.0))
    .ToArray();
Check("insufficient coverage is not promoted to a model",
    !NativeSessionAnalysisMath.FitResponse(lowCoverage).Sufficient);

double? correlation = NativeSessionAnalysisMath.Pearson(
    new double[] { 1, 2, 3, 4, 5 }, new double[] { 2, 4, 6, 8, 10 });
Check("Pearson correlation handles aligned streams", correlation is > 0.999 and <= 1.0);

Check("camera zoom sensitivity follows multiplier / zoom",
    Math.Abs(NativeSessionAnalysisMath.ExpectedDegreesPerCount(2, 1, 2) - 0.07) < 1e-9);
Check("yaw angle wrap handles crossing +180 degrees",
    Math.Abs(NativeSessionAnalysisMath.WrapDegrees(181) + 179) < 1e-9);

Console.WriteLine($"[native-analysis-check] {failures} failure(s)");
return failures;
