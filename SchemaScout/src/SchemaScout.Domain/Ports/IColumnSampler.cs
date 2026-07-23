using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Fábrica del sampler de columnas, inyectada en la implementación del motor (§4.2c revisión v2:
/// el sampler NO viaja por la firma del puerto de inferencia). Una fábrica por snapshot permite
/// que el adaptador resuelva el DataSource y las capacidades del motor una sola vez.
/// </summary>
public interface IColumnSamplerFactory
{
    IColumnSampler Create(SchemaSnapshot snapshot);
}

/// <summary>
/// Muestreo de valores de una columna contra la fuente (réplica, solo lectura). La estrategia
/// concreta (lectura completa index-only, muestreo coordinado por hash, block-sampling) es
/// responsabilidad del adaptador (§2.2 escalera de estrategias); el motor solo declara el
/// objetivo y el nivel deseado. Toda llamada cuenta contra el <see cref="SamplingBudget"/>.
/// </summary>
public interface IColumnSampler
{
    /// <summary>
    /// Devuelve los valores distintos muestreados (ya canonicalizados, sin nulos), el conteo de
    /// filas observadas y de nulos, y la procedencia. La implementación DEBE respetar la
    /// cancelación y el timeout por consulta del presupuesto.
    /// </summary>
    Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Nivel de la escalera de muestreo del padre (§2.2), o muestreo de la hija.</summary>
public enum SamplingTier
{
    /// <summary>Muestreo estándar de la hija (~10k filas, §2.3).</summary>
    ChildSample,

    /// <summary>Lectura completa de la columna padre / index-only scan (nivel 1, caso por defecto).</summary>
    ParentFullRead,

    /// <summary>Muestreo coordinado por hash de valor para padres enormes (nivel 2).</summary>
    ParentHashCoordinated,

    /// <summary>Fallback degradado: block-sampling con corrección 1/f_p (nivel 3).</summary>
    ParentDegraded
}

/// <summary>Petición de muestreo. El motor la prioriza por cuántos pares desbloquea (§3 nota).</summary>
public sealed record SampleRequest(
    ColumnRef Column,
    SamplingTier Tier,
    int TargetDistinctValues,
    int SketchSize);

/// <summary>Procedencia de una muestra: alimenta el IC y las marcas de baja potencia (§8.2).</summary>
public sealed record SampleProvenance(
    SamplingTier Tier,
    long RowsRead,
    double NullFraction,
    double ParentReadFraction = 1.0,
    bool LowPower = false)
{
    public static SampleProvenance FullRead(long rows, double nullFraction) =>
        new(SamplingTier.ParentFullRead, rows, nullFraction);
}

/// <summary>
/// Resultado de un muestreo. <see cref="DistinctValues"/> son valores canónicos no nulos; el
/// motor los hashea a firmas (KMV/Bloom) y no retiene nada crudo más allá del run (ADR-004).
/// </summary>
public sealed record ColumnValueSample(
    ColumnRef Column,
    IReadOnlyList<string> DistinctValues,
    long ObservedRows,
    long NullCount,
    SampleProvenance Provenance)
{
    public double NullFraction => ObservedRows == 0 ? 0 : (double)NullCount / ObservedRows;

    public static ColumnValueSample Empty(ColumnRef column, SamplingTier tier) =>
        new(column, Array.Empty<string>(), 0, 0, new SampleProvenance(tier, 0, 0, LowPower: true));
}

/// <summary>
/// Presupuesto de lectura contra la fuente (ADR-009 ampliado por §8.1 del diseño). Acota
/// estrictamente la presión sobre la base del cliente: es tan parte del presupuesto el número de
/// consultas concurrentes como las filas leídas.
/// </summary>
public sealed record SamplingBudget
{
    /// <summary>k para screening: sketches k=128 bastan para rankear (§2.4).</summary>
    public int ScreeningSketchSize { get; init; } = 128;

    /// <summary>k para el pase de verificación (§2.4): solo para pares que superan el umbral.</summary>
    public int VerificationSketchSize { get; init; } = 512;

    /// <summary>Filas objetivo por muestra de columna hija (§2.3).</summary>
    public int TargetSampledRowsPerColumn { get; init; } = 10_000;

    /// <summary>Tope duro de filas totales leídas en el run.</summary>
    public long MaxTotalSampledRows { get; init; } = 5_000_000;

    /// <summary>Umbral de filas bajo el cual el padre se lee completo (nivel 1). Default 2M (§8.1).</summary>
    public long ParentFullReadRowLimit { get; init; } = 2_000_000;

    /// <summary>Consultas concurrentes contra la fuente. Default 2, límite duro (§6 pool A).</summary>
    public int MaxConcurrentSourceQueries { get; init; } = 2;

    /// <summary>Retardo mínimo entre consultas (QoS para réplicas justas). Default 0.</summary>
    public TimeSpan MinDelayBetweenQueries { get; init; } = TimeSpan.Zero;

    public TimeSpan PerQueryTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public static SamplingBudget Default { get; } = new();
}
