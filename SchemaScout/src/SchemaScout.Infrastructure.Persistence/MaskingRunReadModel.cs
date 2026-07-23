using Dapper;
using Npgsql;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Read model de listado/detalle de runs de masking (ADR-010, §5 arquitectura): SQL directo, no pasa
/// por <see cref="MaskingRunStore"/> (ese rehidrata el agregado completo, reservado al motor y al
/// servicio de sometimiento).
/// </summary>
public sealed class MaskingRunReadModel(NpgsqlDataSource dataSource)
{
    private const string RunColumns = """
        id AS "Id", policy_id AS "PolicyId", snapshot_id AS "SnapshotId", target_id AS "TargetId",
        sink_kind AS "SinkKind", requested_at AS "RequestedAt", started_at AS "StartedAt",
        finished_at AS "FinishedAt", rows_processed AS "RowsProcessed", status AS "Status",
        error_detail AS "ErrorDetail", cancellation_requested AS "CancellationRequested"
        """;

    public async Task<IReadOnlyList<MaskingRunRow>> ListByPolicyAsync(Guid policyId, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {RunColumns} FROM masking_run WHERE policy_id = @PolicyId ORDER BY requested_at DESC";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<MaskingRunRow>(
            new CommandDefinition(sql, new { PolicyId = policyId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<IReadOnlyList<MaskingRunTableRow>> ListTablesAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT schema_name AS "SchemaName", table_name AS "TableName", status AS "Status",
                   rows_processed AS "RowsProcessed", invalid_values AS "InvalidValues",
                   started_at AS "StartedAt", finished_at AS "FinishedAt", error_detail AS "ErrorDetail"
            FROM masking_run_table WHERE run_id = @RunId ORDER BY schema_name, table_name
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<MaskingRunTableRow>(
            new CommandDefinition(sql, new { RunId = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }
}

/// <summary>Row posicional de Dapper: tipos EXACTOS del reader (timestamptz → DateTime UTC) —
/// ver el comentario de <see cref="SnapshotSummaryRow"/>.</summary>
public sealed record MaskingRunRow(
    Guid Id, Guid PolicyId, Guid SnapshotId, Guid TargetId, string SinkKind, DateTime RequestedAt,
    DateTime? StartedAt, DateTime? FinishedAt, long RowsProcessed, string Status, string? ErrorDetail,
    bool CancellationRequested);

public sealed record MaskingRunTableRow(
    string SchemaName, string TableName, string Status, long RowsProcessed, long InvalidValues,
    DateTime? StartedAt, DateTime? FinishedAt, string? ErrorDetail);
