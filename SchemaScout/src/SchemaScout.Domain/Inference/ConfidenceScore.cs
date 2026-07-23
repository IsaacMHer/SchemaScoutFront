namespace SchemaScout.Domain.Inference;

/// <summary>
/// Score de confianza de una hipótesis. Es interpretable como probabilidad posterior bajo los
/// supuestos del modelo log-odds (§1.1), no un índice ad-hoc. Función determinista del
/// <see cref="EvidenceSet"/> y los pesos del run (invariante del agregado).
/// </summary>
public readonly record struct ConfidenceScore
{
    private ConfidenceScore(double value, double logOdds)
    {
        Value = value;
        LogOdds = logOdds;
    }

    /// <summary>Probabilidad posterior en [0, 1].</summary>
    public double Value { get; }

    /// <summary>Log-odds totales (β₀ + Σ wᵢ·LLRᵢ) antes de la sigmoide. Útil para depurar.</summary>
    public double LogOdds { get; }

    /// <summary>Construye el score a partir de los log-odds acumulados aplicando la sigmoide.</summary>
    public static ConfidenceScore FromLogOdds(double logOdds)
    {
        var value = 1.0 / (1.0 + Math.Exp(-logOdds));
        return new ConfidenceScore(value, logOdds);
    }

    public override string ToString() => Value.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
}
