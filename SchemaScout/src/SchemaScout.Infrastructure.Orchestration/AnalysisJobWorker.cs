using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Orchestration;

/// <summary>
/// Cuántos jobs de análisis puede correr este proceso al mismo tiempo.
/// </summary>
public sealed class AnalysisWorkerOptions
{
    /// <summary>
    /// Default 1: <c>InferenceOptions.MaxCpuParallelism</c> reclama todos los cores disponibles por
    /// job (§6.2 arquitectura), así que correr varios a la vez los haría competir entre sí sin que
    /// nadie lo haya pedido explícitamente. Subirlo es una decisión de capacidad consciente.
    /// </summary>
    public int MaxConcurrentJobs { get; init; } = 1;
}

/// <summary>
/// Consume <see cref="IAnalysisJobQueue"/> y ejecuta cada job vía <see cref="IFullAnalysisRunner"/>
/// (ADR-013). Al arrancar, recupera los jobs que quedaron en <c>Running</c> cuando el proceso
/// anterior murió (<see cref="IAnalysisJobRepository.ListInterruptedAsync"/>) y los vuelve a
/// encolar: es lo que hace que el estado persistido en PostgreSQL realmente sobreviva un reinicio,
/// en vez de dejar jobs congelados para siempre en <c>Running</c>.
/// </summary>
public sealed class AnalysisJobWorker(
    IAnalysisJobQueue queue,
    IAnalysisJobRepository jobs,
    IAnalysisJobCancellationSignal cancellationSignal,
    IFullAnalysisRunner runner,
    TimeProvider clock,
    ILogger<AnalysisJobWorker> logger,
    AnalysisWorkerOptions? options = null) : BackgroundService
{
    private readonly AnalysisWorkerOptions _options = options ?? new AnalysisWorkerOptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverInterruptedJobsAsync(stoppingToken).ConfigureAwait(false);

        using var throttle = new SemaphoreSlim(_options.MaxConcurrentJobs);
        var running = new List<Task>();

        await foreach (var request in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await throttle.WaitAsync(stoppingToken).ConfigureAwait(false);
            running.RemoveAll(t => t.IsCompleted);
            running.Add(ProcessAsync(request, throttle, stoppingToken));
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task RecoverInterruptedJobsAsync(CancellationToken cancellationToken)
    {
        var interrupted = await jobs.ListInterruptedAsync(cancellationToken).ConfigureAwait(false);

        foreach (var job in interrupted)
        {
            job.RequeueAfterInterruption(clock.GetUtcNow(), "El proceso se reinició mientras el job estaba en ejecución.");
            await jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);
            await queue.EnqueueAsync(new AnalysisJobRequest(job.Id), cancellationToken).ConfigureAwait(false);

            logger.LogWarning(
                "Job de análisis {JobId} recuperado tras un reinicio; vuelve a la cola en la fase {Phase}.",
                job.Id, job.Phase);
        }
    }

    private async Task ProcessAsync(AnalysisJobRequest request, SemaphoreSlim throttle, CancellationToken hostStoppingToken)
    {
        try
        {
            // El registro es dueño de la disposición (Unregister la hace); no usar `using` aquí evita
            // un doble Dispose.
            var jobToken = cancellationSignal.Register(request.JobId, hostStoppingToken).Token;

            try
            {
                await runner.RunAsync(request.JobId, jobToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (hostStoppingToken.IsCancellationRequested)
            {
                // El host se está deteniendo: FullAnalysisOrchestrator ya dejó el job en un estado
                // consistente (Cancelled) antes de que esta excepción llegara hasta aquí.
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex, "El job de análisis {JobId} terminó con un error no controlado fuera de FullAnalysisOrchestrator.", request.JobId);
            }
            finally
            {
                cancellationSignal.Unregister(request.JobId);
            }
        }
        finally
        {
            throttle.Release();
        }
    }
}
