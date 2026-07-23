using Dapper;
using Npgsql;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Read model de listado de jobs de análisis (ADR-010, §5 arquitectura): SQL directo, no pasa por
/// <c>IAnalysisJobRepository</c> (ese rehidrata el agregado completo, reservado a las transiciones
/// de estado que <c>AnalysisJobWorker</c>/<c>IAnalysisJobSubmissionService</c> ya cubren).
/// </summary>
public sealed class AnalysisJobReadModel(NpgsqlDataSource dataSource)
{
    private const string SelectColumns = """
        id AS "Id", data_source_id AS "DataSourceId", status AS "Status", phase AS "Phase",
        progress_percent AS "ProgressPercent", progress_message AS "ProgressMessage",
        snapshot_id AS "SnapshotId", inference_run_id AS "InferenceRunId",
        requested_at AS "RequestedAt", started_at AS "StartedAt", finished_at AS "FinishedAt",
        cancellation_requested AS "CancellationRequested", attempt AS "Attempt",
        last_error AS "LastError", last_error_kind AS "LastErrorKind"
        """;

    public async Task<IReadOnlyList<AnalysisJobRow>> ListByDataSourceAsync(
        Guid dataSourceId, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM analysis_job WHERE data_source_id = @DataSourceId ORDER BY requested_at DESC";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<AnalysisJobRow>(
            new CommandDefinition(sql, new { DataSourceId = dataSourceId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }
}

/// <summary>Row posicional de Dapper: tipos EXACTOS del reader (timestamptz → DateTime UTC,
/// real → float) — ver el comentario de <see cref="SnapshotSummaryRow"/>.</summary>
public sealed record AnalysisJobRow(
    Guid Id, Guid DataSourceId, string Status, string? Phase, float ProgressPercent, string? ProgressMessage,
    Guid? SnapshotId, Guid? InferenceRunId, DateTime RequestedAt, DateTime? StartedAt,
    DateTime? FinishedAt, bool CancellationRequested, int Attempt, string? LastError, string? LastErrorKind);
