using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IMaskingRunStore"/> sobre <c>masking_run</c>/<c>masking_run_table</c> (ADR-014).</summary>
public sealed class MaskingRunStore(NpgsqlDataSource dataSource) : IMaskingRunStore
{
    private const string RunColumns = """
        id AS "Id", policy_id AS "PolicyId", snapshot_id AS "SnapshotId", target_id AS "TargetId",
        sink_kind AS "SinkKind", sink_descriptor::text AS "SinkOptions",
        scheme_versions::text AS "SchemeVersions", key_versions::text AS "KeyVersions",
        requested_at AS "RequestedAt", started_at AS "StartedAt", finished_at AS "FinishedAt",
        rows_processed AS "RowsProcessed", status AS "Status", error_detail AS "ErrorDetail",
        cancellation_requested AS "CancellationRequested", cancellation_requested_at AS "CancellationRequestedAt"
        """;

    private const string TableColumns = """
        run_id AS "RunId", schema_name AS "SchemaName", table_name AS "TableName", status AS "Status",
        ordering_key::text AS "OrderingKey", last_key::text AS "LastKey", rows_processed AS "RowsProcessed",
        invalid_values AS "InvalidValues", started_at AS "StartedAt", finished_at AS "FinishedAt", error_detail AS "ErrorDetail"
        """;

    public async Task SaveAsync(MaskingRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        const string sql = $"""
            INSERT INTO masking_run
                (id, policy_id, snapshot_id, target_id, sink_kind, sink_descriptor, scheme_versions, key_versions,
                 requested_at, started_at, finished_at, rows_processed, status, error_detail,
                 cancellation_requested, cancellation_requested_at)
            VALUES
                (@Id, @PolicyId, @SnapshotId, @TargetId, @SinkKind, @SinkOptions::jsonb, @SchemeVersions::jsonb, @KeyVersions::jsonb,
                 @RequestedAt, @StartedAt, @FinishedAt, @RowsProcessed, @Status, @ErrorDetail,
                 @CancellationRequested, @CancellationRequestedAt)
            ON CONFLICT (id) DO UPDATE SET
                started_at = EXCLUDED.started_at,
                finished_at = EXCLUDED.finished_at,
                rows_processed = EXCLUDED.rows_processed,
                status = EXCLUDED.status,
                error_detail = EXCLUDED.error_detail,
                cancellation_requested = EXCLUDED.cancellation_requested,
                cancellation_requested_at = EXCLUDED.cancellation_requested_at
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(run), cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<MaskingRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {RunColumns} FROM masking_run WHERE id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<MaskingRunRow>(
            new CommandDefinition(sql, new { Id = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<MaskingRun>> ListInterruptedAsync(CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {RunColumns} FROM masking_run WHERE status = 'running'";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<MaskingRunRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    public async Task SaveTableStateAsync(MaskingRunTableState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        const string sql = $"""
            INSERT INTO masking_run_table
                (run_id, schema_name, table_name, status, ordering_key, last_key, rows_processed, invalid_values,
                 started_at, finished_at, error_detail)
            VALUES
                (@RunId, @SchemaName, @TableName, @Status, @OrderingKey::jsonb, @LastKey::jsonb, @RowsProcessed, @InvalidValues,
                 @StartedAt, @FinishedAt, @ErrorDetail)
            ON CONFLICT (run_id, schema_name, table_name) DO UPDATE SET
                status = EXCLUDED.status,
                last_key = EXCLUDED.last_key,
                rows_processed = EXCLUDED.rows_processed,
                invalid_values = EXCLUDED.invalid_values,
                started_at = EXCLUDED.started_at,
                finished_at = EXCLUDED.finished_at,
                error_detail = EXCLUDED.error_detail
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(state), cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<MaskingRunTableState?> GetTableStateAsync(
        Guid runId, QualifiedTableName table, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {TableColumns} FROM masking_run_table WHERE run_id = @RunId AND schema_name = @Schema AND table_name = @Table";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<MaskingRunTableRow>(new CommandDefinition(
            sql, new { RunId = runId, Schema = table.Schema, Table = table.Name }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<MaskingRunTableState>> ListTableStatesAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {TableColumns} FROM masking_run_table WHERE run_id = @RunId";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<MaskingRunTableRow>(
            new CommandDefinition(sql, new { RunId = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    private static object ToParameters(MaskingRun run) => new
    {
        run.Id,
        run.PolicyId,
        run.SnapshotId,
        run.TargetId,
        SinkKind = ToSinkKindString(run.SinkKind),
        SinkOptions = JsonSerializer.Serialize(run.SinkOptions),
        SchemeVersions = JsonSerializer.Serialize(run.SchemeVersionsByDomain),
        KeyVersions = JsonSerializer.Serialize(run.KeyVersionsByDomain),
        run.RequestedAt,
        run.StartedAt,
        run.FinishedAt,
        run.RowsProcessed,
        Status = ToStatusString(run.Status),
        run.ErrorDetail,
        run.CancellationRequested,
        run.CancellationRequestedAt
    };

    private static MaskingRun Rehydrate(MaskingRunRow row) => MaskingRun.Rehydrate(
        row.Id, row.PolicyId, row.SnapshotId, row.TargetId, ToSinkKind(row.SinkKind),
        JsonSerializer.Deserialize<Dictionary<Guid, int>>(row.SchemeVersions) ?? new Dictionary<Guid, int>(),
        JsonSerializer.Deserialize<Dictionary<Guid, int>>(row.KeyVersions) ?? new Dictionary<Guid, int>(),
        JsonSerializer.Deserialize<Dictionary<string, string>>(row.SinkOptions) ?? new Dictionary<string, string>(),
        ToStatus(row.Status), row.RowsProcessed, row.RequestedAt, row.StartedAt, row.FinishedAt,
        row.CancellationRequested, row.CancellationRequestedAt, row.ErrorDetail);

    private static object ToParameters(MaskingRunTableState state) => new
    {
        state.RunId,
        SchemaName = state.Table.Schema,
        TableName = state.Table.Name,
        Status = ToTableStatusString(state.Status),
        OrderingKey = state.OrderingKeyColumns is null ? "null" : JsonSerializer.Serialize(state.OrderingKeyColumns),
        LastKey = SerializeRowKey(state.LastKey),
        state.RowsProcessed,
        state.InvalidValues,
        state.StartedAt,
        state.FinishedAt,
        state.ErrorDetail
    };

    private static MaskingRunTableState Rehydrate(MaskingRunTableRow row) => MaskingRunTableState.Rehydrate(
        row.RunId, new QualifiedTableName(row.SchemaName, row.TableName), ToTableStatus(row.Status),
        row.OrderingKey is null or "null" ? null : JsonSerializer.Deserialize<List<string>>(row.OrderingKey),
        DeserializeRowKey(row.LastKey), row.RowsProcessed, row.InvalidValues, row.StartedAt, row.FinishedAt, row.ErrorDetail);

    private static string? SerializeRowKey(RowKey? key) =>
        key is null ? null : JsonSerializer.Serialize(key.Values.Select(Wrap).ToList());

    private static RowKey? DeserializeRowKey(string? json)
    {
        if (string.IsNullOrEmpty(json) || json == "null")
        {
            return null;
        }

        var wrapped = JsonSerializer.Deserialize<List<WrappedValue>>(json) ?? new List<WrappedValue>();
        return new RowKey(wrapped.Select(Unwrap).ToList());
    }

    private static WrappedValue Wrap(object? value) => value switch
    {
        null => new WrappedValue("null", null),
        sbyte or byte or short or ushort or int or uint or long or ulong =>
            new WrappedValue("long", Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)),
        string s => new WrappedValue("string", s),
        Guid g => new WrappedValue("guid", g.ToString("D", CultureInfo.InvariantCulture)),
        DateTime dt => new WrappedValue("datetime", dt.ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset dto => new WrappedValue("datetimeoffset", dto.ToString("O", CultureInfo.InvariantCulture)),
        DateOnly d => new WrappedValue("dateonly", d.ToString("O", CultureInfo.InvariantCulture)),
        decimal m => new WrappedValue("decimal", m.ToString(CultureInfo.InvariantCulture)),
        byte[] bytes => new WrappedValue("bytes", Convert.ToHexString(bytes)),
        _ => new WrappedValue("string", Convert.ToString(value, CultureInfo.InvariantCulture))
    };

    private static object? Unwrap(WrappedValue w) => w.Type switch
    {
        "null" => null,
        "long" => long.Parse(w.Value!, CultureInfo.InvariantCulture),
        "guid" => Guid.Parse(w.Value!),
        "datetime" => DateTime.Parse(w.Value!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        "datetimeoffset" => DateTimeOffset.Parse(w.Value!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        "dateonly" => DateOnly.Parse(w.Value!, CultureInfo.InvariantCulture),
        "decimal" => decimal.Parse(w.Value!, CultureInfo.InvariantCulture),
        "bytes" => Convert.FromHexString(w.Value!),
        _ => w.Value
    };

    private sealed record WrappedValue(string Type, string? Value);

    private static string ToSinkKindString(SchemaScout.Domain.Ports.MaskedSinkKind kind) => kind switch
    {
        SchemaScout.Domain.Ports.MaskedSinkKind.DirectUpdate => "direct_update",
        SchemaScout.Domain.Ports.MaskedSinkKind.SqlScript => "sql_script",
        SchemaScout.Domain.Ports.MaskedSinkKind.Export => "export",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private static SchemaScout.Domain.Ports.MaskedSinkKind ToSinkKind(string kind) => kind switch
    {
        "direct_update" => SchemaScout.Domain.Ports.MaskedSinkKind.DirectUpdate,
        "sql_script" => SchemaScout.Domain.Ports.MaskedSinkKind.SqlScript,
        "export" => SchemaScout.Domain.Ports.MaskedSinkKind.Export,
        _ => throw new InvalidOperationException($"sink_kind desconocido en masking_run: '{kind}'.")
    };

    private static string ToStatusString(MaskingRunStatus status) => status switch
    {
        MaskingRunStatus.Queued => "queued",
        MaskingRunStatus.Running => "running",
        MaskingRunStatus.Completed => "completed",
        MaskingRunStatus.Failed => "failed",
        MaskingRunStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static MaskingRunStatus ToStatus(string status) => status switch
    {
        "queued" => MaskingRunStatus.Queued,
        "running" => MaskingRunStatus.Running,
        "completed" => MaskingRunStatus.Completed,
        "failed" => MaskingRunStatus.Failed,
        "cancelled" => MaskingRunStatus.Cancelled,
        _ => throw new InvalidOperationException($"Status desconocido en masking_run: '{status}'.")
    };

    private static string ToTableStatusString(MaskingRunTableStatus status) => status switch
    {
        MaskingRunTableStatus.Pending => "pending",
        MaskingRunTableStatus.Running => "running",
        MaskingRunTableStatus.Done => "done",
        MaskingRunTableStatus.Failed => "failed",
        MaskingRunTableStatus.Skipped => "skipped",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static MaskingRunTableStatus ToTableStatus(string status) => status switch
    {
        "pending" => MaskingRunTableStatus.Pending,
        "running" => MaskingRunTableStatus.Running,
        "done" => MaskingRunTableStatus.Done,
        "failed" => MaskingRunTableStatus.Failed,
        "skipped" => MaskingRunTableStatus.Skipped,
        _ => throw new InvalidOperationException($"Status desconocido en masking_run_table: '{status}'.")
    };

    private sealed class MaskingRunRow
    {
        public Guid Id { get; init; }
        public Guid PolicyId { get; init; }
        public Guid SnapshotId { get; init; }
        public Guid TargetId { get; init; }
        public string SinkKind { get; init; } = string.Empty;
        public string SinkOptions { get; init; } = "{}";
        public string SchemeVersions { get; init; } = "{}";
        public string KeyVersions { get; init; } = "{}";
        public DateTimeOffset RequestedAt { get; init; }
        public DateTimeOffset? StartedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public long RowsProcessed { get; init; }
        public string Status { get; init; } = string.Empty;
        public string? ErrorDetail { get; init; }
        public bool CancellationRequested { get; init; }
        public DateTimeOffset? CancellationRequestedAt { get; init; }
    }

    private sealed class MaskingRunTableRow
    {
        public Guid RunId { get; init; }
        public string SchemaName { get; init; } = string.Empty;
        public string TableName { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public string? OrderingKey { get; init; }
        public string? LastKey { get; init; }
        public long RowsProcessed { get; init; }
        public long InvalidValues { get; init; }
        public DateTimeOffset? StartedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public string? ErrorDetail { get; init; }
    }
}
