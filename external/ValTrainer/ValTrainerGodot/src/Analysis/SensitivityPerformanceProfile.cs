using System;

namespace ValTrainer.Analysis;

/// <summary>One tested block's normalized composite performance score for a sensitivity candidate.</summary>
public readonly record struct SensitivityBlockScore(float Sensitivity, double Score, int StageIndex);

public sealed class SensitivityCandidatePerformance
{
    public float Sensitivity { get; init; }
    public double MeanScore { get; init; }
    public double StandardError { get; init; }
    public int BlockCount { get; init; }
    public int StageCount { get; init; }
    public bool WithinOneStandardError { get; init; }
}

public sealed class SensitivityPerformanceProfile
{
    public bool Available { get; init; }
    public float BestSensitivity { get; init; }
    public float RangeMinSensitivity { get; init; }
    public float RangeMaxSensitivity { get; init; }
    public double BestMeanScore { get; init; }
    public double BestStandardError { get; init; }
    public double OneStandardErrorCutoff { get; init; }
    public int TotalBlocks { get; init; }
    public List<SensitivityCandidatePerformance> Candidates { get; init; } = new();
    public List<SensitivityCandidatePerformance> CompetitiveCandidates { get; init; } = new();
    public bool HasCompetitiveRange => CompetitiveCandidates.Count >= 2
        && RangeMaxSensitivity > RangeMinSensitivity + 0.0005f;
}

/// <summary>
/// Builds an empirical, discrete near-best band from per-block scores.
/// Candidates are not interpolated: only sensitivities actually tested are included.
/// The one-standard-error rule is descriptive, not a confidence interval or proof of a global optimum.
/// </summary>
public static class SensitivityPerformanceProfileBuilder
{
    public static SensitivityPerformanceProfile Build(IEnumerable<SensitivityBlockScore> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var valid = source
            .Where(x => float.IsFinite(x.Sensitivity) && x.Sensitivity > 0 && double.IsFinite(x.Score))
            .GroupBy(x => (int)Math.Round(x.Sensitivity * 1000.0, MidpointRounding.AwayFromZero))
            .Select(group =>
            {
                double[] scores = group.Select(x => x.Score).ToArray();
                double mean = scores.Average();
                double variance = 0;
                if (scores.Length > 1)
                {
                    foreach (double score in scores)
                        variance += (score - mean) * (score - mean);
                    variance /= scores.Length - 1;
                }

                return new SensitivityCandidatePerformance
                {
                    Sensitivity = group.Key / 1000f,
                    MeanScore = mean,
                    StandardError = scores.Length > 1 ? Math.Sqrt(variance / scores.Length) : 0,
                    BlockCount = scores.Length,
                    StageCount = group.Select(x => x.StageIndex).Where(x => x >= 0).Distinct().Count(),
                };
            })
            .OrderBy(x => x.Sensitivity)
            .ToList();

        if (valid.Count == 0)
            return new SensitivityPerformanceProfile();

        var best = valid
            .OrderByDescending(x => x.MeanScore)
            .ThenBy(x => x.StandardError)
            .ThenBy(x => x.Sensitivity)
            .First();

        // The conventional one-SE rule retains tested values whose mean is no more than
        // one standard error below the highest observed candidate mean.
        double cutoff = best.MeanScore - best.StandardError;
        var competitive = valid
            .Where(x => x.MeanScore >= cutoff)
            .Select(x => new SensitivityCandidatePerformance
            {
                Sensitivity = x.Sensitivity,
                MeanScore = x.MeanScore,
                StandardError = x.StandardError,
                BlockCount = x.BlockCount,
                StageCount = x.StageCount,
                WithinOneStandardError = true,
            })
            .ToList();

        var annotated = valid.Select(x => new SensitivityCandidatePerformance
        {
            Sensitivity = x.Sensitivity,
            MeanScore = x.MeanScore,
            StandardError = x.StandardError,
            BlockCount = x.BlockCount,
            StageCount = x.StageCount,
            WithinOneStandardError = x.MeanScore >= cutoff,
        }).ToList();

        return new SensitivityPerformanceProfile
        {
            Available = true,
            BestSensitivity = best.Sensitivity,
            RangeMinSensitivity = competitive.Min(x => x.Sensitivity),
            RangeMaxSensitivity = competitive.Max(x => x.Sensitivity),
            BestMeanScore = best.MeanScore,
            BestStandardError = best.StandardError,
            OneStandardErrorCutoff = cutoff,
            TotalBlocks = valid.Sum(x => x.BlockCount),
            Candidates = annotated,
            CompetitiveCandidates = competitive,
        };
    }
}
