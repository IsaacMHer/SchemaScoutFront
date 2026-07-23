using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Inference.Signals;

// Una interfaz por señal: cada una es testeable y sustituible de forma aislada. El pipeline
// depende de las abstracciones, nunca de las implementaciones concretas, de modo que un
// engagement puede sustituir p. ej. la similitud de nombres sin tocar el resto del motor.

/// <summary>Señal de similitud léxica de nombres (§1.5).</summary>
public interface INameSimilaritySignal
{
    NameSimilarityEvidence Evaluate(NameSignalInput input, ScoringCalibration calibration);
}

/// <summary>Señal de superposición de valores: containment (dominante) + cobertura (§1.3-1.4).</summary>
public interface IValueOverlapSignal
{
    ValueOverlapEvidence Evaluate(ValueSignalInput input, ScoringCalibration calibration);
}

/// <summary>Señal/gate de compatibilidad de tipos (§1.2).</summary>
public interface ITypeCompatibilitySignal
{
    TypeCompatibilityEvidence Evaluate(TypeSignalInput input);
}

/// <summary>Señal/gate de perfil de cardinalidad (§1.4). Barata: usa solo datos del catálogo.</summary>
public interface ICardinalitySignal
{
    CardinalityEvidence Evaluate(CardinalitySignalInput input);
}

/// <summary>Nombres ya tokenizados y normalizados de hija y padre (tabla + columna PK).</summary>
public sealed record NameSignalInput(
    string ChildColumnName,
    string ParentTableName,
    string ParentColumnName);

/// <summary>
/// Entrada de la señal de valores. Los conjuntos son firmas hasheadas (ADR-004): equality-only,
/// nada crudo. El motor testea la membresía de la hija contra el conjunto (Bloom/exacto) del padre.
/// </summary>
public sealed record ValueSignalInput(
    IReadOnlySet<ulong> ChildHashes,
    IReadOnlySet<ulong> ParentHashes,
    int ChildDistinctSampled,
    int ParentDistinctSampled,
    long ParentDistinctEstimate,
    int SketchSize,
    ChanceContainmentInputs Chance,
    SchemaScout.Domain.Ports.SampleProvenance Provenance);

/// <summary>
/// Datos para estimar p₀ = probabilidad de containment por azar (§1.3). Para enteros densos se
/// deriva de la densidad del rango del padre; para UUID/texto codificado es ~0.
/// </summary>
public sealed record ChanceContainmentInputs(
    CanonicalDataType ChildType,
    long? ChildMin,
    long? ChildMax,
    long? ParentMin,
    long? ParentMax,
    long ParentDistinctEstimate);

public sealed record TypeSignalInput(TypeDescriptor Child, TypeDescriptor Parent);

/// <summary>
/// Entrada de cardinalidad. Distintos y filas vienen del catálogo (coste cero) o de la propia
/// firma KMV cuando el catálogo no expone cardinalidad.
/// </summary>
public sealed record CardinalitySignalInput(
    long ChildDistinct,
    long ParentDistinct,
    long ChildRows,
    long ParentRows,
    bool ChildIsUnique);
