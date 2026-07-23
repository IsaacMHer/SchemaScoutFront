using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Ciclo de vida de un run de enmascaramiento (ADR-014 §E, mirror de <c>masking_run.status</c>).</summary>
public enum MaskingRunStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

/// <summary>
/// Agregado raíz de un run de enmascaramiento (ADR-014). A diferencia de <c>AnalysisJob</c>
/// (ADR-013), cuyas fases no tienen checkpoints internos, un <see cref="MaskingRun"/> SÍ los tiene —
/// a nivel de tabla, en <see cref="MaskingRunTableState"/> — así que una interrupción no exige
/// volver a <see cref="MaskingRunStatus.Queued"/>: el run puede seguir <see cref="MaskingRunStatus.Running"/>
/// y el motor retoma cada tabla desde su <c>last_key</c> (§E). La invariante central: la política y
/// el snapshot quedan FIJADOS por id al someter el run (pinning, §E) — ambos son inmutables una vez
/// referenciados (una <c>MaskingPolicy</c> activa nunca se edita; un <c>SchemaSnapshot</c> nunca
/// cambia), así que releer <see cref="PolicyId"/>/<see cref="SnapshotId"/> por id en cualquier
/// momento del run reproduce siempre el mismo plan — sin necesidad de serializar el plan resuelto
/// aparte.
/// </summary>
public sealed class MaskingRun
{
    private MaskingRun(
        Guid id,
        Guid policyId,
        Guid snapshotId,
        Guid targetId,
        MaskedSinkKind sinkKind,
        IReadOnlyDictionary<Guid, int> schemeVersionsByDomain,
        IReadOnlyDictionary<Guid, int> keyVersionsByDomain,
        IReadOnlyDictionary<string, string> sinkOptions,
        MaskingRunStatus status,
        long rowsProcessed,
        DateTimeOffset requestedAt,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        bool cancellationRequested,
        DateTimeOffset? cancellationRequestedAt,
        string? errorDetail)
    {
        Id = id;
        PolicyId = policyId;
        SnapshotId = snapshotId;
        TargetId = targetId;
        SinkKind = sinkKind;
        SchemeVersionsByDomain = schemeVersionsByDomain;
        KeyVersionsByDomain = keyVersionsByDomain;
        SinkOptions = sinkOptions;
        Status = status;
        RowsProcessed = rowsProcessed;
        RequestedAt = requestedAt;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        CancellationRequested = cancellationRequested;
        CancellationRequestedAt = cancellationRequestedAt;
        ErrorDetail = errorDetail;
    }

    public Guid Id { get; }
    public Guid PolicyId { get; }
    public Guid SnapshotId { get; }
    public Guid TargetId { get; }
    public MaskedSinkKind SinkKind { get; }

    /// <summary>Fotografía de los scheme_version efectivos por dominio (IdentityDomain.Id → scheme_version), para auditoría (R11).</summary>
    public IReadOnlyDictionary<Guid, int> SchemeVersionsByDomain { get; }

    /// <summary>Mapa dominio → key_version fijado al arrancar el run (masking-engine.md §5.3/§8.4); hoy espejo de <see cref="SchemeVersionsByDomain"/> hasta que exista rotación de clave independiente del esquema.</summary>
    public IReadOnlyDictionary<Guid, int> KeyVersionsByDomain { get; }

    public IReadOnlyDictionary<string, string> SinkOptions { get; }

    public MaskingRunStatus Status { get; private set; }
    public long RowsProcessed { get; private set; }

    public DateTimeOffset RequestedAt { get; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    public bool CancellationRequested { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }

    public string? ErrorDetail { get; private set; }

    public static MaskingRun Submit(
        Guid id,
        Guid policyId,
        Guid snapshotId,
        Guid targetId,
        MaskedSinkKind sinkKind,
        IReadOnlyDictionary<Guid, int> schemeVersionsByDomain,
        IReadOnlyDictionary<Guid, int> keyVersionsByDomain,
        IReadOnlyDictionary<string, string> sinkOptions,
        DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(schemeVersionsByDomain);
        ArgumentNullException.ThrowIfNull(keyVersionsByDomain);
        ArgumentNullException.ThrowIfNull(sinkOptions);

        return new MaskingRun(
            id, policyId, snapshotId, targetId, sinkKind, schemeVersionsByDomain, keyVersionsByDomain, sinkOptions,
            MaskingRunStatus.Queued, rowsProcessed: 0, requestedAt, startedAt: null, finishedAt: null,
            cancellationRequested: false, cancellationRequestedAt: null, errorDetail: null);
    }

    /// <summary>Reconstruye un run ya persistido. No revalida invariantes: ya se validaron al escribirlo.</summary>
    public static MaskingRun Rehydrate(
        Guid id, Guid policyId, Guid snapshotId, Guid targetId, MaskedSinkKind sinkKind,
        IReadOnlyDictionary<Guid, int> schemeVersionsByDomain, IReadOnlyDictionary<Guid, int> keyVersionsByDomain,
        IReadOnlyDictionary<string, string> sinkOptions, MaskingRunStatus status, long rowsProcessed,
        DateTimeOffset requestedAt, DateTimeOffset? startedAt, DateTimeOffset? finishedAt,
        bool cancellationRequested, DateTimeOffset? cancellationRequestedAt, string? errorDetail) =>
        new(id, policyId, snapshotId, targetId, sinkKind, schemeVersionsByDomain, keyVersionsByDomain, sinkOptions,
            status, rowsProcessed, requestedAt, startedAt, finishedAt, cancellationRequested, cancellationRequestedAt, errorDetail);

    /// <exception cref="DomainConflictException">El run no está en cola.</exception>
    public void Start(DateTimeOffset now)
    {
        RequireStatus(MaskingRunStatus.Queued);
        Status = MaskingRunStatus.Running;
        StartedAt ??= now;
    }

    public void SetRowsProcessed(long rowsProcessed)
    {
        RequireStatus(MaskingRunStatus.Running);
        RowsProcessed = rowsProcessed;
    }

    /// <exception cref="DomainConflictException">El run no está en ejecución.</exception>
    public void Complete(DateTimeOffset now)
    {
        RequireStatus(MaskingRunStatus.Running);
        Status = MaskingRunStatus.Completed;
        FinishedAt = now;
    }

    /// <summary>Terminal, sin reintento automático: <see cref="Resume"/> es un comando explícito del usuario.</summary>
    /// <exception cref="DomainConflictException">El run ya está en un estado terminal.</exception>
    public void Fail(string error, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        RequireNotTerminal();
        Status = MaskingRunStatus.Failed;
        ErrorDetail = error;
        FinishedAt = now;
    }

    /// <exception cref="DomainConflictException">El run ya está en un estado terminal.</exception>
    public void Cancel(DateTimeOffset now)
    {
        RequireNotTerminal();
        Status = MaskingRunStatus.Cancelled;
        FinishedAt = now;
    }

    /// <exception cref="DomainConflictException">El run ya está en un estado terminal.</exception>
    public void RequestCancellation(DateTimeOffset now)
    {
        RequireNotTerminal();
        CancellationRequested = true;
        CancellationRequestedAt = now;
    }

    /// <summary>
    /// Comando explícito <c>ResumeMaskingRun</c> (§E): <c>failed → queued</c>, nunca automático. Las
    /// tablas ya <c>done</c> se saltan y la tabla en curso retoma desde su <c>last_key</c> — eso lo
    /// decide el motor con <see cref="MaskingRunTableState"/>, no este agregado.
    /// </summary>
    /// <exception cref="DomainConflictException">El run no está en Failed.</exception>
    public void Resume(DateTimeOffset now)
    {
        RequireStatus(MaskingRunStatus.Failed);
        Status = MaskingRunStatus.Queued;
        ErrorDetail = null;
        FinishedAt = null;
        CancellationRequested = false;
        CancellationRequestedAt = null;
    }

    private void RequireStatus(MaskingRunStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainConflictException($"El run {Id} está en estado '{Status}', se esperaba '{expected}'.");
        }
    }

    private void RequireNotTerminal()
    {
        if (Status is MaskingRunStatus.Completed or MaskingRunStatus.Cancelled)
        {
            throw new DomainConflictException($"El run {Id} ya está en un estado terminal ('{Status}').");
        }
    }
}
