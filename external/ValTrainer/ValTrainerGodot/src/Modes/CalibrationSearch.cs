namespace ValTrainer.Modes;

/// <summary>Offline search in normalized coordinates. Losses are minimized.</summary>
internal static class CalibrationSearch
{
    // Primitive polynomial coefficients and initial direction numbers for dimensions 2..6.
    static readonly (int A, int[] M)[] Seeds =
    {
        (0, new[]{1}), (1, new[]{1,3}), (1, new[]{1,3,1}),
        (2, new[]{1,1,1}), (1, new[]{1,3,5,13})
    };

    internal static double[] Sobol(int n, int dimensions)
    {
        if (dimensions is < 1 or > 6 || n is < 1 or >= 65536) throw new ArgumentOutOfRangeException();
        var result = new double[dimensions];
        int gray = n ^ (n >> 1);
        Span<uint> v = stackalloc uint[16];
        for (int d = 0; d < dimensions; d++)
        {
            uint x = 0;
            for (int j = 0; j < v.Length; j++)
            {
                if (d == 0) v[j] = 1u << (31 - j);
                else
                {
                    var (a, m) = Seeds[d - 1];
                    int s = m.Length;
                    if (j < s) v[j] = (uint)m[j] << (31 - j);
                    else
                    {
                        v[j] = v[j - s] ^ (v[j - s] >> s);
                        for (int k = 1; k < s; k++)
                            if (((a >> (s - 1 - k)) & 1) != 0) v[j] ^= v[j - k];
                    }
                }
                if ((gray & (1 << j)) != 0) x ^= v[j];
            }
            result[d] = x / 4294967296.0;
        }
        return result;
    }

    internal static bool Dominates(double[] a, double[] b) =>
        a.Zip(b).All(p => p.First <= p.Second) && a.Zip(b).Any(p => p.First < p.Second);

    // Exact union of boxes [loss, (1,1,1)] via a sweep in the first two dimensions.
    internal static double Volume(IEnumerable<double[]> losses)
    {
        var sorted = losses.OrderBy(p => p[0]).ToArray();
        var active = new List<double[]>();
        double volume = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            var point = sorted[i];
            int pos = active.FindIndex(p => p[1] > point[1]);
            active.Insert(pos < 0 ? active.Count : pos, point);
            double best = 1, area = 0;
            foreach (var p in active)
                if (p[2] < best)
                {
                    area += (best - p[2]) * (1 - p[1]);
                    best = p[2];
                }
            volume += ((i + 1 == sorted.Length ? 1 : sorted[i + 1][0]) - point[0]) * area;
        }
        return volume;
    }

    static double Kernel(double[] a, double[] b)
    {
        double d = 0;
        for (int i = 0; i < a.Length; i++) d += Math.Pow(a[i] - b[i], 2);
        return Math.Exp(-d / 0.5);
    }

    internal sealed record Prediction(double[] Point, double[] Mean, double Sigma, double Improvement);

    // Use a Halton sequence for wider searches. Each active control has an
    // independent prime base, including coordinates beyond the Sobol table.
    static double[] Explore(int n, int dimensions)
    {
        if (dimensions <= 6) return Sobol(n, dimensions);
        var point = new double[dimensions];
        int prime = 1;
        for (int i = 0; i < dimensions; i++)
        {
            do { prime++; } while (!Prime(prime));
            double weight = 1d / prime;
            for (int j = n; j > 0; j /= prime, weight /= prime) point[i] += (j % prime) * weight;
        }
        return point;
        static bool Prime(int value)
        {
            for (int k = 2; k * k <= value; k++) if (value % k == 0) return false;
            return true;
        }
    }

    internal static Prediction Propose(double[][] x, double[][] y, int count, double[] best,
        Func<double[], double[]> snap) => TryPropose(x, y, count, best, snap, null)
            ?? throw new InvalidOperationException("No distinct value remains. Validate the observed choices.");

    internal static Prediction? TryPropose(double[][] x, double[][] y, int count, double[] best,
        Func<double[], double[]> snap, double[]? weights)
    {
        int n = x.Length, dims = best.Length;
        var l = new double[n, n];
        // Cholesky solve with a shared kernel and independent objective posteriors.
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                double q = Kernel(x[i], x[j]);
                for (int k = 0; k < j; k++) q -= l[i, k] * l[j, k];
                l[i, j] = i == j ? Math.Sqrt(q + 0.04) : q / l[j, j];
            }
        double[] Solve(double[] v)
        {
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < i; j++) v[i] -= l[i, j] * v[j];
                v[i] /= l[i, i];
            }
            return v;
        }
        var tasks = Enumerable.Range(0, 3).Select(t => Solve(y.Select(r => r[t] - y[0][t]).ToArray())).ToArray();
        var front = y.Where(a => !y.Any(b => Dominates(b, a))).ToArray();
        double covered = Volume(front);
        var rng = new Random(931 + n);
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(Math.Tau * rng.NextDouble());
        var draws = Enumerable.Range(0, 32).Select(_ => new[] { Normal(), Normal(), Normal() }).ToArray();
        Prediction? choice = null;
        for (int j = 0; j < 96; j++)
        {
            var p = Explore(2 + count + j, dims);
            if (weights != null && count == 0 && j == 0)
                for (int k = 0; k < dims; k++) p[k] = k % 2 == 0 ? .12 : .88;
            if (j >= 48 || weights != null && count >= 2 && j >= 12)
            {
                double radius = weights == null ? (count >= 7 ? .16 : .32) : Math.Max(.04, .42 / (1 + count / 3));
                for (int k = 0; k < dims; k++)
                    p[k] = Math.Clamp(best[k] + (2 * p[k] - 1) * radius, 0, 1);
            }
            p = snap(p);
            if (x.Any(a => Kernel(a, p) > .99995)) continue;
            var z = Solve(x.Select(a => Kernel(a, p)).ToArray());
            double sigma = .12 * Math.Sqrt(Math.Max(0, 1 - z.Sum(v => v * v)));
            var mean = tasks.Select((a, t) => y[0][t] + a.Zip(z).Sum(pair => pair.First * pair.Second)).ToArray();
            double gain = draws.Average(draw =>
            {
                var sample = mean.Select((v, t) => Math.Clamp(v + sigma * draw[t], 0, 1)).ToArray();
                return Math.Max(0, Volume(front.Append(sample)) - covered);
            });
            if (weights != null)
            {
                double Score(double[] loss) => loss.Zip(weights).Sum(p => p.First * p.Second);
                double bestScore = y.Where(v => CalibrationStudy.Safe(v, y[0])).Min(Score);
                double improvement = draws.Average(draw =>
                    Math.Max(0, bestScore - Score(mean) - sigma * Score(draw)));
                // Prefer the player's weighted task mix. Break near ties in favour
                // of a local refinement once the coarse comparisons are done.
                gain = .35 * gain + .65 * improvement;
                if (count >= 2) gain *= .25 + .75 * Kernel(p, best);
            }
            if (choice == null || gain > choice.Improvement) choice = new(p, mean, sigma, gain);
            if (count == 0 || weights == null && count < 2) break;
        }
        return choice;
    }
}
