using System.Data.Common;
using System.Text.RegularExpressions;
using Dapper;
using MySqlConnector;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Introspección de MySQL 5.7 / 8.x. En MySQL "esquema" y "base de datos" son lo mismo, así
/// que la captura se limita a la base de la conexión.
/// </summary>
public sealed partial class MySqlSchemaIntrospector(ISecretStore secretStore, ITypeMapper typeMapper)
    : SchemaIntrospectorBase(secretStore, typeMapper)
{
    private static readonly string[] WritePrivileges =
        ["ALL PRIVILEGES", "INSERT", "UPDATE", "DELETE", "CREATE", "DROP", "ALTER", "TRUNCATE", "REPLACE", "LOAD"];

    public override DatabaseEngine Engine => DatabaseEngine.MySql;

    protected override DbConnection CreateConnection(string connectionString) => new MySqlConnection(connectionString);

    protected override async Task ApplyReadOnlySessionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(Command("SET SESSION TRANSACTION READ ONLY", null, options, cancellationToken))
            .ConfigureAwait(false);
    }

    protected override async Task<EngineCapabilities> ProbeCoreAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await ReadEngineVersionAsync(connection, options, cancellationToken).ConfigureAwait(false);

        var grants = await QueryAsync<string>(connection, "SHOW GRANTS FOR CURRENT_USER()", null, options, cancellationToken)
            .ConfigureAwait(false);

        var offending = grants.Where(HasWritePrivilege).ToList();
        if (offending.Count > 0)
        {
            throw new ReadOnlyGuaranteeViolationException(
                "La credencial tiene permisos de escritura sobre la fuente y SchemaScout solo opera en lectura (ADR-006). " +
                $"Grant infractor: {offending[0]}");
        }

        return new EngineCapabilities(
            version,
            // MySQL no tiene TABLESAMPLE: el muestreo usa rangos aleatorios sobre la PK (ADR-009).
            CanSampleWithoutFullScan: false,
            ExposesCatalogCardinality: true,
            // information_schema no expone un id de objeto estable ante renombres (ADR-011).
            ExposesStableObjectIds: false,
            ReadOnlyGuaranteeLevel.SessionEnforced);
    }

    /// <summary>Un grant concede escritura si la lista de privilegios previa a ' ON ' incluye alguno de escritura.</summary>
    private static bool HasWritePrivilege(string grant)
    {
        var onIndex = grant.IndexOf(" ON ", StringComparison.OrdinalIgnoreCase);
        if (onIndex < 0)
        {
            return false;
        }

        var privileges = grant[..onIndex].ToUpperInvariant();
        return WritePrivileges.Any(p => privileges.Contains(p, StringComparison.Ordinal));
    }

    protected override async Task<string> ReadEngineVersionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await connection.ExecuteScalarAsync<string>(
            Command("SELECT CONCAT('MySQL ', VERSION())", null, options, cancellationToken)).ConfigureAwait(false);

        return version ?? "MySQL (versión desconocida)";
    }

    protected override Task<IReadOnlyList<TableRow>> ReadTablesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT t.TABLE_SCHEMA                          AS SchemaName,
                   t.TABLE_NAME                            AS Name,
                   (t.TABLE_TYPE = 'VIEW')                 AS IsView,
                   NULLIF(t.TABLE_COMMENT, '')             AS Comment,
                   NULL                                    AS Owner,
                   NULL                                    AS NativeObjectId
            FROM information_schema.TABLES t
            WHERE t.TABLE_SCHEMA = DATABASE()
              AND t.TABLE_TYPE IN ('BASE TABLE', 'VIEW')
              {SchemaFilter("t.TABLE_SCHEMA", options)}
            ORDER BY t.TABLE_SCHEMA, t.TABLE_NAME
            """;

        return QueryAsync<TableRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override async Task<IReadOnlyList<ColumnRow>> ReadColumnsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT c.TABLE_SCHEMA                                     AS SchemaName,
                   c.TABLE_NAME                                       AS TableName,
                   c.COLUMN_NAME                                      AS Name,
                   c.ORDINAL_POSITION                                 AS NativeOrdinal,
                   c.DATA_TYPE                                        AS NativeTypeName,
                   c.COLUMN_TYPE                                      AS RawDeclaration,
                   c.CHARACTER_MAXIMUM_LENGTH                         AS MaxLength,
                   c.NUMERIC_PRECISION                                AS Precision,
                   c.NUMERIC_SCALE                                    AS Scale,
                   (c.IS_NULLABLE = 'YES')                            AS IsNullable,
                   c.COLUMN_DEFAULT                                   AS DefaultExpression,
                   (c.EXTRA LIKE '%auto_increment%')                  AS IsAutoIncrement,
                   (c.EXTRA LIKE '%GENERATED%')                       AS IsComputed,
                   NULLIF(c.COLUMN_COMMENT, '')                       AS Comment,
                   c.COLLATION_NAME                                   AS Collation
            FROM information_schema.COLUMNS c
            JOIN information_schema.TABLES t
              ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME
            WHERE c.TABLE_SCHEMA = DATABASE()
              AND t.TABLE_TYPE IN ('BASE TABLE', 'VIEW')
              {SchemaFilter("c.TABLE_SCHEMA", options)}
            ORDER BY c.TABLE_SCHEMA, c.TABLE_NAME, c.ORDINAL_POSITION
            """;

        var rows = await QueryAsync<ColumnRow>(connection, sql, SchemaParameters(options), options, cancellationToken)
            .ConfigureAwait(false);

        // ENUM y SET declaran sus miembros dentro de COLUMN_TYPE; el modelo canónico los
        // necesita como facetas para que el masking no salga del dominio (ADR-003).
        return rows
            .Select(r => r.NativeTypeName is "enum" or "set"
                ? CloneWithEnumMembers(r, ParseEnumMembers(r.RawDeclaration))
                : r)
            .ToList();
    }

    private static ColumnRow CloneWithEnumMembers(ColumnRow row, IReadOnlyList<string> members) => new()
    {
        SchemaName = row.SchemaName,
        TableName = row.TableName,
        Name = row.Name,
        NativeOrdinal = row.NativeOrdinal,
        NativeTypeName = row.NativeTypeName,
        RawDeclaration = row.RawDeclaration,
        MaxLength = row.MaxLength,
        Precision = row.Precision,
        Scale = row.Scale,
        IsNullable = row.IsNullable,
        DefaultExpression = row.DefaultExpression,
        IsAutoIncrement = row.IsAutoIncrement,
        IsComputed = row.IsComputed,
        Comment = row.Comment,
        Collation = row.Collation,
        EnumMembers = members
    };

    /// <summary>Extrae los miembros de <c>enum('a','b')</c> / <c>set('a','b')</c>, deshaciendo las comillas escapadas.</summary>
    internal static IReadOnlyList<string> ParseEnumMembers(string? declaration)
    {
        if (string.IsNullOrWhiteSpace(declaration))
        {
            return [];
        }

        return EnumMemberPattern().Matches(declaration)
            .Select(m => m.Groups[1].Value.Replace("''", "'"))
            .ToList();
    }

    [GeneratedRegex(@"'((?:[^']|'')*)'")]
    private static partial Regex EnumMemberPattern();

    protected override Task<IReadOnlyList<IndexRow>> ReadIndexesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // En InnoDB la PK es el índice agrupado; el resto son secundarios.
        var sql = $"""
            SELECT s.TABLE_SCHEMA              AS SchemaName,
                   s.TABLE_NAME                AS TableName,
                   s.INDEX_NAME                AS IndexName,
                   s.COLUMN_NAME               AS ColumnName,
                   s.SEQ_IN_INDEX              AS Position,
                   (s.COLLATION = 'D')         AS IsDescending,
                   (s.NON_UNIQUE = 0)          AS IsUnique,
                   (s.INDEX_NAME = 'PRIMARY')  AS IsPrimaryKey,
                   (s.INDEX_NAME = 'PRIMARY')  AS IsClustered
            FROM information_schema.STATISTICS s
            WHERE s.TABLE_SCHEMA = DATABASE()
              AND s.COLUMN_NAME IS NOT NULL
              {SchemaFilter("s.TABLE_SCHEMA", options)}
            ORDER BY s.TABLE_SCHEMA, s.TABLE_NAME, s.INDEX_NAME, s.SEQ_IN_INDEX
            """;

        return QueryAsync<IndexRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<ForeignKeyRow>> ReadForeignKeysAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT k.CONSTRAINT_NAME            AS ConstraintName,
                   k.TABLE_SCHEMA               AS ChildSchema,
                   k.TABLE_NAME                 AS ChildTable,
                   k.COLUMN_NAME                AS ChildColumn,
                   k.REFERENCED_TABLE_SCHEMA    AS ParentSchema,
                   k.REFERENCED_TABLE_NAME      AS ParentTable,
                   k.REFERENCED_COLUMN_NAME     AS ParentColumn,
                   k.ORDINAL_POSITION           AS Position,
                   r.DELETE_RULE                AS OnDelete,
                   r.UPDATE_RULE                AS OnUpdate
            FROM information_schema.KEY_COLUMN_USAGE k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS r
              ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA
             AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
             AND r.TABLE_NAME = k.TABLE_NAME
            WHERE k.TABLE_SCHEMA = DATABASE()
              AND k.REFERENCED_TABLE_NAME IS NOT NULL
              {SchemaFilter("k.TABLE_SCHEMA", options)}
            ORDER BY k.CONSTRAINT_NAME, k.ORDINAL_POSITION
            """;

        return QueryAsync<ForeignKeyRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<RowCountRow>> ReadRowCountEstimatesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // TABLE_ROWS es la estimación del motor de almacenamiento (exacta solo en MyISAM).
        // Nunca se ejecuta COUNT(*) (riesgo R4).
        var sql = $"""
            SELECT t.TABLE_SCHEMA AS SchemaName,
                   t.TABLE_NAME   AS TableName,
                   t.TABLE_ROWS   AS RowCountEstimate
            FROM information_schema.TABLES t
            WHERE t.TABLE_SCHEMA = DATABASE()
              AND t.TABLE_TYPE = 'BASE TABLE'
              {SchemaFilter("t.TABLE_SCHEMA", options)}
            """;

        return QueryAsync<RowCountRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }
}
