using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.Infrastructure.Orchestration;

/// <summary>
/// Decora <see cref="IFailureClassifier"/> con el conocimiento específico de cada driver de base de
/// datos (ADR-013). Npgsql y MySqlConnector ya exponen su propia bandera <c>IsTransient</c> — se usa
/// tal cual en vez de reinventar el parseo de SQLSTATE. Microsoft.Data.SqlClient no la expone: se
/// clasifica por número de error conocido (lista no exhaustiva, documentada inline). Los códigos de
/// permiso denegado se comprueban ANTES que los transitorios en cada driver: cuando el driver es
/// explícito sobre el permiso, esa señal manda sobre cualquier heurística de transitoriedad.
/// </summary>
public sealed class VendorAwareFailureClassifier(IFailureClassifier inner) : IFailureClassifier
{
    // SQLSTATE de PostgreSQL para falta de privilegios (clase 42 — syntax_error_or_access_rule_violation).
    private const string PostgresInsufficientPrivilege = "42501";

    // Números de error de SQL Server para permiso denegado. No exhaustivo: cubre los casos de
    // permiso/login más comunes contra una réplica de solo lectura.
    private static readonly HashSet<int> SqlServerPermissionDeniedNumbers =
    [
        229,   // SELECT permission denied
        230,   // column permission denied
        262,   // permission denied for the database
        300,   // permission denied
        15247, // el usuario no es miembro del rol necesario
        18456  // login failed
    ];

    // Números de error de SQL Server tratados como transitorios (subconjunto conocido; alineado con
    // los que Microsoft documenta para reintento en Azure SQL / SqlServerRetryingExecutionStrategy).
    private static readonly HashSet<int> SqlServerTransientNumbers =
    [
        -2, 4060, 40197, 40501, 40613, 49918, 49919, 49920, 11001
    ];

    private static readonly HashSet<MySqlErrorCode> MySqlPermissionDeniedCodes =
    [
        MySqlErrorCode.AccessDenied,
        MySqlErrorCode.DatabaseAccessDenied,
        MySqlErrorCode.TableAccessDenied,
        MySqlErrorCode.ColumnAccessDenied,
        MySqlErrorCode.SpecifiedAccessDeniedError
    ];

    public FailureKind Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            // PostgresException deriva de NpgsqlException: el SqlState de permiso va ANTES del
            // IsTransient genérico de la clase base para que mande sobre él.
            PostgresException { SqlState: PostgresInsufficientPrivilege } => FailureKind.Permission,
            NpgsqlException { IsTransient: true } => FailureKind.Transient,

            MySqlException mysql when MySqlPermissionDeniedCodes.Contains(mysql.ErrorCode) => FailureKind.Permission,
            MySqlException { IsTransient: true } => FailureKind.Transient,

            SqlException sql when sql.Errors.Cast<SqlError>().Any(e => SqlServerPermissionDeniedNumbers.Contains(e.Number))
                => FailureKind.Permission,
            SqlException sql when sql.Errors.Cast<SqlError>().Any(e => SqlServerTransientNumbers.Contains(e.Number))
                => FailureKind.Transient,

            _ => inner.Classify(exception)
        };
    }
}
