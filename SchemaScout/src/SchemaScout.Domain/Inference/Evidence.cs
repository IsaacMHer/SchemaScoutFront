using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Inference.Evidence;

/// <summary>
/// Evidencia de similitud de nombres (§1.4, §1.5). La ausencia de parecido es contraevidencia
/// débil (el caos de naming es la premisa del producto); la presencia de un match de convención
/// exacto es empíricamente fiable pero con cap inferior al del containment.
/// </summary>
public sealed record NameSimilarityEvidence(
    double Similarity,
    string ChildNormalized,
    string ParentNormalized,
    bool ChildIsGenericOnly,
    bool ChildHadKeyMarker,
    double Llr,
    string Rationale);

/// <summary>
/// Evidencia de superposición de valores (§1.3, §1.4). El containment del lado hijo es la señal
/// dominante; la cobertura del padre es secundaria; el Jaccard se reporta como dato derivado
/// pero NO se puntúa. Todo containment positivo se deflacta por su probabilidad bajo azar (p₀).
/// </summary>
public sealed record ValueOverlapEvidence(
    double ContainmentPoint,
    double ContainmentLow,
    double ContainmentUp,
    double Coverage,
    int DEff,
    double ChanceContainment,
    double Jaccard,
    double ContainmentLlr,
    double CoverageLlr,
    SampleProvenance Provenance,
    string Rationale)
{
    /// <summary>LLR total aportado por la evidencia de valores (containment + cobertura).</summary>
    public double Llr => ContainmentLlr + CoverageLlr;

    /// <summary>
    /// Evidencia dura EN CONTRA (§4): la cota superior del containment queda por debajo de 0.5 con
    /// suficientes valores testeados. Fuerza el descarte ignorando el score.
    /// </summary>
    public bool IsHardNegative(int fullEvidenceDistinct) =>
        ContainmentUp < 0.5 && DEff >= fullEvidenceDistinct;
}

/// <summary>
/// Compatibilidad de tipos (§1.2, gate). Ninguna evidencia compensa una imposibilidad física del
/// join; las compatibilidades con pérdida documentada son el pan de cada día legacy y solo
/// restan −0.5 LLR.
/// </summary>
public sealed record TypeCompatibilityEvidence(
    bool Compatible,
    bool Lossy,
    string ChildType,
    string ParentType,
    double Llr,
    string Rationale)
{
    /// <summary>El par no puede existir: los tipos no forman join posible.</summary>
    public bool IsGateFailure => !Compatible;
}

/// <summary>
/// Perfil de cardinalidad (§1.4). Barata (catálogo, coste cero) y buena para descartar, débil
/// para afirmar: techo +1.5, suelo −4.
/// </summary>
public sealed record CardinalityEvidence(
    long ChildDistinct,
    long ParentDistinct,
    long ChildRows,
    bool SizeFits,
    bool PossibleOneToOne,
    bool CardinalityImpossible,
    double Llr,
    string Rationale)
{
    /// <summary>d_h &gt; 1.1·n_p: la inclusión es imposible salvo huérfanos masivos (gate).</summary>
    public bool IsGateFailure => CardinalityImpossible;
}
