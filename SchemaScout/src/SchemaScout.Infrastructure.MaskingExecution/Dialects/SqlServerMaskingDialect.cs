using System.Data.Common;
using Microsoft.Data.SqlClient;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution.Dialects;

/// <summary>
/// Dialecto SQL Server (ADR-014 §A/§B). <c>WITH CHECK CHECK CONSTRAINT</c> SÍ revalida al
/// rehabilitar (a diferencia de MySQL), así que <see cref="EnableForeignKeysAsync"/> devuelve
/// <c>true</c>. La paginación keyset no soporta comparación de tuplas: se expande con OR
/// (<see cref="BuildOrExpandedPredicate"/>), único punto donde este dialecto no reutiliza el SELECT
/// por defecto de <see cref="MaskingDialectBase"/>.
/// </summary>
public sealed class SqlServerMaskingDialect : MaskingDialectBase
{
    public override DatabaseEngine Engine => DatabaseEngine.SqlServer;

    public override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    public override string QuoteIdentifier(string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    public override DbCommand CreateSelectCommand(DbConnection connection, TableReadPlan plan, RowKey? after, int maxRows)
    {
        var command = connection.CreateCommand();
        var columnList = string.Join(", ", plan.SelectedColumns.Select(c => QuoteIdentifier(c.Name)));

        if (plan.OrderingKeyColumns.Count == 0)
        {
            command.CommandText = $"SELECT {columnList} FROM {QualifiedTable(plan.Table)}";
            return command;
        }

        var sql = $"SELECT TOP (@maxRows) {columnList} FROM {QualifiedTable(plan.Table)}";
        if (after is not null)
        {
            sql += $" WHERE {BuildOrExpandedPredicate(plan.OrderingKeyColumns)}";
        }

        sql += $" ORDER BY {string.Join(", ", plan.OrderingKeyColumns.Select(QuoteIdentifier))}";

        command.CommandText = sql;
        AddParameter(command, "maxRows", maxRows);

        if (after is not null)
        {
            for (var i = 0; i < after.Values.Count; i++)
            {
                AddParameter(command, $"after{i}", after.Values[i]);
            }
        }

        return command;
    }

    public override async Task<string> GetInstanceFingerprintAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText =
            "SELECT CAST(SERVERPROPERTY('MachineName') AS nvarchar(128)) + ':' + @@SERVERNAME + ':' + DB_NAME()";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result?.ToString() ?? throw new InvalidOperationException("No se pudo obtener el fingerprint de la instancia SQL Server.");
    }

    public override async Task DisableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        // El preflight (ReferentialIntegrityPreflight, cobertura simétrica de FKs) garantiza que si
        // un extremo de una FK se enmascara, el otro también está en `tables` — así que deshabilitar
        // por tabla (no por FK individual) alcanza sin necesitar los detalles de `foreignKeys`.
        foreach (var table in tables)
        {
            var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {QualifiedTable(table)} NOCHECK CONSTRAINT ALL";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<bool> EnableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        foreach (var table in tables)
        {
            var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {QualifiedTable(table)} WITH CHECK CHECK CONSTRAINT ALL";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    protected override string MarkerTableDdl => """
        IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'schemascout_run_marker')
        CREATE TABLE schemascout_run_marker (
            run_id varchar(36) PRIMARY KEY,
            key_versions_json nvarchar(max) NOT NULL,
            completed_at datetime2 NOT NULL
        )
        """;

    private string BuildOrExpandedPredicate(IReadOnlyList<string> keyColumns)
    {
        var clauses = new List<string>();
        for (var i = 0; i < keyColumns.Count; i++)
        {
            var parts = new List<string>();
            for (var j = 0; j < i; j++)
            {
                parts.Add($"{QuoteIdentifier(keyColumns[j])} = @after{j}");
            }

            parts.Add($"{QuoteIdentifier(keyColumns[i])} > @after{i}");
            clauses.Add("(" + string.Join(" AND ", parts) + ")");
        }

        return string.Join(" OR ", clauses);
    }
}
