namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Persistencia del agregado <see cref="AnalysisJob"/> (ADR-013). El estado sobrevive a un reinicio
/// del proceso: <see cref="ListInterruptedAsync"/> es lo que permite al worker, al arrancar,
/// encontrar los jobs que quedaron en <see cref="AnalysisJobStatus.Running"/> cuando el proceso
/// anterior murió y devolverlos a la cola en vez de dejarlos congelados para siempre.
/// </summary>
public interface IAnalysisJobRepository
{
    Task SaveAsync(AnalysisJob job, CancellationToken cancellationToken = default);

    Task<AnalysisJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Jobs en estado <see cref="AnalysisJobStatus.Running"/> al momento de la consulta. Por
    /// construcción ninguno puede estarlo de verdad si algo hace esta pregunta al arrancar: el
    /// proceso que los movía a ese estado ya no existe.
    /// </summary>
    Task<IReadOnlyList<AnalysisJob>> ListInterruptedAsync(CancellationToken cancellationToken = default);
}
