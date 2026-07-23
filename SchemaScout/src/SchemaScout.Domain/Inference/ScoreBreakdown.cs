namespace SchemaScout.Domain.Inference;

/// <summary>
/// Contribución de una señal al score, en la unidad común (log-odds). Es EL registro que permite
/// al usuario entender POR QUÉ se propuso una relación: cada señal aporta su LLR crudo, el peso
/// aplicado, el producto y una explicación legible (§1.1: "la UI puede desglosar").
/// </summary>
public sealed record ScoreContribution(
    string Signal,
    double Llr,
    double Weight,
    string Rationale)
{
    public const string SignalName = "name";
    public const string SignalContainment = "containment";
    public const string SignalCoverage = "coverage";
    public const string SignalCardinality = "cardinality";
    public const string SignalType = "type";

    /// <summary>LLR ya escalado por el peso del run: lo que realmente entra en la suma.</summary>
    public double WeightedLlr => Llr * Weight;
}

/// <summary>
/// Desglose completo del score de una hipótesis: β₀ + cada contribución ponderada = log-odds
/// totales, y la sigmoide de esos log-odds es el score. Se persiste junto a la hipótesis; el
/// total nunca se guarda sin su desglose.
/// </summary>
public sealed record ScoreBreakdown(
    double BaseLogOdds,
    IReadOnlyList<ScoreContribution> Contributions,
    ConfidenceScore Score)
{
    public double TotalLogOdds => Score.LogOdds;

    /// <summary>Suma de las contribuciones ponderadas (sin β₀).</summary>
    public double WeightedSignalSum => Contributions.Sum(c => c.WeightedLlr);

    public static ScoreBreakdown Build(double baseLogOdds, IReadOnlyList<ScoreContribution> contributions)
    {
        var total = baseLogOdds + contributions.Sum(c => c.WeightedLlr);
        return new ScoreBreakdown(baseLogOdds, contributions, ConfidenceScore.FromLogOdds(total));
    }
}
