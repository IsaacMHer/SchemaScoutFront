using SchemaScout.Domain.Model;

namespace SchemaScout.CalibrationHarness.Metrics;

public static class ThresholdSweep
{
    /// <summary>Umbrales por defecto: rejilla fina 0.00..1.00 cada 0.05, más los tres cortes de
    /// clasificación reales del modelo (ScoringCalibration.DiscardCeiling/SuspectCeiling/
    /// ProbableCeiling), para que la rejilla incluya exactamente los puntos que el producto usa.</summary>
    public static IReadOnlyList<double> DefaultThresholds(double discardCeiling, double suspectCeiling, double probableCeiling)
    {
        var grid = Enumerable.Range(0, 21).Select(i => Math.Round(i * 0.05, 2));
        var cutoffs = new[] { discardCeiling, suspectCeiling, probableCeiling }.Select(t => Math.Round(t, 2));
        return grid.Concat(cutoffs)
            .Distinct()
            .OrderBy(t => t)
            .ToList();
    }

    public static IReadOnlyList<ThresholdMetrics> Compute(
        IReadOnlyDictionary<(ColumnRef Child, ColumnRef Parent), double> scoredPairs,
        IReadOnlySet<(ColumnRef Child, ColumnRef Parent)> groundTruth,
        IReadOnlyList<double> thresholds)
    {
        var results = new List<ThresholdMetrics>(thresholds.Count);

        foreach (var threshold in thresholds)
        {
            var truePositives = 0;
            var falsePositives = 0;

            foreach (var (pair, score) in scoredPairs)
            {
                if (score < threshold)
                {
                    continue;
                }

                if (groundTruth.Contains(pair))
                {
                    truePositives++;
                }
                else
                {
                    falsePositives++;
                }
            }

            var falseNegatives = groundTruth.Count - truePositives;
            results.Add(new ThresholdMetrics(threshold, truePositives, falsePositives, falseNegatives));
        }

        return results;
    }
}
