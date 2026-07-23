using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution.Dialects;

/// <summary>
/// Lo que los tres motores comparten: construcción de UPDATE por clave, marker de destino y conteo
/// de huérfanos por anti-join (ADR-014 §A/§C). El SELECT keyset por defecto (comparación de tuplas +
/// <c>LIMIT</c>) sirve para PostgreSQL y MySQL tal cual — <see cref="Dialects.SqlServerMaskingDialect"/>
/// lo sobreescribe con expansión OR + <c>TOP</c>, que es lo único que difiere de verdad (ADR-014 §B).
/// </summary>
public abstract class MaskingDialectBase : IMaskingDialect
{
    private const string MarkerTableName = "schemascout_run_marker";

    public abstract DatabaseEngine Engine { get; }

    public abstract DbConnection CreateConnection(string connectionString);

    public abstract string QuoteIdentifier(string identifier);

    public virtual DbCommand CreateSelectCommand(DbConnection connection, TableReadPlan plan, RowKey? after, int maxRows)
    {
        var command = connection.CreateCommand();
        var columnList = string.Join(", ", plan.SelectedColumns.Select(c => QuoteIdentifier(c.Name)));

        if (plan.OrderingKeyColumns.Count == 0)
        {
            // Sin clave elegible: pasada única completa (ADR-014 §B); maxRows/after se ignoran.
            command.CommandText = $"SELECT {columnList} FROM {QualifiedTable(plan.Table)}";
            return command;
        }

        var sql = $"SELECT {columnList} FROM {QualifiedTable(plan.Table)}";

        if (after is not null)
        {
            var keyTuple = string.Join(", ", plan.OrderingKeyColumns.Select(QuoteIdentifier));
            var paramTuple = string.Join(", ", Enumerable.Range(0, plan.OrderingKeyColumns.Count).Select(i => $"@after{i}"));
            sql += $" WHERE ({keyTuple}) > ({paramTuple})";
        }

        var orderBy = string.Join(", ", plan.OrderingKeyColumns.Select(QuoteIdentifier));
        sql += $" ORDER BY {orderBy} LIMIT @maxRows";

        command.CommandText = sql;

        if (after is not null)
        {
            for (var i = 0; i < after.Values.Count; i++)
            {
                AddParameter(command, $"after{i}", after.Values[i]);
            }
        }

        AddParameter(command, "maxRows", maxRows);
        return command;
    }

    public virtual DbCommand CreateUpdateCommand(DbConnection connection, TableWritePlan plan, MaskedRow row)
    {
        var command = connection.CreateCommand();
        var setClauses = new List<string>();

        for (var i = 0; i < plan.MaskedColumns.Count; i++)
        {
            var paramName = $"v{i}";
            setClauses.Add($"{QuoteIdentifier(plan.MaskedColumns[i].ColumnName)} = @{paramName}");
            AddParameter(command, paramName, row.Values[i]);
        }

        var whereClauses = new List<string>();
        for (var i = 0; i < plan.KeyColumns.Count; i++)
        {
            var paramName = $"k{i}";
            whereClauses.Add($"{QuoteIdentifier(plan.KeyColumns[i])} = @{paramName}");
            AddParameter(command, paramName, row.Key.Values[i]);
        }

        command.CommandText =
            $"UPDATE {QualifiedTable(plan.Table)} SET {string.Join(", ", setClauses)} WHERE {string.Join(" AND ", whereClauses)}";
        return command;
    }

    public abstract Task<string> GetInstanceFingerprintAsync(DbConnection connection, CancellationToken cancellationToken);

    public virtual async Task EnsureMarkerTableAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = MarkerTableDdl;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public virtual async Task<IReadOnlyList<MarkerEntry>> ReadMarkerEntriesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT run_id, key_versions_json, completed_at FROM {MarkerTableName}";

        var entries = new List<MarkerEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var runId = Guid.Parse(reader.GetString(0));
            var keyVersions = JsonSerializer.Deserialize<Dictionary<Guid, int>>(reader.GetString(1)) ?? new Dictionary<Guid, int>();
            var completedAt = reader.GetDateTime(2);
            entries.Add(new MarkerEntry(runId, keyVersions, new DateTimeOffset(DateTime.SpecifyKind(completedAt, DateTimeKind.Utc))));
        }

        return entries;
    }

    public virtual async Task WriteMarkerEntryAsync(DbConnection connection, MarkerEntry entry, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText =
            $"INSERT INTO {MarkerTableName} (run_id, key_versions_json, completed_at) VALUES (@runId, @keyVersions, @completedAt)";
        AddParameter(command, "runId", entry.RunId.ToString());
        AddParameter(command, "keyVersions", JsonSerializer.Serialize(entry.KeyVersionsByDomain));
        AddParameter(command, "completedAt", entry.CompletedAt.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public abstract Task DisableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken);

    public abstract Task<bool> EnableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken);

    public virtual async Task<long> CountForeignKeyOrphansAsync(
        DbConnection connection, DeclaredForeignKey foreignKey, CancellationToken cancellationToken)
    {
        const string childAlias = "c";
        const string parentAlias = "p";

        var joinConditions = foreignKey.Columns
            .Select(pair => $"{childAlias}.{QuoteIdentifier(pair.ChildColumn)} = {parentAlias}.{QuoteIdentifier(pair.ParentColumn)}");
        var nullGuard = string.Join(" AND ", foreignKey.Columns.Select(pair => $"{childAlias}.{QuoteIdentifier(pair.ChildColumn)} IS NOT NULL"));

        var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT COUNT(*) FROM {QualifiedTable(foreignKey.ChildTable)} {childAlias} " +
            $"LEFT JOIN {QualifiedTable(foreignKey.ParentTable)} {parentAlias} ON {string.Join(" AND ", joinConditions)} " +
            $"WHERE {parentAlias}.{QuoteIdentifier(foreignKey.Columns[0].ParentColumn)} IS NULL AND ({nullGuard})";

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    protected abstract string MarkerTableDdl { get; }

    protected string QualifiedTable(QualifiedTableName table) => $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Name)}";

    protected static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@" + name;
        parameter.Value = NormalizeForAdo(value);
        command.Parameters.Add(parameter);
    }

    /// <summary>Los drivers ADO.NET no aceptan uniformemente <see cref="DateOnly"/>/<see cref="TimeOnly"/> como valor de parámetro: se normalizan a <see cref="DateTime"/>/<see cref="TimeSpan"/>.</summary>
    protected static object NormalizeForAdo(object? value) => value switch
    {
        null => DBNull.Value,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        TimeOnly t => t.ToTimeSpan(),
        _ => value
    };
}
