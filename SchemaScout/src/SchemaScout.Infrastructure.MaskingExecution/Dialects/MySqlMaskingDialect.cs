using System.Data.Common;
using MySqlConnector;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution.Dialects;

/// <summary>
/// Dialecto MySQL (ADR-014 §A). <c>foreign_key_checks</c> es una variable de SESIÓN: deshabilitarla
/// NO revalida al rehabilitarla — por eso <see cref="EnableForeignKeysAsync"/> devuelve <c>false</c>
/// y el motor debe correr <see cref="MaskingDialectBase.CountForeignKeyOrphansAsync"/> explícitamente
/// (ADR-014 §C, la única verificación obligatoria de los tres motores).
/// </summary>
public sealed class MySqlMaskingDialect : MaskingDialectBase
{
    public override DatabaseEngine Engine => DatabaseEngine.MySql;

    public override DbConnection CreateConnection(string connectionString) => new MySqlConnection(connectionString);

    public override string QuoteIdentifier(string identifier) => $"`{identifier.Replace("`", "``", StringComparison.Ordinal)}`";

    public override async Task<string> GetInstanceFingerprintAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SELECT CONCAT(@@hostname, ':', @@port, ':', DATABASE())";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result?.ToString() ?? throw new InvalidOperationException("No se pudo obtener el fingerprint de la instancia MySQL.");
    }

    public override async Task DisableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SET FOREIGN_KEY_CHECKS=0";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task<bool> EnableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.CommandText = "SET FOREIGN_KEY_CHECKS=1";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }

    protected override string MarkerTableDdl => """
        CREATE TABLE IF NOT EXISTS schemascout_run_marker (
            run_id varchar(36) PRIMARY KEY,
            key_versions_json text NOT NULL,
            completed_at datetime NOT NULL
        )
        """;
}
