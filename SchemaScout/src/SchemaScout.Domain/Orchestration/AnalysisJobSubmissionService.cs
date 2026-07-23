namespace SchemaScout.Domain.Orchestration;

/// <summary>Puerto driving que expone la WebApi para someter y controlar jobs de análisis (ADR-013).</summary>
public interface IAnalysisJobSubmissionService
{
    /// <summary>Encola un análisis completo nuevo y devuelve de inmediato: el trabajo (~20 min) lo hace el worker en background.</summary>
    Task<Guid> SubmitAsync(Guid dataSourceId, FullAnalysisOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Solicita cancelar un job. Fija la bandera durable y, si el job se está ejecutando en este
    /// proceso, aborta de inmediato la consulta en curso vía <see cref="IAnalysisJobCancellationSignal"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">El job no existe.</exception>
    /// <exception cref="InvalidOperationException">El job ya está en un estado terminal.</exception>
    Task RequestCancellationAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<AnalysisJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default);
}

/// <summary>Implementación directa del puerto: solo coordina el agregado, el repositorio y la cola — la ejecución en sí vive en <see cref="FullAnalysisOrchestrator"/>.</summary>
public sealed class AnalysisJobSubmissionService(
    IAnalysisJobRepository jobs,
    IAnalysisJobQueue queue,
    IAnalysisJobCancellationSignal cancellationSignal,
    TimeProvider clock) : IAnalysisJobSubmissionService
{
    public async Task<Guid> SubmitAsync(Guid dataSourceId, FullAnalysisOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var job = AnalysisJob.Submit(Guid.NewGuid(), dataSourceId, options, clock.GetUtcNow());
        await jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);
        await queue.EnqueueAsync(new AnalysisJobRequest(job.Id), cancellationToken).ConfigureAwait(false);
        return job.Id;
    }

    public async Task RequestCancellationAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El job {jobId} no existe.");

        job.RequestCancellation(clock.GetUtcNow());
        await jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);

        // Si se está ejecutando en este proceso, esto aborta la consulta en curso de inmediato; si
        // no (sigue en cola, o corre en otra réplica), la bandera durable ya persistida es lo que
        // hace que FullAnalysisOrchestrator.RunAsync la vea y cancele sin llegar a trabajar.
        cancellationSignal.RequestCancellation(jobId);
    }

    public Task<AnalysisJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        jobs.GetAsync(jobId, cancellationToken);
}
