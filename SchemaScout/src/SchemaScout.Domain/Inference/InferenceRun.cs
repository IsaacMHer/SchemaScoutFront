using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Inference;

/// <summary>
/// Columna que no se pudo evaluar con evidencia de valores (presupuesto agotado, 100% nulos,
/// muestreo degradado): se reporta explícitamente en vez de inventar un par (§3 nota, §5.3).
/// </summary>
public sealed record InferenceGap(ColumnRef Column, string Reason);

/// <summary>Estadísticas de un run, para auditar y dimensionar (§3 tabla de poda).</summary>
public sealed record InferenceRunStats(
    int ColumnsConsidered,
    int ParentCandidates,
    int PairsGenerated,
    int ColumnsSampled,
    long RowsSampled,
    int HypothesesEmitted,
    int VerifiedHypotheses);

/// <summary>
/// Agregado raíz de una ejecución de inferencia (§4.3 arquitectura). Contiene las hipótesis
/// <c>Proposed</c> cuyo score superó el umbral, los gaps y las estadísticas del run. Las hipótesis
/// viven un ciclo (propuesta → revisión humana) desacoplado del snapshot, ya inmutable.
/// </summary>
public sealed class InferenceRun
{
    public InferenceRun(
        Guid id,
        Guid snapshotDataSourceId,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        InferenceOptions options,
        IReadOnlyList<RelationshipHypothesis> hypotheses,
        IReadOnlyList<InferenceGap> gaps,
        InferenceRunStats stats)
    {
        Id = id;
        SnapshotDataSourceId = snapshotDataSourceId;
        StartedAt = startedAt;
        CompletedAt = completedAt;
        Options = options;
        CalibrationVersion = options.Calibration.Version;
        Hypotheses = hypotheses;
        Gaps = gaps;
        Stats = stats;
    }

    public Guid Id { get; }
    public Guid SnapshotDataSourceId { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset CompletedAt { get; }
    public InferenceOptions Options { get; }

    /// <summary>Con qué calibración se generó (§8.4: todo run registra su esquema de scoring).</summary>
    public string CalibrationVersion { get; }

    public IReadOnlyList<RelationshipHypothesis> Hypotheses { get; }
    public IReadOnlyList<InferenceGap> Gaps { get; }
    public InferenceRunStats Stats { get; }
}
