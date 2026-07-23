using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SchemaScout.Domain.Masking.Execution;

namespace SchemaScout.Infrastructure.MaskingExecution;

/// <summary>Cuántos runs de masking puede correr este proceso al mismo tiempo.</summary>
public sealed class MaskingWorkerOptions
{
    /// <summary>Default 1: el enmascarado paralelo por núcleos (ADR-014 §F) ya reclama toda la CPU disponible por run.</summary>
    public int MaxConcurrentRuns { get; init; } = 1;
}

/// <summary>
/// Consume <see cref="IMaskingRunQueue"/> y ejecuta cada run vía <see cref="IMaskingRunRunner"/>
/// (ADR-014 §F). A diferencia de <c>AnalysisJobWorker</c> (ADR-013), la recuperación tras un
/// reinicio NO transiciona el estado del run: un <see cref="MaskingRun"/> ya tiene checkpoints
/// internos por tabla (<see cref="MaskingRunTableState"/>), así que basta con re-encolarlo — el
/// motor retoma cada tabla desde su último <c>last_key</c> comprometido.
/// </summary>
public sealed class MaskingRunWorker(
    IMaskingRunQueue queue,
    IMaskingRunStore store,
    IMaskingRunCancellationSignal cancellationSignal,
    IMaskingRunRunner runner,
    ILogger<MaskingRunWorker> logger,
    MaskingWorkerOptions? options = null) : BackgroundService
{
    private readonly MaskingWorkerOptions _options = options ?? new MaskingWorkerOptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverInterruptedRunsAsync(stoppingToken).ConfigureAwait(false);

        using var throttle = new SemaphoreSlim(_options.MaxConcurrentRuns);
        var running = new List<Task>();

        await foreach (var request in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await throttle.WaitAsync(stoppingToken).ConfigureAwait(false);
            running.RemoveAll(t => t.IsCompleted);
            running.Add(ProcessAsync(request, throttle, stoppingToken));
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task RecoverInterruptedRunsAsync(CancellationToken cancellationToken)
    {
        var interrupted = await store.ListInterruptedAsync(cancellationToken).ConfigureAwait(false);

        foreach (var run in interrupted)
        {
            await queue.EnqueueAsync(new MaskingRunRequest(run.Id), cancellationToken).ConfigureAwait(false);
            logger.LogWarning(
                "Run de masking {RunId} recuperado tras un reinicio; se re-encola para retomar desde el último checkpoint por tabla.", run.Id);
        }
    }

    private async Task ProcessAsync(MaskingRunRequest request, SemaphoreSlim throttle, CancellationToken hostStoppingToken)
    {
        try
        {
            var runToken = cancellationSignal.Register(request.RunId, hostStoppingToken).Token;

            try
            {
                await runner.RunAsync(request.RunId, runToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (hostStoppingToken.IsCancellationRequested)
            {
                // El host se está deteniendo: MaskingRunEngine ya dejó el run en un estado consistente (Cancelled).
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "El run de masking {RunId} terminó con un error no controlado fuera de MaskingRunEngine.", request.RunId);
            }
            finally
            {
                cancellationSignal.Unregister(request.RunId);
            }
        }
        finally
        {
            throttle.Release();
        }
    }
}
