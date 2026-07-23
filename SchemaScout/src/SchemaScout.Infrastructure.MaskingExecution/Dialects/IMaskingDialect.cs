using System.Data.Common;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.MaskingExecution.Dialects;

/// <summary>Fila del marker de destino (<c>schemascout_run_marker</c>, ADR-014 §A mitigación 3).</summary>
public sealed record MarkerEntry(Guid RunId, IReadOnlyDictionary<Guid, int> KeyVersionsByDomain, DateTimeOffset CompletedAt);

/// <summary>
/// Dialecto SQL por motor para el modo DirectUpdate (ADR-014 §A/§B). Encapsula exactamente lo que
/// difiere entre MySQL/SQL Server/PostgreSQL: paginación keyset, quoting, fingerprint de instancia,
/// neutralización de FKs y el marker de destino. El resto del pipeline (canonicalización,
/// proveedores, checkpointing) es agnóstico al motor.
///
/// LÍMITE DOCUMENTADO: la neutralización cubre FKs (ADR-014 §A mitigación 4: NOCHECK/foreign_key_checks/
/// drop-recreate, según motor). Los TRIGGERS declarados por el cliente sobre tablas con reglas NO se
/// neutralizan automáticamente en esta versión — enumerar y rehabilitar triggers arbitrarios de forma
/// fiel por motor es un proyecto de introspección de catálogos en sí mismo (mismo espíritu que el
/// aplazamiento de Export en ADR-014). Se documenta como limitación conocida, no como bug.
/// </summary>
public interface IMaskingDialect
{
    DatabaseEngine Engine { get; }

    DbConnection CreateConnection(string connectionString);

    string QuoteIdentifier(string identifier);

    /// <summary>Comando SELECT de un lote keyset, o de la pasada única completa si <c>plan.OrderingKeyColumns</c> está vacío (ADR-014 §B).</summary>
    DbCommand CreateSelectCommand(DbConnection connection, TableReadPlan plan, RowKey? after, int maxRows);

    /// <summary>Comando UPDATE por clave con parámetros ya bindeados para <paramref name="row"/>.</summary>
    DbCommand CreateUpdateCommand(DbConnection connection, TableWritePlan plan, MaskedRow row);

    Task<string> GetInstanceFingerprintAsync(DbConnection connection, CancellationToken cancellationToken);

    Task EnsureMarkerTableAsync(DbConnection connection, CancellationToken cancellationToken);

    Task<IReadOnlyList<MarkerEntry>> ReadMarkerEntriesAsync(DbConnection connection, CancellationToken cancellationToken);

    Task WriteMarkerEntryAsync(DbConnection connection, MarkerEntry entry, CancellationToken cancellationToken);

    /// <summary>Neutraliza FKs sobre las tablas del run (ADR-014 §A mitigación 4). Corre fuera de cualquier transacción de lote.</summary>
    Task DisableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken);

    /// <returns><c>true</c> si la rehabilitación revalida integridad (SQL Server/PostgreSQL); <c>false</c> si no (MySQL) — el llamador debe hacer conteo de huérfanos (ADR-014 §C).</returns>
    Task<bool> EnableForeignKeysAsync(
        DbConnection connection, IReadOnlyList<QualifiedTableName> tables, IReadOnlyList<DeclaredForeignKey> foreignKeys,
        CancellationToken cancellationToken);

    Task<long> CountForeignKeyOrphansAsync(DbConnection connection, DeclaredForeignKey foreignKey, CancellationToken cancellationToken);
}
