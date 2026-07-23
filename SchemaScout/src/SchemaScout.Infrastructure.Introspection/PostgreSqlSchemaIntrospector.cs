using System.Data.Common;
using Dapper;
using Npgsql;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Introspección de PostgreSQL 12+. Usa pg_catalog en vez de information_schema porque este
/// último oculta las columnas sin privilegios y no expone oid, attnum ni reltuples.
/// </summary>
public sealed class PostgreSqlSchemaIntrospector(ISecretStore secretStore, ITypeMapper typeMapper)
    : SchemaIntrospectorBase(secretStore, typeMapper)
{
    private const string UserSchemaFilter = """
        n.nspname NOT IN ('pg_catalog', 'information_schema')
        AND n.nspname NOT LIKE 'pg\_toast%'
        AND n.nspname NOT LIKE 'pg\_temp%'
        """;

    public override DatabaseEngine Engine => DatabaseEngine.PostgreSql;

    protected override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    protected override async Task ApplyReadOnlySessionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(Command("SET default_transaction_read_only = on", null, options, cancellationToken))
            .ConfigureAwait(false);
    }

    protected override async Task<EngineCapabilities> ProbeCoreAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await ReadEngineVersionAsync(connection, options, cancellationToken).ConfigureAwait(false);

        // Se comprueban privilegios de escritura sobre tablas y CREATE a nivel de base. El
        // CREATE sobre el esquema 'public' se omite a propósito: hasta PostgreSQL 14 está
        // concedido a PUBLIC por defecto y produciría falsos positivos en toda instalación.
        const string privilegesSql = """
            SELECT (SELECT count(*)
                    FROM information_schema.table_privileges
                    WHERE grantee IN (current_user, 'PUBLIC')
                      AND privilege_type IN ('INSERT', 'UPDATE', 'DELETE', 'TRUNCATE'))          AS WriteGrants,
                   has_database_privilege(current_user, current_database(), 'CREATE')            AS CanCreate
            """;

        var privileges = await connection.QuerySingleAsync<PrivilegeRow>(
            Command(privilegesSql, null, options, cancellationToken)).ConfigureAwait(false);

        if (privileges.WriteGrants > 0 || privileges.CanCreate)
        {
            var offending = privileges.CanCreate ? "CREATE sobre la base" : $"{privileges.WriteGrants} grants de escritura sobre tablas";
            throw new ReadOnlyGuaranteeViolationException(
                "La credencial tiene permisos de escritura sobre la fuente y SchemaScout solo opera en lectura (ADR-006). " +
                $"Permiso infractor: {offending}");
        }

        return new EngineCapabilities(
            version,
            CanSampleWithoutFullScan: true,
            ExposesCatalogCardinality: true,
            ExposesStableObjectIds: true,
            ReadOnlyGuaranteeLevel.SessionEnforced);
    }

    private sealed class PrivilegeRow
    {
        public long WriteGrants { get; init; }
        public bool CanCreate { get; init; }
    }

    protected override async Task<string> ReadEngineVersionAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var version = await connection.ExecuteScalarAsync<string>(
            Command("SELECT 'PostgreSQL ' || current_setting('server_version')", null, options, cancellationToken))
            .ConfigureAwait(false);

        return version ?? "PostgreSQL (versión desconocida)";
    }

    protected override Task<IReadOnlyList<TableRow>> ReadTablesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT n.nspname                                AS "SchemaName",
                   c.relname                                AS "Name",
                   (c.relkind IN ('v', 'm'))                AS "IsView",
                   pg_get_userbyid(c.relowner)              AS "Owner",
                   c.oid::text                              AS "NativeObjectId",
                   obj_description(c.oid, 'pg_class')       AS "Comment"
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p', 'v', 'm')
              AND {UserSchemaFilter}
              {SchemaFilter("n.nspname", options)}
            ORDER BY n.nspname, c.relname
            """;

        return QueryAsync<TableRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override async Task<IReadOnlyList<ColumnRow>> ReadColumnsAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // atttypmod codifica longitud y precisión/escala; se decodifica aquí para no perderlas.
        // attnum tiene huecos tras DROP COLUMN: la clase base reasigna ordinales contiguos.
        var sql = $"""
            SELECT n.nspname                                                        AS "SchemaName",
                   c.relname                                                        AS "TableName",
                   a.attname                                                        AS "Name",
                   a.attnum                                                          AS "NativeOrdinal",
                   t.typname                                                        AS "NativeTypeName",
                   format_type(a.atttypid, a.atttypmod)                             AS "RawDeclaration",
                   CASE WHEN t.typname IN ('varchar', 'bpchar', 'char') AND a.atttypmod > 4
                        THEN a.atttypmod - 4 END                                    AS "MaxLength",
                   CASE WHEN t.typname = 'numeric' AND a.atttypmod > 4
                        THEN ((a.atttypmod - 4) >> 16) & 65535 END                  AS "Precision",
                   CASE WHEN t.typname = 'numeric' AND a.atttypmod > 4
                        THEN (a.atttypmod - 4) & 65535 END                          AS "Scale",
                   (NOT a.attnotnull)                                               AS "IsNullable",
                   pg_get_expr(d.adbin, d.adrelid)                                  AS "DefaultExpression",
                   (a.attidentity IN ('a', 'd')
                    OR COALESCE(pg_get_expr(d.adbin, d.adrelid), '') LIKE 'nextval(%') AS "IsAutoIncrement",
                   (a.attgenerated <> '')                                           AS "IsComputed",
                   col_description(c.oid, a.attnum)                                 AS "Comment",
                   col.collname                                                     AS "Collation",
                   a.attnum::text                                                   AS "NativeObjectId",
                   COALESCE((SELECT array_agg(e.enumlabel ORDER BY e.enumsortorder)
                             FROM pg_enum e WHERE e.enumtypid = t.oid), ARRAY[]::text[]) AS "EnumMembers",
                   CASE WHEN t.typcategory = 'A'
                        THEN (SELECT et.typname FROM pg_type et WHERE et.oid = t.typelem) END AS "ElementTypeName",
                   CASE WHEN t.typtype = 'd'
                        THEN (SELECT bt.typname FROM pg_type bt WHERE bt.oid = t.typbasetype) END AS "UnderlyingTypeName"
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_type t ON t.oid = a.atttypid
            LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            LEFT JOIN pg_collation col ON col.oid = a.attcollation
            WHERE a.attnum > 0 AND NOT a.attisdropped
              AND c.relkind IN ('r', 'p', 'v', 'm')
              AND {UserSchemaFilter}
              {SchemaFilter("n.nspname", options)}
            ORDER BY n.nspname, c.relname, a.attnum
            """;

        var rows = await QueryAsync<PgColumnRow>(connection, sql, SchemaParameters(options), options, cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(r => r.ToColumnRow()).ToList();
    }

    /// <summary>Npgsql devuelve text[]; se convierte aquí para que la fila común no dependa del proveedor.</summary>
    private sealed class PgColumnRow
    {
        public string SchemaName { get; init; } = string.Empty;
        public string TableName { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public int NativeOrdinal { get; init; }
        public string NativeTypeName { get; init; } = string.Empty;
        public string? RawDeclaration { get; init; }
        public int? MaxLength { get; init; }
        public int? Precision { get; init; }
        public int? Scale { get; init; }
        public bool IsNullable { get; init; }
        public string? DefaultExpression { get; init; }
        public bool IsAutoIncrement { get; init; }
        public bool IsComputed { get; init; }
        public string? Comment { get; init; }
        public string? Collation { get; init; }
        public string? NativeObjectId { get; init; }
        public string[]? EnumMembers { get; init; }
        public string? ElementTypeName { get; init; }
        public string? UnderlyingTypeName { get; init; }

        public ColumnRow ToColumnRow() => new()
        {
            SchemaName = SchemaName,
            TableName = TableName,
            Name = Name,
            NativeOrdinal = NativeOrdinal,
            NativeTypeName = NativeTypeName,
            RawDeclaration = RawDeclaration,
            MaxLength = MaxLength,
            Precision = Precision,
            Scale = Scale,
            IsNullable = IsNullable,
            DefaultExpression = DefaultExpression,
            IsAutoIncrement = IsAutoIncrement,
            IsComputed = IsComputed,
            Comment = Comment,
            Collation = Collation,
            NativeObjectId = NativeObjectId,
            EnumMembers = EnumMembers ?? [],
            ElementTypeName = ElementTypeName,
            UnderlyingTypeName = UnderlyingTypeName
        };
    }

    protected override Task<IReadOnlyList<IndexRow>> ReadIndexesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // PostgreSQL no tiene índices agrupados (CLUSTER es una reordenación puntual, no una
        // propiedad del índice): IsClustered es siempre false.
        var sql = $"""
            SELECT n.nspname                              AS "SchemaName",
                   tc.relname                             AS "TableName",
                   ic.relname                             AS "IndexName",
                   a.attname                              AS "ColumnName",
                   k.ord::int                             AS "Position",
                   ((ix.indoption[k.ord - 1] & 1) = 1)    AS "IsDescending",
                   ix.indisunique                         AS "IsUnique",
                   ix.indisprimary                        AS "IsPrimaryKey",
                   false                                  AS "IsClustered"
            FROM pg_index ix
            JOIN pg_class ic ON ic.oid = ix.indexrelid
            JOIN pg_class tc ON tc.oid = ix.indrelid
            JOIN pg_namespace n ON n.oid = tc.relnamespace
            JOIN LATERAL unnest(ix.indkey) WITH ORDINALITY AS k(attnum, ord) ON true
            JOIN pg_attribute a ON a.attrelid = tc.oid AND a.attnum = k.attnum
            WHERE ix.indislive
              AND {UserSchemaFilter}
              {SchemaFilter("n.nspname", options)}
            ORDER BY n.nspname, tc.relname, ic.relname, k.ord
            """;

        return QueryAsync<IndexRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<ForeignKeyRow>> ReadForeignKeysAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT con.conname                            AS "ConstraintName",
                   n.nspname                              AS "ChildSchema",
                   cc.relname                             AS "ChildTable",
                   ca.attname                             AS "ChildColumn",
                   pn.nspname                             AS "ParentSchema",
                   pc.relname                             AS "ParentTable",
                   pa.attname                             AS "ParentColumn",
                   k.ord::int                             AS "Position",
                   CASE con.confdeltype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT'
                                        WHEN 'c' THEN 'CASCADE'   WHEN 'n' THEN 'SET NULL'
                                        WHEN 'd' THEN 'SET DEFAULT' END AS "OnDelete",
                   CASE con.confupdtype WHEN 'a' THEN 'NO ACTION' WHEN 'r' THEN 'RESTRICT'
                                        WHEN 'c' THEN 'CASCADE'   WHEN 'n' THEN 'SET NULL'
                                        WHEN 'd' THEN 'SET DEFAULT' END AS "OnUpdate"
            FROM pg_constraint con
            JOIN pg_class cc ON cc.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = cc.relnamespace
            JOIN pg_class pc ON pc.oid = con.confrelid
            JOIN pg_namespace pn ON pn.oid = pc.relnamespace
            JOIN LATERAL unnest(con.conkey, con.confkey) WITH ORDINALITY AS k(child_attnum, parent_attnum, ord) ON true
            JOIN pg_attribute ca ON ca.attrelid = cc.oid AND ca.attnum = k.child_attnum
            JOIN pg_attribute pa ON pa.attrelid = pc.oid AND pa.attnum = k.parent_attnum
            WHERE con.contype = 'f'
              AND {UserSchemaFilter}
              {SchemaFilter("n.nspname", options)}
            ORDER BY con.conname, k.ord
            """;

        return QueryAsync<ForeignKeyRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }

    protected override Task<IReadOnlyList<RowCountRow>> ReadRowCountEstimatesAsync(DbConnection connection, IntrospectionOptions options, CancellationToken cancellationToken)
    {
        // reltuples viene del último ANALYZE; -1 significa "nunca analizada" y se reporta como
        // desconocida en vez de como cero. Nunca se ejecuta COUNT(*) (riesgo R4).
        var sql = $"""
            SELECT n.nspname                                                       AS "SchemaName",
                   c.relname                                                       AS "TableName",
                   CASE WHEN c.reltuples < 0 THEN NULL ELSE c.reltuples::bigint END AS "RowCountEstimate"
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p')
              AND {UserSchemaFilter}
              {SchemaFilter("n.nspname", options)}
            """;

        return QueryAsync<RowCountRow>(connection, sql, SchemaParameters(options), options, cancellationToken);
    }
}
