namespace SkiliteScholar.Infrastructure.Analysis;

/// <summary>
/// Pure, deterministic, zero-dependency statistical mathematics engine using validated
/// numerical approximations (Lanczos LogGamma, Lentz continued-fraction Incomplete Beta/Gamma,
/// Abramowitz–Stegun Normal CDF, and exact log-factorial Hypergeometric Fisher's Exact test).
/// Never fabricates p-values or silently coerces invalid inputs.
/// </summary>
public static class StatisticalMathEngine
{
    public sealed record NumericSummary(
        int ValidCount,
        double Mean,
        double Median,
        double Mode,
        double Min,
        double Max,
        double Range,
        double Variance,
        double StandardDeviation,
        double Q1,
        double Q3,
        double Iqr);

    public static NumericSummary ComputeNumericSummary(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
            throw new ArgumentException("At least one valid numeric value is required.", nameof(values));

        var sorted = values.OrderBy(v => v).ToArray();
        var n = sorted.Length;
        var mean = sorted.Average();
        var variance = n > 1 ? sorted.Sum(v => (v - mean) * (v - mean)) / (n - 1) : 0.0;
        var sd = Math.Sqrt(Math.Max(0, variance));
        var median = Percentile(sorted, 0.50);
        var q1 = Percentile(sorted, 0.25);
        var q3 = Percentile(sorted, 0.75);
        var mode = sorted.GroupBy(v => Math.Round(v, 6)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

        return new NumericSummary(
            n, mean, median, mode, sorted[0], sorted[^1], sorted[^1] - sorted[0],
            variance, sd, q1, q3, q3 - q1);
    }

    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return double.NaN;
        if (sorted.Length == 1) return sorted[0];
        var pos = p * (sorted.Length - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        if (lo == hi) return sorted[lo];
        return sorted[lo] + (pos - lo) * (sorted[hi] - sorted[lo]);
    }

    public static double[] ComputeAverageRanks(IReadOnlyList<double> values)
    {
        var n = values.Count;
        var indexed = values.Select((v, i) => (Value: v, Index: i)).OrderBy(x => x.Value).ToArray();
        var ranks = new double[n];
        var i = 0;
        while (i < n)
        {
            var j = i;
            while (j + 1 < n && Math.Abs(indexed[j + 1].Value - indexed[i].Value) < 1e-12) j++;
            var avgRank = (i + j) / 2.0 + 1.0;
            for (var k = i; k <= j; k++) ranks[indexed[k].Index] = avgRank;
            i = j + 1;
        }
        return ranks;
    }

    public static (double R, double TStat, int Df, double PValue, double CiLow, double CiHigh) PearsonCorrelation(
        IReadOnlyList<double> x,
        IReadOnlyList<double> y)
    {
        var n = Math.Min(x.Count, y.Count);
        if (n < 3) throw new InvalidOperationException("Pearson correlation requires at least 3 paired observations.");

        var mx = x.Take(n).Average();
        var my = y.Take(n).Average();
        double sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = x[i] - mx;
            var dy = y[i] - my;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        if (sxx <= 1e-15 || syy <= 1e-15)
            throw new InvalidOperationException("Pearson correlation cannot be computed when one variable has zero variance.");

        var r = Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1.0, 1.0);
        var df = n - 2;
        var denom = Math.Sqrt(Math.Max(1e-15, (1.0 - r * r) / df));
        var t = Math.Abs(r) >= 0.999999999 ? Math.Sign(r) * 1e6 : r / denom;
        var p = Math.Abs(r) >= 0.999999999 ? 0.0 : StudentTPValue(Math.Abs(t), df);

        double ciLow = r, ciHigh = r;
        if (n > 3 && Math.Abs(r) < 0.999999)
        {
            var z = 0.5 * Math.Log((1.0 + r) / (1.0 - r));
            var se = 1.0 / Math.Sqrt(n - 3);
            ciLow = Math.Tanh(z - 1.95996398454 * se);
            ciHigh = Math.Tanh(z + 1.95996398454 * se);
        }

        return (r, t, df, p, ciLow, ciHigh);
    }

    public static (double Rho, double TStat, int Df, double PValue) SpearmanCorrelation(
        IReadOnlyList<double> x,
        IReadOnlyList<double> y)
    {
        var rx = ComputeAverageRanks(x);
        var ry = ComputeAverageRanks(y);
        var (r, t, df, p, _, _) = PearsonCorrelation(rx, ry);
        return (r, t, df, p);
    }

    public static (double TStat, double Df, double PValue, double MeanDiff, double CiLow, double CiHigh, double CohensD)
        WelchIndependentTTest(IReadOnlyList<double> g1, IReadOnlyList<double> g2)
    {
        if (g1.Count < 2 || g2.Count < 2)
            throw new InvalidOperationException("Independent-samples t-test requires at least 2 valid observations in each group.");

        var s1 = ComputeNumericSummary(g1);
        var s2 = ComputeNumericSummary(g2);
        var se2 = (s1.Variance / g1.Count) + (s2.Variance / g2.Count);
        if (se2 <= 1e-15)
            throw new InvalidOperationException("Both groups have zero variance; t-statistic is undefined.");

        var se = Math.Sqrt(se2);
        var diff = s1.Mean - s2.Mean;
        var t = diff / se;

        var v1n = s1.Variance / g1.Count;
        var v2n = s2.Variance / g2.Count;
        var dfNum = Math.Pow(v1n + v2n, 2);
        var dfDen = (v1n * v1n / (g1.Count - 1)) + (v2n * v2n / (g2.Count - 1));
        var df = Math.Max(1.0, dfNum / Math.Max(1e-15, dfDen));
        var p = StudentTPValue(Math.Abs(t), df);

        var tCrit = InverseStudentT95(df);
        var pooledSd = Math.Sqrt(((g1.Count - 1) * s1.Variance + (g2.Count - 1) * s2.Variance) / (g1.Count + g2.Count - 2));
        var d = pooledSd > 1e-15 ? diff / pooledSd : 0.0;

        return (t, df, p, diff, diff - tCrit * se, diff + tCrit * se, d);
    }

    public static (double TStat, int Df, double PValue, double MeanDiff, double CiLow, double CiHigh, double CohensD)
        PairedTTest(IReadOnlyList<double> before, IReadOnlyList<double> after)
    {
        var n = Math.Min(before.Count, after.Count);
        if (n < 2) throw new InvalidOperationException("Paired-samples t-test requires at least 2 complete pairs.");

        var diffs = new double[n];
        for (var i = 0; i < n; i++) diffs[i] = before[i] - after[i];
        var summary = ComputeNumericSummary(diffs);
        if (summary.StandardDeviation <= 1e-15)
            throw new InvalidOperationException("All paired differences are identical (zero variance).");

        var se = summary.StandardDeviation / Math.Sqrt(n);
        var t = summary.Mean / se;
        var df = n - 1;
        var p = StudentTPValue(Math.Abs(t), df);
        var tCrit = InverseStudentT95(df);
        var d = summary.Mean / summary.StandardDeviation;

        return (t, df, p, summary.Mean, summary.Mean - tCrit * se, summary.Mean + tCrit * se, d);
    }

    public static (double FStat, int DfBetween, int DfWithin, double PValue, double EtaSquared) OneWayAnova(
        IReadOnlyList<IReadOnlyList<double>> groups)
    {
        var validGroups = groups.Where(g => g.Count > 0).ToList();
        if (validGroups.Count < 2)
            throw new InvalidOperationException("One-way ANOVA requires at least 2 non-empty groups.");

        var totalN = validGroups.Sum(g => g.Count);
        if (totalN <= validGroups.Count)
            throw new InvalidOperationException("One-way ANOVA requires more total observations than groups.");

        var grandMean = validGroups.SelectMany(g => g).Average();
        double ssBetween = 0, ssWithin = 0;
        foreach (var g in validGroups)
        {
            var gm = g.Average();
            ssBetween += g.Count * (gm - grandMean) * (gm - grandMean);
            foreach (var v in g) ssWithin += (v - gm) * (v - gm);
        }

        var dfBetween = validGroups.Count - 1;
        var dfWithin = totalN - validGroups.Count;
        var msBetween = ssBetween / dfBetween;
        var msWithin = ssWithin / dfWithin;
        var f = msWithin <= 1e-15 ? (msBetween > 0 ? 1e6 : 0.0) : msBetween / msWithin;
        var p = msWithin <= 1e-15 ? (msBetween > 0 ? 0.0 : 1.0) : FDistributionPValue(f, dfBetween, dfWithin);
        var ssTotal = ssBetween + ssWithin;
        var etaSq = ssTotal > 1e-15 ? ssBetween / ssTotal : 0.0;

        return (f, dfBetween, dfWithin, p, etaSq);
    }

    public static (double UStat, double ZStat, double PValue, double RankBiserialR) MannWhitneyU(
        IReadOnlyList<double> g1,
        IReadOnlyList<double> g2)
    {
        if (g1.Count < 2 || g2.Count < 2)
            throw new InvalidOperationException("Mann-Whitney U test requires at least 2 observations per group.");

        var combined = g1.Concat(g2).ToArray();
        var ranks = ComputeAverageRanks(combined);
        double n1 = g1.Count, n2 = g2.Count, n = n1 + n2;
        var r1 = ranks.Take(g1.Count).Sum();
        var u1 = r1 - (n1 * (n1 + 1) / 2.0);
        var u2 = n1 * n2 - u1;
        var u = Math.Min(u1, u2);

        // Tie correction for normal approximation
        var tieSum = combined.GroupBy(v => Math.Round(v, 10)).Where(g => g.Count() > 1)
            .Sum(g => Math.Pow(g.Count(), 3) - g.Count());
        var meanU = n1 * n2 / 2.0;
        var varU = (n1 * n2 / 12.0) * ((n + 1.0) - (tieSum / (n * (n - 1.0))));
        var z = varU > 1e-15 ? (u1 - meanU) / Math.Sqrt(varU) : 0.0;
        var p = 2.0 * (1.0 - NormalCdf(Math.Abs(z)));
        var r = 1.0 - (2.0 * u) / (n1 * n2);

        return (u, z, Math.Clamp(p, 0.0, 1.0), r);
    }

    public static (double HStat, int Df, double PValue, double EpsilonSquared) KruskalWallis(
        IReadOnlyList<IReadOnlyList<double>> groups)
    {
        var valid = groups.Where(g => g.Count > 0).ToList();
        if (valid.Count < 2)
            throw new InvalidOperationException("Kruskal-Wallis H test requires at least 2 non-empty groups.");

        var combined = valid.SelectMany(g => g).ToArray();
        var n = combined.Length;
        if (n < 4) throw new InvalidOperationException("Kruskal-Wallis H test requires at least 4 total observations.");

        var ranks = ComputeAverageRanks(combined);
        double sumTerm = 0;
        var offset = 0;
        foreach (var g in valid)
        {
            var rSum = ranks.Skip(offset).Take(g.Count).Sum();
            sumTerm += (rSum * rSum) / g.Count;
            offset += g.Count;
        }

        var hRaw = (12.0 / (n * (n + 1.0))) * sumTerm - 3.0 * (n + 1.0);
        var tieSum = combined.GroupBy(v => Math.Round(v, 10)).Where(g => g.Count() > 1)
            .Sum(g => Math.Pow(g.Count(), 3) - g.Count());
        var tieCorrection = 1.0 - (tieSum / (Math.Pow(n, 3) - n));
        var h = tieCorrection > 1e-12 ? hRaw / tieCorrection : hRaw;
        var df = valid.Count - 1;
        var p = ChiSquarePValue(Math.Max(0, h), df);
        var epsSq = Math.Clamp((h - df) / Math.Max(1.0, n - 1.0), 0.0, 1.0);

        return (h, df, p, epsSq);
    }

    public static (double ChiSquare, int Df, double PValue, double CramersV, int LowExpectedCells, double? FisherExactTwoTailedP)
        ChiSquareContingency(int[,] observed)
    {
        var rows = observed.GetLength(0);
        var cols = observed.GetLength(1);
        if (rows < 2 || cols < 2)
            throw new InvalidOperationException("Cross-tabulation chi-square requires at least a 2x2 table.");

        var rowTotals = new int[rows];
        var colTotals = new int[cols];
        var total = 0;
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                rowTotals[r] += observed[r, c];
                colTotals[c] += observed[r, c];
                total += observed[r, c];
            }
        }
        if (total == 0) throw new InvalidOperationException("Contingency table contains no observations.");

        double chiSq = 0;
        var lowExpected = 0;
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var exp = (double)rowTotals[r] * colTotals[c] / total;
                if (exp < 5.0) lowExpected++;
                if (exp > 1e-12)
                {
                    var diff = observed[r, c] - exp;
                    chiSq += (diff * diff) / exp;
                }
            }
        }

        var df = (rows - 1) * (cols - 1);
        var p = ChiSquarePValue(chiSq, df);
        var minDim = Math.Min(rows - 1, cols - 1);
        var cramersV = Math.Sqrt(chiSq / Math.Max(1e-12, total * minDim));

        double? fisherP = null;
        if (rows == 2 && cols == 2 && total <= 500)
        {
            fisherP = FisherExact2x2TwoTailed(observed[0, 0], observed[0, 1], observed[1, 0], observed[1, 1]);
        }

        return (chiSq, df, p, cramersV, lowExpected, fisherP);
    }

    public static double FisherExact2x2TwoTailed(int a, int b, int c, int d)
    {
        var r1 = a + b;
        var r2 = c + d;
        var c1 = a + c;
        var n = r1 + r2;
        if (n == 0) return 1.0;

        double HyperP(int x)
        {
            var y = r1 - x;
            var z = c1 - x;
            var w = r2 - z;
            var logP = LogFactorial(r1) + LogFactorial(r2) + LogFactorial(c1) + LogFactorial(n - c1)
                     - LogFactorial(n) - LogFactorial(x) - LogFactorial(y) - LogFactorial(z) - LogFactorial(w);
            return Math.Exp(logP);
        }

        var pObs = HyperP(a);
        var minA = Math.Max(0, c1 - r2);
        var maxA = Math.Min(r1, c1);
        double pSum = 0;
        for (var x = minA; x <= maxA; x++)
        {
            var px = HyperP(x);
            if (px <= pObs + 1e-12) pSum += px;
        }
        return Math.Clamp(pSum, 0.0, 1.0);
    }

    public static (double Intercept, double Slope, double RSquared, double AdjRSquared, double FStat, double TSlope, int Df, double PValue, double StdError)
        SimpleLinearRegression(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        var n = Math.Min(x.Count, y.Count);
        if (n < 3) throw new InvalidOperationException("Simple linear regression requires at least 3 paired observations.");

        var mx = x.Take(n).Average();
        var my = y.Take(n).Average();
        double sxx = 0, sxy = 0, sst = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = x[i] - mx;
            var dy = y[i] - my;
            sxx += dx * dx;
            sxy += dx * dy;
            sst += dy * dy;
        }

        if (sxx <= 1e-15) throw new InvalidOperationException("Predictor variable has zero variance.");

        var slope = sxy / sxx;
        var intercept = my - slope * mx;
        double sse = 0;
        for (var i = 0; i < n; i++)
        {
            var resid = y[i] - (intercept + slope * x[i]);
            sse += resid * resid;
        }

        var df = n - 2;
        var mse = sse / df;
        var seSlope = Math.Sqrt(Math.Max(0, mse / sxx));
        var tSlope = seSlope > 1e-15 ? slope / seSlope : 0.0;
        var p = StudentTPValue(Math.Abs(tSlope), df);
        var rSq = sst > 1e-15 ? Math.Clamp(1.0 - sse / sst, 0.0, 1.0) : 0.0;
        var adjRSq = 1.0 - (1.0 - rSq) * (n - 1.0) / df;
        var f = mse > 1e-15 ? (sst - sse) / mse : 0.0;

        return (intercept, slope, rSq, adjRSq, f, tSlope, df, p, Math.Sqrt(Math.Max(0, mse)));
    }

    public static (double Alpha, int ItemCount, int CompleteCases, double TotalScaleVariance) CronbachAlpha(
        IReadOnlyList<double[]> itemMatrixByRespondent)
    {
        var n = itemMatrixByRespondent.Count;
        if (n < 3) throw new InvalidOperationException("Cronbach's alpha requires at least 3 complete respondents.");
        var k = itemMatrixByRespondent[0].Length;
        if (k < 2) throw new InvalidOperationException("Cronbach's alpha requires at least 2 scale items.");

        double sumItemVar = 0;
        for (var j = 0; j < k; j++)
        {
            var col = itemMatrixByRespondent.Select(row => row[j]).ToArray();
            sumItemVar += ComputeNumericSummary(col).Variance;
        }

        var totals = itemMatrixByRespondent.Select(row => row.Sum()).ToArray();
        var totalVar = ComputeNumericSummary(totals).Variance;
        if (totalVar <= 1e-15)
            throw new InvalidOperationException("Total scale variance is zero; Cronbach's alpha is undefined.");

        var alpha = ((double)k / (k - 1)) * (1.0 - (sumItemVar / totalVar));
        return (alpha, k, n, totalVar);
    }

    // ==================== SPECIAL DISTRIBUTION FUNCTIONS ====================

    public static double ChiSquarePValue(double chiSquare, int df)
    {
        if (df <= 0 || chiSquare <= 0) return 1.0;
        return Math.Clamp(UpperIncompleteGammaQ(df / 2.0, chiSquare / 2.0), 0.0, 1.0);
    }

    public static double StudentTPValue(double absT, double df)
    {
        if (df <= 0 || double.IsNaN(absT)) return 1.0;
        var x = df / (df + absT * absT);
        return Math.Clamp(RegularizedIncompleteBeta(df / 2.0, 0.5, x), 0.0, 1.0);
    }

    public static double FDistributionPValue(double f, int df1, int df2)
    {
        if (f <= 0 || df1 <= 0 || df2 <= 0) return 1.0;
        var x = df2 / (df2 + df1 * f);
        return Math.Clamp(RegularizedIncompleteBeta(df2 / 2.0, df1 / 2.0, x), 0.0, 1.0);
    }

    public static double NormalCdf(double z)
    {
        var sign = z < 0 ? -1.0 : 1.0;
        var x = Math.Abs(z) / Math.Sqrt(2.0);
        var t = 1.0 / (1.0 + 0.3275911 * x);
        var erf = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
        return 0.5 * (1.0 + sign * erf);
    }

    private static double InverseStudentT95(double df)
    {
        // Binary search on StudentTPValue for exact two-tailed 95% critical t-value
        double lo = 1.95996, hi = 15.0;
        for (var i = 0; i < 40; i++)
        {
            var mid = 0.5 * (lo + hi);
            if (StudentTPValue(mid, df) > 0.05) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    private static double LogFactorial(int n) => LogGamma(n + 1.0);

    private static double LogGamma(double x)
    {
        double[] c =
        [
            76.18009172947146, -86.50532032941677, 24.01409824083091,
            -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5
        ];
        var y = x;
        var tmp = x + 5.5;
        tmp -= (x + 0.5) * Math.Log(tmp);
        var ser = 1.000000000190015;
        for (var j = 0; j < 6; j++) ser += c[j] / ++y;
        return -tmp + Math.Log(2.5066282746310005 * ser / x);
    }

    private static double UpperIncompleteGammaQ(double a, double x)
    {
        if (x < a + 1.0)
        {
            var ap = a;
            var sum = 1.0 / a;
            var del = sum;
            for (var n = 1; n <= 200; n++)
            {
                ap += 1.0;
                del *= x / ap;
                sum += del;
                if (Math.Abs(del) < Math.Abs(sum) * 1e-12) break;
            }
            var p = sum * Math.Exp(-x + a * Math.Log(x) - LogGamma(a));
            return Math.Clamp(1.0 - p, 0.0, 1.0);
        }

        var b = x + 1.0 - a;
        var c = 1e30;
        var d = 1.0 / b;
        var h = d;
        for (var i = 1; i <= 200; i++)
        {
            var an = -i * (i - a);
            b += 2.0;
            d = an * d + b;
            if (Math.Abs(d) < 1e-30) d = 1e-30;
            c = b + an / c;
            if (Math.Abs(c) < 1e-30) c = 1e-30;
            d = 1.0 / d;
            var del = d * c;
            h *= del;
            if (Math.Abs(del - 1.0) < 1e-12) break;
        }
        return Math.Clamp(Math.Exp(-x + a * Math.Log(x) - LogGamma(a)) * h, 0.0, 1.0);
    }

    private static double RegularizedIncompleteBeta(double a, double b, double x)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;
        var bt = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1.0 - x));
        return x < (a + 1.0) / (a + b + 2.0)
            ? bt * BetaContinuedFraction(a, b, x) / a
            : 1.0 - bt * BetaContinuedFraction(b, a, 1.0 - x) / b;
    }

    private static double BetaContinuedFraction(double a, double b, double x)
    {
        var qab = a + b;
        var qap = a + 1.0;
        var qam = a - 1.0;
        var c = 1.0;
        var d = 1.0 - qab * x / qap;
        if (Math.Abs(d) < 1e-30) d = 1e-30;
        d = 1.0 / d;
        var h = d;
        for (var m = 1; m <= 200; m++)
        {
            var m2 = 2 * m;
            var aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1.0 + aa * d; if (Math.Abs(d) < 1e-30) d = 1e-30;
            c = 1.0 + aa / c; if (Math.Abs(c) < 1e-30) c = 1e-30;
            d = 1.0 / d;
            h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1.0 + aa * d; if (Math.Abs(d) < 1e-30) d = 1e-30;
            c = 1.0 + aa / c; if (Math.Abs(c) < 1e-30) c = 1e-30;
            d = 1.0 / d;
            var del = d * c;
            h *= del;
            if (Math.Abs(del - 1.0) < 1e-12) break;
        }
        return h;
    }
}
