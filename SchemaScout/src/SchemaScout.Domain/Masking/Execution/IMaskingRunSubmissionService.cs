using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>
/// Petición de un run nuevo (ADR-014). La política debe estar Activa; snapshot y política quedan
/// fijados por id (pinning, §E). <c>AcknowledgeWarnings</c> reconoce advertencias de preflight (p.
/// ej. tabla grande sin clave, §B) para poder someter el run igualmente.
/// </summary>
public sealed record MaskingRunSubmission(
    Guid PolicyId,
    Guid SnapshotId,
    Guid TargetId,
    MaskedSinkKind SinkKind,
    IReadOnlyDictionary<string, string>? SinkOptions = null,
    bool AcknowledgeWarnings = false);

/// <summary>Puerto driving que expone la WebApi para someter y controlar runs de enmascaramiento (ADR-014).</summary>
public interface IMaskingRunSubmissionService
{
    /// <exception cref="MaskingRunPreflightFailedException">El preflight de integridad referencial encontró issues Blocking.</exception>
    /// <exception cref="MaskingRunPreflightWarningsException">Hay advertencias sin reconocer.</exception>
    Task<Guid> SubmitAsync(MaskingRunSubmission request, CancellationToken cancellationToken = default);

    /// <exception cref="KeyNotFoundException">El run no existe.</exception>
    /// <exception cref="DomainConflictException">El run ya está en un estado terminal.</exception>
    Task RequestCancellationAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Comando explícito <c>ResumeMaskingRun</c> (§E): <c>failed → queued</c>, nunca automático.</summary>
    /// <exception cref="KeyNotFoundException">El run no existe.</exception>
    /// <exception cref="DomainConflictException">El run no está en Failed.</exception>
    Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default);

    Task<MaskingRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);
}

/// <summary>Implementación directa: corre el preflight, arma el agregado y lo encola — la ejecución real vive en el motor.</summary>
public sealed class MaskingRunSubmissionService(
    IPolicyRepository policies,
    ISnapshotRepository snapshots,
    IMaskingRunStore store,
    IMaskingRunQueue queue,
    IMaskingRunCancellationSignal cancellationSignal,
    MaskingProviderCatalog providers,
    TimeProvider clock) : IMaskingRunSubmissionService
{
    public async Task<Guid> SubmitAsync(MaskingRunSubmission request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var policy = await policies.GetAsync(request.PolicyId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"La política {request.PolicyId} no existe.");

        if (policy.Status != MaskingPolicyStatus.Active)
        {
            throw new DomainConflictException(
                $"La política {policy.Id} no está Activa (está {policy.Status}): un run solo puede fijar una política Activa.");
        }

        var snapshot = await snapshots.GetAsync(request.SnapshotId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El snapshot {request.SnapshotId} no existe.");

        var issues = ReferentialIntegrityPreflight.Check(snapshot, policy, providers);
        var blocking = issues.Where(i => i.Severity == PreflightSeverity.Blocking).ToList();
        if (blocking.Count > 0)
        {
            throw new MaskingRunPreflightFailedException(blocking);
        }

        var warnings = issues.Where(i => i.Severity == PreflightSeverity.Warning).ToList();
        if (warnings.Count > 0 && !request.AcknowledgeWarnings)
        {
            throw new MaskingRunPreflightWarningsException(warnings);
        }

        var plan = MaskingRunPlanner.Plan(snapshot, policy);

        var run = MaskingRun.Submit(
            Guid.NewGuid(), request.PolicyId, request.SnapshotId, request.TargetId, request.SinkKind,
            plan.SchemeVersionsByDomain, plan.KeyVersionsByDomain,
            request.SinkOptions ?? new Dictionary<string, string>(), clock.GetUtcNow());

        await store.SaveAsync(run, cancellationToken).ConfigureAwait(false);
        await queue.EnqueueAsync(new MaskingRunRequest(run.Id), cancellationToken).ConfigureAwait(false);
        return run.Id;
    }

    public async Task RequestCancellationAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await store.GetAsync(runId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El run {runId} no existe.");

        run.RequestCancellation(clock.GetUtcNow());
        await store.SaveAsync(run, cancellationToken).ConfigureAwait(false);

        // Si se está ejecutando en este proceso esto aborta el lote en curso de inmediato; si no, la
        // bandera durable ya persistida es lo que hace que MaskingRunEngine.RunAsync la vea y cancele.
        cancellationSignal.RequestCancellation(runId);
    }

    public async Task ResumeAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await store.GetAsync(runId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El run {runId} no existe.");

        run.Resume(clock.GetUtcNow());
        await store.SaveAsync(run, cancellationToken).ConfigureAwait(false);
        await queue.EnqueueAsync(new MaskingRunRequest(run.Id), cancellationToken).ConfigureAwait(false);
    }

    public Task<MaskingRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) =>
        store.GetAsync(runId, cancellationToken);
}
