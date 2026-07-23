using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration;

/// <summary>Estado del ciclo de vida de un <see cref="AnalysisJob"/> (ADR-013).</summary>
public enum AnalysisJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

/// <summary>Fase activa de un job en ejecución. Snapshot siempre precede a inferencia.</summary>
public enum AnalysisJobPhase
{
    Snapshot,
    Inference
}

/// <summary>
/// Backoff exponencial acotado. Se aplica SOLO a fallos que <see cref="IFailureClassifier"/>
/// clasifica como <see cref="FailureKind.Transient"/> — nunca a permisos ni a cualquier otro error
/// (ADR-013).
/// </summary>
public sealed record RetryPolicy
{
    public int MaxAttempts { get; init; } = 4;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(5);
    public double BackoffMultiplier { get; init; } = 2.0;
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(2);

    public static RetryPolicy Default { get; } = new();
}

/// <summary>Opciones completas de un análisis: cada fase delega en las opciones ya existentes de su puerto.</summary>
public sealed record FullAnalysisOptions
{
    public IntrospectionOptions Introspection { get; init; } = IntrospectionOptions.Default;
    public InferenceOptions Inference { get; init; } = InferenceOptions.Default;
    public RetryPolicy Retry { get; init; } = RetryPolicy.Default;

    public static FullAnalysisOptions Default { get; } = new();
}

/// <summary>
/// Agregado raíz de un job de análisis completo (ADR-013): encadena captura de snapshot +
/// inferencia como una sola unidad de trabajo de larga duración (~20 min). La invariante que
/// protege son las transiciones de estado (nunca hacia atrás desde un estado terminal) y que el
/// resultado de cada fase (<see cref="SnapshotId"/>/<see cref="InferenceRunId"/>) se fija una única
/// vez, exactamente al completarla.
/// </summary>
public sealed class AnalysisJob
{
    private AnalysisJob(
        Guid id,
        Guid dataSourceId,
        FullAnalysisOptions options,
        AnalysisJobStatus status,
        AnalysisJobPhase? phase,
        double progressPercent,
        string? progressMessage,
        Guid? snapshotId,
        Guid? inferenceRunId,
        DateTimeOffset requestedAt,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        bool cancellationRequested,
        DateTimeOffset? cancellationRequestedAt,
        int attempt,
        string? lastError,
        FailureKind? lastErrorKind)
    {
        Id = id;
        DataSourceId = dataSourceId;
        Options = options;
        Status = status;
        Phase = phase;
        ProgressPercent = progressPercent;
        ProgressMessage = progressMessage;
        SnapshotId = snapshotId;
        InferenceRunId = inferenceRunId;
        RequestedAt = requestedAt;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        CancellationRequested = cancellationRequested;
        CancellationRequestedAt = cancellationRequestedAt;
        Attempt = attempt;
        LastError = lastError;
        LastErrorKind = lastErrorKind;
    }

    public Guid Id { get; }
    public Guid DataSourceId { get; }
    public FullAnalysisOptions Options { get; }
    public AnalysisJobStatus Status { get; private set; }
    public AnalysisJobPhase? Phase { get; private set; }

    /// <summary>Porcentaje DENTRO de la fase activa (0..100); no es una ponderación global del job.</summary>
    public double ProgressPercent { get; private set; }
    public string? ProgressMessage { get; private set; }

    public Guid? SnapshotId { get; private set; }
    public Guid? InferenceRunId { get; private set; }

    public DateTimeOffset RequestedAt { get; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>
    /// Bandera durable de cancelación (sobrevive un reinicio). El aborto real de la consulta en
    /// curso lo hace <see cref="IAnalysisJobCancellationSignal"/> en el proceso que ejecuta el job.
    /// </summary>
    public bool CancellationRequested { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }

    /// <summary>Intentos de la fase activa; se resetea a 0 al empezar cada fase.</summary>
    public int Attempt { get; private set; }
    public string? LastError { get; private set; }
    public FailureKind? LastErrorKind { get; private set; }

    public static AnalysisJob Submit(Guid id, Guid dataSourceId, FullAnalysisOptions options, DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new AnalysisJob(
            id, dataSourceId, options, AnalysisJobStatus.Queued, phase: null, progressPercent: 0, progressMessage: null,
            snapshotId: null, inferenceRunId: null, requestedAt, startedAt: null, finishedAt: null,
            cancellationRequested: false, cancellationRequestedAt: null, attempt: 0, lastError: null, lastErrorKind: null);
    }

    /// <summary>Reconstruye un job desde el estado persistido. No revalida invariantes: ya se validaron al escribirlo.</summary>
    public static AnalysisJob Rehydrate(
        Guid id, Guid dataSourceId, FullAnalysisOptions options, AnalysisJobStatus status, AnalysisJobPhase? phase,
        double progressPercent, string? progressMessage, Guid? snapshotId, Guid? inferenceRunId,
        DateTimeOffset requestedAt, DateTimeOffset? startedAt, DateTimeOffset? finishedAt,
        bool cancellationRequested, DateTimeOffset? cancellationRequestedAt, int attempt,
        string? lastError, FailureKind? lastErrorKind) =>
        new(id, dataSourceId, options, status, phase, progressPercent, progressMessage, snapshotId, inferenceRunId,
            requestedAt, startedAt, finishedAt, cancellationRequested, cancellationRequestedAt, attempt, lastError, lastErrorKind);

    /// <summary>
    /// Arranca la ejecución. La primera vez fija la fase en <see cref="AnalysisJobPhase.Snapshot"/>;
    /// tras una interrupción, <see cref="Phase"/> ya trae la fase en la que iba (
    /// <see cref="RequeueAfterInterruption"/> la conserva) y esta llamada no la toca.
    /// </summary>
    /// <exception cref="DomainConflictException">El job no está en cola.</exception>
    public void Start(DateTimeOffset now)
    {
        RequireStatus(AnalysisJobStatus.Queued);
        Status = AnalysisJobStatus.Running;
        Phase ??= AnalysisJobPhase.Snapshot;
        Attempt = 0;
        ProgressPercent = 0;
        ProgressMessage = null;
        StartedAt ??= now;
    }

    /// <exception cref="DomainConflictException">El job no está en ejecución.</exception>
    public void ReportProgress(AnalysisJobPhase phase, double percent, string? message)
    {
        RequireStatus(AnalysisJobStatus.Running);
        Phase = phase;
        ProgressPercent = Math.Clamp(percent, 0, 100);
        ProgressMessage = message;
    }

    /// <summary>Registra un reintento transitorio: el intento avanza y el motivo queda visible en <see cref="ProgressMessage"/>.</summary>
    /// <exception cref="DomainConflictException">El job no está en ejecución.</exception>
    public void RecordRetry(int attempt, string reason)
    {
        RequireStatus(AnalysisJobStatus.Running);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Attempt = attempt;
        ProgressMessage = reason;
    }

    /// <summary>La fase de snapshot terminó: fija su resultado y pasa a inferencia.</summary>
    /// <exception cref="DomainConflictException">El job no está en ejecución o no está en la fase de snapshot.</exception>
    public void CompleteSnapshotPhase(Guid snapshotId)
    {
        RequireStatus(AnalysisJobStatus.Running);
        RequirePhase(AnalysisJobPhase.Snapshot);
        SnapshotId = snapshotId;
        Phase = AnalysisJobPhase.Inference;
        Attempt = 0;
        ProgressPercent = 0;
        ProgressMessage = null;
    }

    /// <summary>
    /// La fase de inferencia terminó: el job queda completo. La fase activa y el mensaje de
    /// progreso se limpian: dejar 'inference'/'scoring' congelados junto a Completed describía un
    /// job a medio correr que en realidad ya terminó (ambas fases concluyeron: no hay fase activa).
    /// </summary>
    /// <exception cref="DomainConflictException">El job no está en ejecución o no está en la fase de inferencia.</exception>
    public void Complete(Guid inferenceRunId, DateTimeOffset now)
    {
        RequireStatus(AnalysisJobStatus.Running);
        RequirePhase(AnalysisJobPhase.Inference);
        InferenceRunId = inferenceRunId;
        Status = AnalysisJobStatus.Completed;
        Phase = null;
        ProgressPercent = 100;
        ProgressMessage = null;
        FinishedAt = now;
    }

    /// <summary>
    /// Terminal, sin reintento posible: el llamador ya decidió (cap de intentos o clasificación no
    /// transitoria) que no aplica. <see cref="Phase"/> se conserva a propósito — documenta en qué
    /// fase murió el job — pero el mensaje de progreso en curso se limpia:
    /// <see cref="LastError"/> es la fuente del motivo, no un "scoring" congelado.
    /// </summary>
    /// <exception cref="DomainConflictException">El job ya está en un estado terminal.</exception>
    public void Fail(string error, FailureKind kind, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        RequireNotTerminal();
        Status = AnalysisJobStatus.Failed;
        ProgressMessage = null;
        LastError = error;
        LastErrorKind = kind;
        FinishedAt = now;
    }

    /// <summary>Igual que <see cref="Fail"/>: conserva <see cref="Phase"/> (dónde se detuvo) y limpia el mensaje en curso.</summary>
    /// <exception cref="DomainConflictException">El job ya está en un estado terminal.</exception>
    public void Cancel(DateTimeOffset now)
    {
        RequireNotTerminal();
        Status = AnalysisJobStatus.Cancelled;
        ProgressMessage = null;
        FinishedAt = now;
    }

    /// <summary>
    /// Solicitud de cancelación desde la UI. Solo fija la bandera durable — el aborto real de la
    /// consulta en curso pasa por <see cref="IAnalysisJobCancellationSignal"/> en el proceso que
    /// ejecuta el job.
    /// </summary>
    /// <exception cref="DomainConflictException">El job ya está en un estado terminal.</exception>
    public void RequestCancellation(DateTimeOffset now)
    {
        RequireNotTerminal();
        CancellationRequested = true;
        CancellationRequestedAt = now;
    }

    /// <summary>
    /// El proceso murió con el job en <see cref="AnalysisJobStatus.Running"/>: ni snapshot ni
    /// inferencia tienen checkpoints internos (§6.1/§6.2 arquitectura — se producen completos o no
    /// se producen), así que no hay forma segura de reanudar a mitad de una fase. Vuelve a la cola
    /// conservando <see cref="Phase"/>: si ya había completado el snapshot, el reintento solo repite
    /// la inferencia, no la captura entera.
    /// </summary>
    /// <exception cref="DomainConflictException">El job no estaba en ejecución.</exception>
    public void RequeueAfterInterruption(DateTimeOffset now, string reason)
    {
        RequireStatus(AnalysisJobStatus.Running);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Status = AnalysisJobStatus.Queued;
        LastError = reason;
        LastErrorKind = FailureKind.Transient;
        StartedAt = null;
    }

    private void RequireStatus(AnalysisJobStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainConflictException($"El job {Id} está en estado '{Status}', se esperaba '{expected}'.");
        }
    }

    private void RequirePhase(AnalysisJobPhase expected)
    {
        if (Phase != expected)
        {
            throw new DomainConflictException($"El job {Id} está en fase '{Phase}', se esperaba '{expected}'.");
        }
    }

    private void RequireNotTerminal()
    {
        if (Status is AnalysisJobStatus.Completed or AnalysisJobStatus.Failed or AnalysisJobStatus.Cancelled)
        {
            throw new DomainConflictException($"El job {Id} ya está en un estado terminal ('{Status}').");
        }
    }
}
