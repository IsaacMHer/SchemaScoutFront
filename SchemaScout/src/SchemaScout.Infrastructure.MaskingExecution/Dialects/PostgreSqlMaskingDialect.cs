using System.Data.Common;
using Npgsql;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution.Dialects;

/// <summary>
/// Dialecto PostgreSQL (ADR-014 §A). Las RI triggers de FK exigen superusuario para
/// <c>DISABLE TRIGGER</c>, así que la neutralización es drop/recreate de la constraint — la
/// recreación valida, cerrando el ciclo sin depender de <c>CountForeignKeyOrphansAsync</c> (que
/// igual corre como doble check, ADR-014 §C).
/// </summary>
public sealed class PostgreSqlMaskingDialect : MaskingDialectBase
{
    public override DatabaseEngine Engine => DatabaseEngine.PostgreSql;

    public override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    public override string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    public override async Task<string> GetInstanceFingerprintAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText =
            "SELECT current_database() || ':' || COALESCE(inet_server_addr()::text, 'local') || ':' || inet_server_port()::text";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result?.ToString() ?? throw new InvalidOperationException("No se pudo obtener el fingerprint de la instancia PostgreSQL.");
    }

    public override async Task DisableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        foreach (var fk in RelevantForeignKeys(tables, foreignKeys))
        {
            var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {QualifiedTable(fk.ChildTable)} DROP CONSTRAINT {QuoteIdentifier(fk.ConstraintName)}";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<bool> EnableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        foreach (var fk in RelevantForeignKeys(tables, foreignKeys))
        {
            var childColumns = string.Join(", ", fk.Columns.OrderBy(c => c.Position).Select(c => QuoteIdentifier(c.ChildColumn)));
            var parentColumns = string.Join(", ", fk.Columns.OrderBy(c => c.Position).Select(c => QuoteIdentifier(c.ParentColumn)));

            var sql = $"ALTER TABLE {QualifiedTable(fk.ChildTable)} ADD CONSTRAINT {QuoteIdentifier(fk.ConstraintName)} " +
                      $"FOREIGN KEY ({childColumns}) REFERENCES {QualifiedTable(fk.ParentTable)} ({parentColumns})";

            if (!string.IsNullOrEmpty(fk.OnDelete))
            {
                sql += $" ON DELETE {fk.OnDelete}";
            }

            if (!string.IsNullOrEmpty(fk.OnUpdate))
            {
                sql += $" ON UPDATE {fk.OnUpdate}";
            }

            var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // ADD CONSTRAINT valida por defecto en PostgreSQL (no se usa NOT VALID): la recreación ES la prueba de integridad.
        return true;
    }

    protected override string MarkerTableDdl => """
        CREATE TABLE IF NOT EXISTS schemascout_run_marker (
            run_id text PRIMARY KEY,
            key_versions_json text NOT NULL,
            completed_at timestamptz NOT NULL
        )
        """;

    private static IEnumerable<DeclaredForeignKey> RelevantForeignKeys(
        IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys) =>
        foreignKeys.Where(fk => tables.Contains(fk.ChildTable) || tables.Contains(fk.ParentTable));
}
