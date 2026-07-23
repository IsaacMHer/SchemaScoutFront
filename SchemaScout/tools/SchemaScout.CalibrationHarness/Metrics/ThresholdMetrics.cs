namespace SchemaScout.CalibrationHarness.Metrics;

/// <summary>
/// Precisión/recall/F1 de tratar "score ≥ Threshold" como la regla de clasificación positiva,
/// contra las 60 relaciones de harness.ground_truth_relaciones.
/// </summary>
public sealed record ThresholdMetrics(double Threshold, int TruePositives, int FalsePositives, int FalseNegatives)
{
    public int PredictedPositives => TruePositives + FalsePositives;

    public int ActualPositives => TruePositives + FalseNegatives;

    /// <summary>Null cuando no hay predicciones positivas en este umbral (precisión indefinida).</summary>
    public double? Precision => PredictedPositives == 0 ? null : (double)TruePositives / PredictedPositives;

    public double Recall => ActualPositives == 0 ? 0.0 : (double)TruePositives / ActualPositives;

    public double? F1 => Precision is { } p && p + Recall > 0 ? 2 * p * Recall / (p + Recall) : null;
}
