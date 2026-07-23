namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Cotas de presión sobre la fuente para el adaptador de muestreo (docs/inference-engine.md §9.4).
/// Independiente de <c>SamplingBudget</c> (que viaja por <c>InferenceOptions</c> y solo llega al
/// adaptador indirectamente vía <c>SampleRequest</c>): estas son cotas de infraestructura,
/// configuradas una vez por despliegue, que ningún run puede saltarse.
/// </summary>
public sealed record ColumnSamplerOptions
{
    /// <summary>Timeout por consulta contra la fuente. Ninguna consulta legítima del diseño tarda más (§9.4).</summary>
    public TimeSpan QueryTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Tope de filas para una lectura completa de padre (nivel 1 / §2.2). Coincide con el default de <c>ParentFullReadRowLimit</c>.</summary>
    public long MaxParentFullReadRows { get; init; } = 2_000_000;

    /// <summary>Tope de bytes acumulados en una muestra de columna (§2.3/§9.4): corta columnas de texto ancho.</summary>
    public long MaxBytesPerColumnSample { get; init; } = 10 * 1024 * 1024;

    /// <summary>
    /// Umbral de filas por debajo del cual no vale la pena pagar TABLESAMPLE/sondas por rango: la
    /// tabla es tan pequeña que una lectura directa acotada es más barata y sin sesgo (proxy de la
    /// guardia de dispersión "&lt; 100 páginas" de §2.3 — el conteo exacto de páginas no es
    /// uniformemente barato de obtener entre los tres motores; el conteo de filas es un proxy
    /// razonable y documentado del mismo criterio).
    /// </summary>
    public long TableSampleMinRowsGuard { get; init; } = 50_000;

    /// <summary>Número de sondas por rango de PK en MySQL (§9.2: 64 sondas × filas/64).</summary>
    public int MySqlPkProbeCount { get; init; } = 64;

    /// <summary>Módulo del predicado hash de nivel 2 (§2.2/§9.3): junto con <see cref="HashSliceThreshold"/> define el s% del slice.</summary>
    public int HashSliceModulus { get; init; } = 100;

    /// <summary>Umbral del predicado hash de nivel 2: con el default (5/100), el slice es del 5%.</summary>
    public int HashSliceThreshold { get; init; } = 5;

    public static ColumnSamplerOptions Default { get; } = new();
}
