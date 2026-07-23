using SchemaScout.Domain.Inference.Evidence;

namespace SchemaScout.Domain.Inference;

/// <summary>
/// Conjunto de evidencia de una hipótesis (§4.3 arquitectura). Agrupa las cuatro señales; la
/// evidencia de valores puede faltar si el presupuesto no alcanzó a muestrear el par, en cuyo
/// caso la hipótesis queda topada en Sospechosa (§3 nota, §4).
/// </summary>
public sealed record EvidenceSet(
    NameSimilarityEvidence Name,
    TypeCompatibilityEvidence Type,
    CardinalityEvidence Cardinality,
    ValueOverlapEvidence? Values,
    string? LowPowerReason)
{
    /// <summary>True si se recolectó evidencia de valores (sea positiva o negativa).</summary>
    public bool ValuesSampled => Values is not null;

    /// <summary>
    /// True si alguna señal eliminatoria (gate) falló: tipos incompatibles o cardinalidad
    /// imposible. Fuerza la clase Descartada sin importar el score (§1.2, §4).
    /// </summary>
    public bool HasEliminatoryFailure =>
        Type.IsGateFailure || Cardinality.IsGateFailure;
}
