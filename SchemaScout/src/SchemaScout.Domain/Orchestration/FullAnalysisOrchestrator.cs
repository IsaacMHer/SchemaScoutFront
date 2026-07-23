using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Puerto driving: ejecuta el trabajo de un <see cref="AnalysisJob"/> ya en cola (ADR-013). Lo
/// invoca el worker de infraestructura tras desencolar un <see cref="AnalysisJobRequest"/>.
/// </summary>
public interface IFullAnalysisRunner
{
    Task RunAsync(Guid jobId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Encadena captura de snapshot + inferencia como una sola unidad de trabajo de larga duración
/// (ADR-013, ~20 min). Reintenta con backoff exponencial SOLO los fallos que
/// <see cref="IFailureClassifier"/> marca como <see cref="FailureKind.Transient"/> — nunca los de
/// permisos ni ningún otro; reporta progreso en tiempo real vía <see cref="IAnalysisProgressPublisher"/>
/// con checkpoints throttled en <see cref="IAnalysisJobRepository"/>; respeta la cancelación real
/// hasta el driver de base de datos, porque el token que recibe <see cref="RunAsync"/> (vía el
/// registro de <c>IAnalysisJobCancellationSignal</c> en el llamador) es exactamente el token que
/// <c>ISchemaIntrospector</c>/<c>IRelationshipInferenceEngine</c> propagan a sus consultas.
/// </summary>
public sealed class FullAnalysisOrchestrator(
    IAnalysisJobRepository jobs,
    IDataSourceRepository dataSources,
    ISchemaIntrospectorResolver introspectors,
    ISnapshotRepository snapshotRepository,
    IRelationshipInferenceEngine inferenceEngine,
    IInferenceRepository inferenceRepository,
    IAnalysisProgressPublisher publisher,
    IFailureClassifier classifier,
    TimeProvider clock,
    Action<Guid, Exception>? onProgressReportingError = null) : IFullAnalysisRunner
{
    private static readonly TimeSpan ProgressPersistInterval = TimeSpan.FromSeconds(3);

    private readonly RetryExecutor _retry = new(classifier);

    public async Task RunAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El job {jobId} no existe.");

        if (job.Status != AnalysisJobStatus.Queued)
        {
            // Entrega duplicada (carrera con la recuperación tras un reinicio) o el job ya se
            // resolvió por otra vía: no hay nada seguro que hacer salvo no tocarlo de nuevo.
            return;
        }

        if (job.CancellationRequested)
        {
            job.Cancel(clock.GetUtcNow());
            await jobs.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(job, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        var lastPersisted = DateTimeOffset.MinValue;

        async Task ReportAsync(AnalysisJobPhase phase, int completed, int total, string? detail, CancellationToken _)
        {
            var percent = total <= 0 ? 0 : Math.Clamp(100.0 * completed / total, 0, 100);
            job.ReportProgress(phase, percent, detail);

            var now = clock.GetUtcNow();
            if (now - lastPersisted >= ProgressPersistInterval)
            {
                lastPersisted = now;
                await TrySideEffectAsync(() => jobs.SaveAsync(job, CancellationToken.None), job).ConfigureAwait(false);
            }

            await TrySideEffectAsync(() => PublishAsync(job, CancellationToken.None), job).ConfigureAwait(false);
        }

        async Task OnRetryAsync(int attempt, TimeSpan delay, Exception ex)
        {
            var reason = $"Reintentando tras fallo transitorio (intento {attempt + 1}/{job.Options.Retry.MaxAttempts} en {delay.TotalSeconds:0}s): {ex.Message}";
            job.RecordRetry(attempt + 1, reason);
            await TrySideEffectAsync(() => jobs.SaveAsync(job, CancellationToken.None), job).ConfigureAwait(false);
            await TrySideEffectAsync(() => PublishAsync(job, CancellationToken.None), job).ConfigureAwait(false);
        }

        try
        {
            var dataSource = await dataSources.GetAsync(job.DataSourceId, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"La fuente {job.DataSourceId} no existe.");

            job.Start(clock.GetUtcNow());
            await jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);
            await PublishAsync(job, cancellationToken).ConfigureAwait(false);

            var dataSourceRef = new DataSourceRef(dataSource.Id, dataSource.Engine);
            var introspector = introspectors.Resolve(dataSource.Engine);

            SchemaSnapshot snapshot;
            Guid snapshotId;

            if (job.Phase == AnalysisJobPhase.Inference && job.SnapshotId is { } existingSnapshotId)
            {
                // Interrupción previa: el snapshot ya se había completado y persistido, no hace
                // falta recapturarlo — solo rehidratarlo para alimentar la fase de inferencia.
                snapshotId = existingSnapshotId;
                snapshot = await snapshotRepository.GetAsync(existingSnapshotId, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException(
                        $"El job {job.Id} apunta al snapshot {existingSnapshotId}, que ya no existe.");
            }
            else
            {
                await using (var snapshotProgress = new LatestValueProgressPump<IntrospectionProgress>(
                    (value, ct) => ReportAsync(AnalysisJobPhase.Snapshot, value.Completed, value.Total, value.Stage, ct),
                    ex => onProgressReportingError?.Invoke(job.Id, ex),
                    cancellationToken))
                {
                    snapshot = await _retry.ExecuteAsync(
                        (_, ct) => introspector.CaptureSnapshotAsync(dataSourceRef, job.Options.Introspection, snapshotProgress, ct),
                        job.Options.Retry,
                        OnRetryAsync,
                        cancellationToken).ConfigureAwait(false);
                }

                snapshotId = await _retry.ExecuteAsync(
                    (_, ct) => snapshotRepository.SaveAsync(snapshot, ct),
                    job.Options.Retry,
                    OnRetryAsync,
                    cancellationToken).ConfigureAwait(false);

                job.CompleteSnapshotPhase(snapshotId);
                await jobs.SaveAsync(job, cancellationToken).ConfigureAwait(false);
                await PublishAsync(job, cancellationToken).ConfigureAwait(false);
            }

            InferenceRun run;
            await using (var inferenceProgress = new LatestValueProgressPump<InferenceProgress>(
                (value, ct) => ReportAsync(AnalysisJobPhase.Inference, value.Completed, value.Total, value.Detail ?? value.Stage, ct),
                ex => onProgressReportingError?.Invoke(job.Id, ex),
                cancellationToken))
            {
                run = await _retry.ExecuteAsync(
                    (_, ct) => inferenceEngine.InferAsync(snapshot, job.Options.Inference, inferenceProgress, ct),
                    job.Options.Retry,
                    OnRetryAsync,
                    cancellationToken).ConfigureAwait(false);
            }

            var runId = await _retry.ExecuteAsync(
                (_, ct) => inferenceRepository.SaveAsync(snapshotId, run, ct),
                job.Options.Retry,
                OnRetryAsync,
                cancellationToken).ConfigureAwait(false);

            job.Complete(runId, clock.GetUtcNow());
            await jobs.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            job.Cancel(clock.GetUtcNow());
            await jobs.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(job, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var kind = classifier.Classify(ex);
            job.Fail(BuildErrorMessage(ex, kind), kind, clock.GetUtcNow());
            await jobs.SaveAsync(job, CancellationToken.None).ConfigureAwait(false);
            await PublishAsync(job, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private Task PublishAsync(AnalysisJob job, CancellationToken cancellationToken) => publisher.PublishAsync(
        new AnalysisJobProgressUpdate(job.Id, job.Status, job.Phase, job.ProgressPercent, job.ProgressMessage, job.Attempt),
        cancellationToken);

    private async Task TrySideEffectAsync(Func<Task> action, AnalysisJob job)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            onProgressReportingError?.Invoke(job.Id, ex);
        }
    }

    private static string BuildErrorMessage(Exception ex, FailureKind kind) => kind switch
    {
        FailureKind.Permission => $"Fallo de permisos, no se reintenta: {ex.Message}",
        FailureKind.Transient => $"Fallo de red tras agotar los reintentos: {ex.Message}",
        _ => $"Fallo no recuperable: {ex.Message}"
    };
}
