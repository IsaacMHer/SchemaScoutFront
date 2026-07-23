using System.Text.Json;
using Dapper;
using Npgsql;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IAnalysisJobRepository"/> sobre la tabla <c>analysis_job</c> (ADR-013).</summary>
public sealed class AnalysisJobRepository(NpgsqlDataSource dataSource) : IAnalysisJobRepository
{
    private static readonly JsonSerializerOptions OptionsJsonOptions = new();

    private const string SelectColumns = """
        id AS "Id", data_source_id AS "DataSourceId", status AS "Status", phase AS "Phase",
        progress_percent AS "ProgressPercent", progress_message AS "ProgressMessage",
        options::text AS "Options", snapshot_id AS "SnapshotId", inference_run_id AS "InferenceRunId",
        requested_at AS "RequestedAt", started_at AS "StartedAt", finished_at AS "FinishedAt",
        cancellation_requested AS "CancellationRequested", cancellation_requested_at AS "CancellationRequestedAt",
        attempt AS "Attempt", last_error AS "LastError", last_error_kind AS "LastErrorKind"
        """;

    public async Task SaveAsync(AnalysisJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        const string sql = $"""
            INSERT INTO analysis_job
                (id, data_source_id, status, phase, progress_percent, progress_message, options,
                 snapshot_id, inference_run_id, requested_at, started_at, finished_at,
                 cancellation_requested, cancellation_requested_at, attempt, last_error, last_error_kind)
            VALUES
                (@Id, @DataSourceId, @Status, @Phase, @ProgressPercent, @ProgressMessage, @Options::jsonb,
                 @SnapshotId, @InferenceRunId, @RequestedAt, @StartedAt, @FinishedAt,
                 @CancellationRequested, @CancellationRequestedAt, @Attempt, @LastError, @LastErrorKind)
            ON CONFLICT (id) DO UPDATE SET
                status = EXCLUDED.status,
                phase = EXCLUDED.phase,
                progress_percent = EXCLUDED.progress_percent,
                progress_message = EXCLUDED.progress_message,
                snapshot_id = EXCLUDED.snapshot_id,
                inference_run_id = EXCLUDED.inference_run_id,
                started_at = EXCLUDED.started_at,
                finished_at = EXCLUDED.finished_at,
                cancellation_requested = EXCLUDED.cancellation_requested,
                cancellation_requested_at = EXCLUDED.cancellation_requested_at,
                attempt = EXCLUDED.attempt,
                last_error = EXCLUDED.last_error,
                last_error_kind = EXCLUDED.last_error_kind
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(job), cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    public async Task<AnalysisJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM analysis_job WHERE id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<AnalysisJobRow>(
            new CommandDefinition(sql, new { Id = jobId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<AnalysisJob>> ListInterruptedAsync(CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM analysis_job WHERE status = 'running'";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<AnalysisJobRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    private static object ToParameters(AnalysisJob job) => new
    {
        job.Id,
        job.DataSourceId,
        Status = ToStatusString(job.Status),
        Phase = job.Phase is { } phase ? ToPhaseString(phase) : null,
        job.ProgressPercent,
        job.ProgressMessage,
        Options = JsonSerializer.Serialize(job.Options, OptionsJsonOptions),
        job.SnapshotId,
        job.InferenceRunId,
        job.RequestedAt,
        job.StartedAt,
        job.FinishedAt,
        job.CancellationRequested,
        job.CancellationRequestedAt,
        job.Attempt,
        job.LastError,
        LastErrorKind = job.LastErrorKind is { } kind ? ToFailureKindString(kind) : null
    };

    /// <summary>
    /// Reconstrucción directa desde el estado persistido, no por reproducción de transiciones: con
    /// cinco estados y payloads distintos por fase, replicar la secuencia exacta de llamadas que
    /// produjo el registro sería más frágil que confiar en <see cref="AnalysisJob.Rehydrate"/>, que
    /// documenta explícitamente que no revalida invariantes (ya se validaron al escribirlo).
    /// </summary>
    private static AnalysisJob Rehydrate(AnalysisJobRow row)
    {
        var options = JsonSerializer.Deserialize<FullAnalysisOptions>(row.Options, OptionsJsonOptions)
            ?? throw new InvalidOperationException($"analysis_job.options ilegible para el job {row.Id}.");

        return AnalysisJob.Rehydrate(
            row.Id,
            row.DataSourceId,
            options,
            ToStatus(row.Status),
            row.Phase is null ? null : ToPhase(row.Phase),
            row.ProgressPercent,
            row.ProgressMessage,
            row.SnapshotId,
            row.InferenceRunId,
            row.RequestedAt,
            row.StartedAt,
            row.FinishedAt,
            row.CancellationRequested,
            row.CancellationRequestedAt,
            row.Attempt,
            row.LastError,
            row.LastErrorKind is null ? null : ToFailureKind(row.LastErrorKind));
    }

    private static string ToStatusString(AnalysisJobStatus status) => status switch
    {
        AnalysisJobStatus.Queued => "queued",
        AnalysisJobStatus.Running => "running",
        AnalysisJobStatus.Completed => "completed",
        AnalysisJobStatus.Failed => "failed",
        AnalysisJobStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static AnalysisJobStatus ToStatus(string status) => status switch
    {
        "queued" => AnalysisJobStatus.Queued,
        "running" => AnalysisJobStatus.Running,
        "completed" => AnalysisJobStatus.Completed,
        "failed" => AnalysisJobStatus.Failed,
        "cancelled" => AnalysisJobStatus.Cancelled,
        _ => throw new InvalidOperationException($"Status desconocido en analysis_job: '{status}'.")
    };

    private static string ToPhaseString(AnalysisJobPhase phase) => phase switch
    {
        AnalysisJobPhase.Snapshot => "snapshot",
        AnalysisJobPhase.Inference => "inference",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null)
    };

    private static AnalysisJobPhase ToPhase(string phase) => phase switch
    {
        "snapshot" => AnalysisJobPhase.Snapshot,
        "inference" => AnalysisJobPhase.Inference,
        _ => throw new InvalidOperationException($"Fase desconocida en analysis_job: '{phase}'.")
    };

    private static string ToFailureKindString(FailureKind kind) => kind switch
    {
        FailureKind.Transient => "transient",
        FailureKind.Permission => "permission",
        FailureKind.Permanent => "permanent",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private static FailureKind ToFailureKind(string kind) => kind switch
    {
        "transient" => FailureKind.Transient,
        "permission" => FailureKind.Permission,
        "permanent" => FailureKind.Permanent,
        _ => throw new InvalidOperationException($"Motivo de fallo desconocido en analysis_job: '{kind}'.")
    };

    private sealed class AnalysisJobRow
    {
        public Guid Id { get; init; }
        public Guid DataSourceId { get; init; }
        public string Status { get; init; } = string.Empty;
        public string? Phase { get; init; }
        public double ProgressPercent { get; init; }
        public string? ProgressMessage { get; init; }
        public string Options { get; init; } = "{}";
        public Guid? SnapshotId { get; init; }
        public Guid? InferenceRunId { get; init; }
        public DateTimeOffset RequestedAt { get; init; }
        public DateTimeOffset? StartedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public bool CancellationRequested { get; init; }
        public DateTimeOffset? CancellationRequestedAt { get; init; }
        public int Attempt { get; init; }
        public string? LastError { get; init; }
        public string? LastErrorKind { get; init; }
    }
}
