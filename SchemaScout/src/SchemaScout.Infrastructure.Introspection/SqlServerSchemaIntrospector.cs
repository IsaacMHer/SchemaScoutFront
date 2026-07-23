using System.Data.Common;
using Dapper;
using Microsoft.Data.SqlClient;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Introspección de SQL Server 2016+. Usa los catálogos nativos (sys.*) en vez de
/// INFORMATION_SCHEMA porque estos exponen object_id, clustered y las estadísticas de filas.
/// </summary>
public sealed class SqlServerSchemaIntrospector(ISecretStore secretStore, ITypeMapper typeMapper)
    : SchemaIntrospectorBase(secretStore, typeMapper)
{
    private const string SystemSchemaFilter = "s.name NOT IN ('sys', 'INFORMATION_SCHEMA')";

    public override DatabaseEngine Engine => DatabaseEngine.SqlServer;

    protected override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    /// <summary>
    /// SQL Server no permite fijar la sesión como de solo lectura desde T-SQL: la garantía
    /// equivalente es ApplicationIntent=ReadOnly en la cadena de conexión (resuelta por el
    /// secret store) más la verificación de privilegios del probe (ADR-006).
    /// </summary>
    protected override Task ApplyReadOnlySessionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
        => Task.CompletedTask;

    protected override async Task<EngineCapabilities> ProbeCoreAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await ReadEngineVersionAsync(connection, options, cancellationToken).ConfigureAwait(false);

        const string privilegesSql = """
            SELECT CAST(COALESCE(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'), 0) AS bit) AS CanInsert,
                   CAST(COALESCE(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE'), 0) AS bit) AS CanUpdate,
                   CAST(COALESCE(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE'), 0) AS bit) AS CanDelete,
                   CAST(COALESCE(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER'), 0) AS bit)  AS CanAlter,
                   CAST(COALESCE(IS_ROLEMEMBER('db_datawriter'), 0) AS bit)                     AS IsDataWriter,
                   CAST(COALESCE(IS_ROLEMEMBER('db_owner'), 0) AS bit)                          AS IsDbOwner
            """;

        var privileges = await connection.QuerySingleAsync<WritePrivileges>(
            Command(privilegesSql, null, options, cancellationToken)).ConfigureAwait(false);

        if (privileges.HasAny(out var granted))
        {
            throw new ReadOnlyGuaranteeViolationException(
                "La credencial tiene permisos de escritura sobre la fuente y SchemaScout solo opera en lectura (ADR-006). " +
                $"Permiso infractor: {granted}");
        }

        return new EngineCapabilities(
            version,
            CanSampleWithoutFullScan: true,
            ExposesCatalogCardinality: true,
            ExposesStableObjectIds: true,
            ReadOnlyGuaranteeLevel.PrivilegeVerified);
    }

    private sealed class WritePrivileges
    {
        public bool CanInsert { get; init; }
        public bool CanUpdate { get; init; }
        public bool CanDelete { get; init; }
        public bool CanAlter { get; init; }
        public bool IsDataWriter { get; init; }
        public bool IsDbOwner { get; init; }

        public bool HasAny(out string granted)
        {
            (bool value, string name)[] checks =
            [
                (IsDbOwner, "db_owner"), (IsDataWriter, "db_datawriter"),
                (CanInsert, "INSERT"), (CanUpdate, "UPDATE"), (CanDelete, "DELETE"), (CanAlter, "ALTER")
            ];

            granted = checks.FirstOrDefault(c => c.value).name ?? string.Empty;
            return !string.IsNullOrEmpty(granted);
        }
    }

    protected override async Task<string> ReadEngineVersionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await connection.ExecuteScalarAsync<string>(
            Command("SELECT CONCAT('SQL Server ', CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(64)), ' ', CAST(SERVERPROPERTY('Edition') AS nvarchar(128)))",
                null, options, cancellationToken)).ConfigureAwait(false);

        return version ?? "SQL Server (versión desconocida)";
    }

    protected override Task<IReadOnlyList<TableRow>> ReadTablesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT s.name                                   AS SchemaName,
                   t.name                                   AS Name,
                   CAST(0 AS bit)                           AS IsView,
                   USER_NAME(COALESCE(t.principal_id, s.principal_id)) AS Owner,
                   CAST(t.object_id AS varchar(20))         AS NativeObjectId,
                   CAST(NULL AS nvarchar(4000))             AS Comment
            FROM sys.tables t
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0 AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            UNION ALL
            SELECT s.name,
                   v.name,
                   CAST(1 AS bit),
                   USER_NAME(COALESCE(v.principal_id, s.principal_id)),
                   CAST(v.object_id AS varchar(20)),
                   CAST(NULL AS nvarchar(4000))
            FROM sys.views v
            JOIN sys.schemas s ON s.schema_id = v.schema_id
            WHERE v.is_ms_shipped = 0 AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            ORDER BY SchemaName, Name
            """;

        return QueryAsync<TableRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<ColumnRow>> ReadColumnsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // max_length viene en bytes: los tipos Unicode ocupan 2 por carácter y -1 significa (max).
        var sql = $"""
            SELECT s.name                                     AS SchemaName,
                   o.name                                     AS TableName,
                   c.name                                     AS Name,
                   c.column_id                                AS NativeOrdinal,
                   ty.name                                    AS NativeTypeName,
                   CASE
                       WHEN ty.name IN ('nvarchar','nchar','varchar','char','varbinary','binary')
                           THEN CONCAT(ty.name, '(', CASE WHEN c.max_length = -1 THEN 'max'
                                                          WHEN ty.name IN ('nvarchar','nchar') THEN CAST(c.max_length / 2 AS varchar(10))
                                                          ELSE CAST(c.max_length AS varchar(10)) END, ')')
                       WHEN ty.name IN ('decimal','numeric')
                           THEN CONCAT(ty.name, '(', c.precision, ',', c.scale, ')')
                       ELSE ty.name
                   END                                        AS RawDeclaration,
                   CASE WHEN c.max_length = -1 THEN -1
                        WHEN ty.name IN ('nvarchar','nchar') THEN c.max_length / 2
                        WHEN ty.name IN ('varchar','char','varbinary','binary') THEN c.max_length
                        ELSE NULL END                         AS MaxLength,
                   NULLIF(c.precision, 0)                     AS Precision,
                   CASE WHEN ty.name IN ('decimal','numeric','money','smallmoney','time','datetime2','datetimeoffset')
                        THEN c.scale ELSE NULL END            AS Scale,
                   c.is_nullable                              AS IsNullable,
                   dc.definition                              AS DefaultExpression,
                   c.is_identity                              AS IsAutoIncrement,
                   c.is_computed                              AS IsComputed,
                   c.collation_name                           AS Collation,
                   CAST(c.column_id AS varchar(20))           AS NativeObjectId,
                   CAST(NULL AS nvarchar(4000))               AS Comment
            FROM sys.columns c
            JOIN sys.objects o ON o.object_id = c.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            ORDER BY s.name, o.name, c.column_id
            """;

        return QueryAsync<ColumnRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<IndexRow>> ReadIndexesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT s.name                             AS SchemaName,
                   o.name                             AS TableName,
                   i.name                             AS IndexName,
                   c.name                             AS ColumnName,
                   ic.key_ordinal                     AS Position,
                   ic.is_descending_key               AS IsDescending,
                   i.is_unique                        AS IsUnique,
                   i.is_primary_key                   AS IsPrimaryKey,
                   CAST(CASE WHEN i.type_desc = 'CLUSTERED' THEN 1 ELSE 0 END AS bit) AS IsClustered
            FROM sys.indexes i
            JOIN sys.objects o ON o.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.type <> 0 AND i.is_hypothetical = 0 AND ic.is_included_column = 0
              AND o.is_ms_shipped = 0 AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            ORDER BY s.name, o.name, i.name, ic.key_ordinal
            """;

        return QueryAsync<IndexRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<ForeignKeyRow>> ReadForeignKeysAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT fk.name                            AS ConstraintName,
                   cs.name                            AS ChildSchema,
                   ct.name                            AS ChildTable,
                   cc.name                            AS ChildColumn,
                   ps.name                            AS ParentSchema,
                   pt.name                            AS ParentTable,
                   pc.name                            AS ParentColumn,
                   fkc.constraint_column_id           AS Position,
                   fk.delete_referential_action_desc  AS OnDelete,
                   fk.update_referential_action_desc  AS OnUpdate
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.tables ct ON ct.object_id = fk.parent_object_id
            JOIN sys.schemas cs ON cs.schema_id = ct.schema_id
            JOIN sys.columns cc ON cc.object_id = fkc.parent_object_id AND cc.column_id = fkc.parent_column_id
            JOIN sys.tables pt ON pt.object_id = fk.referenced_object_id
            JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
            JOIN sys.columns pc ON pc.object_id = fkc.referenced_object_id AND pc.column_id = fkc.referenced_column_id
            WHERE {SystemSchemaFilter.Replace("s.name", "cs.name")}
              {SchemaFilter("cs.name", options)}
            ORDER BY fk.name, fkc.constraint_column_id
            """;

        return QueryAsync<ForeignKeyRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<RowCountRow>> ReadRowCountEstimatesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // sys.dm_db_partition_stats exige VIEW DATABASE STATE; si falta, la captura degrada
        // y lo reporta como hueco en vez de fallar (ADR-006).
        var sql = $"""
            SELECT s.name                    AS SchemaName,
                   t.name                    AS TableName,
                   SUM(ps.row_count)         AS RowCountEstimate
            FROM sys.dm_db_partition_stats ps
            JOIN sys.tables t ON t.object_id = ps.object_id
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE ps.index_id IN (0, 1) AND t.is_ms_shipped = 0 AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            GROUP BY s.name, t.name
            """;

        return QueryAsync<RowCountRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override async Task<CatalogComments> ReadCommentsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // Los comentarios viven en propiedades extendidas: catálogo aparte y opcional.
        var sql = $"""
            SELECT s.name                                        AS SchemaName,
                   o.name                                        AS TableName,
                   c.name                                        AS ColumnName,
                   CAST(ep.value AS nvarchar(4000))              AS Description
            FROM sys.extended_properties ep
            JOIN sys.objects o ON o.object_id = ep.major_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.columns c ON c.object_id = ep.major_id AND c.column_id = ep.minor_id AND ep.minor_id > 0
            WHERE ep.class = 1 AND ep.name = 'MS_Description'
              AND o.type IN ('U', 'V') AND {SystemSchemaFilter}
              {SchemaFilter("s.name", options)}
            """;

        var rows = await QueryAsync<CommentRow>(connection, sql, SchemaParameters(options), options, cancellationToken)
            .ConfigureAwait(false);

        var comments = new CatalogComments();
        foreach (var row in rows.Where(r => !string.IsNullOrWhiteSpace(r.Description)))
        {
            if (string.IsNullOrEmpty(row.ColumnName))
            {
                comments.AddTable(new QualifiedTableName(row.SchemaName, row.TableName), row.Description!);
            }
            else
            {
                comments.AddColumn(new ColumnRef(row.SchemaName, row.TableName, row.ColumnName), row.Description!);
            }
        }

        return comments;
    }

    private sealed class CommentRow
    {
        public string SchemaName { get; init; } = string.Empty;
        public string TableName { get; init; } = string.Empty;
        public string? ColumnName { get; init; }
        public string? Description { get; init; }
    }
}
