using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Persistencia de un run de enmascaramiento y de sus checkpoints por tabla (ADR-014 §E). El estado
/// sobrevive un reinicio del proceso: <see cref="ListInterruptedAsync"/> es lo que permite al
/// worker, al arrancar, encontrar los runs que quedaron en <see cref="MaskingRunStatus.Running"/>
/// cuando el proceso anterior murió — a diferencia de <c>AnalysisJob</c> (ADR-013), un run de
/// masking SÍ tiene checkpoints internos (por tabla), así que recuperarlo no exige devolverlo a
/// <see cref="MaskingRunStatus.Queued"/>: basta con re-invocar el motor, que retoma cada tabla desde
/// su <c>last_key</c>.
/// </summary>
public interface IMaskingRunStore
{
    Task SaveAsync(MaskingRun run, CancellationToken cancellationToken = default);

    Task<MaskingRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Runs en <see cref="MaskingRunStatus.Running"/> al momento de la consulta: por construcción, ninguno lo está de verdad si algo pregunta esto al arrancar.</summary>
    Task<IReadOnlyList<MaskingRun>> ListInterruptedAsync(CancellationToken cancellationToken = default);

    Task SaveTableStateAsync(MaskingRunTableState state, CancellationToken cancellationToken = default);

    Task<MaskingRunTableState?> GetTableStateAsync(Guid runId, QualifiedTableName table, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MaskingRunTableState>> ListTableStatesAsync(Guid runId, CancellationToken cancellationToken = default);
}
