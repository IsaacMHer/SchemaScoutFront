using Dapper;
using Npgsql;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Read model de exploración de snapshots (ADR-010, §5 arquitectura): consulta el metadata store
/// directamente, nunca rehidrata el agregado <c>SchemaSnapshot</c> — con miles de columnas por
/// snapshot, cargarlo completo para listar tablas o columnas sería el antipatrón que CQRS-lite
/// existe para evitar. Solo lectura; las mutaciones de snapshot pasan por <c>ISnapshotRepository</c>.
/// </summary>
public sealed class SnapshotReadModel(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<SnapshotSummaryRow>> ListByDataSourceAsync(
        Guid dataSourceId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT s.id AS "Id", s.data_source_id AS "DataSourceId", s.captured_at AS "CapturedAt",
                   s.engine_version AS "EngineVersion", s.model_version AS "ModelVersion", s.status AS "Status",
                   (SELECT COUNT(*) FROM snapshot_table t WHERE t.snapshot_id = s.id) AS "TableCount"
            FROM schema_snapshot s
            WHERE s.data_source_id = @DataSourceId
            ORDER BY s.captured_at DESC
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SnapshotSummaryRow>(
            new CommandDefinition(sql, new { DataSourceId = dataSourceId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<SnapshotSummaryRow?> GetSummaryAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT s.id AS "Id", s.data_source_id AS "DataSourceId", s.captured_at AS "CapturedAt",
                   s.engine_version AS "EngineVersion", s.model_version AS "ModelVersion", s.status AS "Status",
                   (SELECT COUNT(*) FROM snapshot_table t WHERE t.snapshot_id = s.id) AS "TableCount"
            FROM schema_snapshot s
            WHERE s.id = @SnapshotId
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<SnapshotSummaryRow>(
            new CommandDefinition(sql, new { SnapshotId = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CatalogGapRow>> ListGapsAsync(Guid snapshotId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT catalog_name AS "CatalogName", impact AS "Impact", reason AS "Reason"
            FROM snapshot_catalog_gap WHERE snapshot_id = @SnapshotId
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<CatalogGapRow>(
            new CommandDefinition(sql, new { SnapshotId = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    /// <summary>Página de tablas de un snapshot, opcionalmente filtradas por esquema o por substring del nombre.</summary>
    public async Task<(IReadOnlyList<TableSummaryRow> Items, int TotalCount)> ListTablesAsync(
        Guid snapshotId, string? schema, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT t.id AS "Id", t.schema_name AS "SchemaName", t.table_name AS "TableName",
                   t.object_kind AS "ObjectKind", t.row_count_est AS "RowCountEstimate",
                   (SELECT COUNT(*) FROM snapshot_column c WHERE c.table_id = t.id) AS "ColumnCount",
                   COUNT(*) OVER() AS "TotalCount"
            FROM snapshot_table t
            WHERE t.snapshot_id = @SnapshotId
              AND (@Schema::text IS NULL OR t.schema_name = @Schema)
              AND (@Search::text IS NULL OR t.table_name ILIKE '%' || @Search || '%')
            ORDER BY t.schema_name, t.table_name
            OFFSET @Offset LIMIT @PageSize
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await connection.QueryAsync<TableSummaryRow>(new CommandDefinition(sql, new
        {
            SnapshotId = snapshotId,
            Schema = schema,
            Search = search,
            Offset = (page - 1) * pageSize,
            PageSize = pageSize
        }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return (rows, rows.Count > 0 ? (int)rows[0].TotalCount : 0);
    }

    public async Task<IReadOnlyList<ColumnRow>> ListColumnsAsync(
        Guid snapshotId, string schema, string table, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT c.column_name AS "ColumnName", c.ordinal AS "Ordinal", c.native_type AS "NativeType",
                   c.normalized_type AS "NormalizedType", c.mapping_policy AS "MappingPolicy",
                   c.mapping_note AS "MappingNote", c.type_facets::text AS "TypeFacets",
                   c.collation_name AS "CollationName", c.max_length AS "MaxLength",
                   c.numeric_precision AS "NumericPrecision", c.numeric_scale AS "NumericScale",
                   c.is_nullable AS "IsNullable", c.is_primary_key AS "IsPrimaryKey",
                   c.is_auto_increment AS "IsAutoIncrement", c.is_computed AS "IsComputed",
                   c.column_comment AS "ColumnComment", c.default_expr AS "DefaultExpr"
            FROM snapshot_column c
            JOIN snapshot_table t ON t.id = c.table_id
            WHERE t.snapshot_id = @SnapshotId AND t.schema_name = @Schema AND t.table_name = @Table
            ORDER BY c.ordinal
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ColumnRow>(new CommandDefinition(sql, new
        {
            SnapshotId = snapshotId,
            Schema = schema,
            Table = table
        }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToList();
    }

    /// <summary>
    /// Grafo completo del snapshot para el visualizador: nodos = todas sus tablas; aristas = unión
    /// de FKs DECLARADAS (siempre, desde <c>snapshot_foreign_key</c>) + hipótesis INFERIDAS del run
    /// indicado, o el último run 'complete' de este snapshot si <paramref name="runId"/> es null.
    /// Proyección de solo lectura sobre lo ya persistido — nunca recalcula ni vuelve a correr el
    /// pipeline de inferencia. Sin paginar a propósito: son metadatos de hasta ~800 tablas (JSON
    /// pequeño), no filas de datos del cliente — el frontend es responsable de clustering, colapso
    /// de grupos y virtualización sobre ese payload.
    /// </summary>
    public async Task<SchemaGraphResult> GetSchemaGraphAsync(
        Guid snapshotId, Guid? runId, string? status, double? minScore, CancellationToken cancellationToken = default)
    {
        const string nodesSql = """
            SELECT t.id AS "Id", t.schema_name AS "SchemaName", t.table_name AS "TableName",
                   t.object_kind AS "ObjectKind", t.row_count_est AS "RowCountEstimate",
                   (SELECT COUNT(*) FROM snapshot_column c WHERE c.table_id = t.id) AS "ColumnCount"
            FROM snapshot_table t
            WHERE t.snapshot_id = @SnapshotId
            ORDER BY t.schema_name, t.table_name
            """;

        const string declaredEdgesSql = """
            SELECT fk.id AS "Id", 'declared' AS "Origin",
                   fk.child_schema AS "ChildSchema", fk.child_table AS "ChildTable",
                   ARRAY_AGG(fkc.child_column ORDER BY fkc.position) AS "ChildColumns",
                   fk.parent_schema AS "ParentSchema", fk.parent_table AS "ParentTable",
                   ARRAY_AGG(fkc.parent_column ORDER BY fkc.position) AS "ParentColumns",
                   fk.constraint_name AS "ConstraintName", fk.on_delete AS "OnDelete", fk.on_update AS "OnUpdate",
                   NULL::real AS "CompositeScore", NULL::text AS "Status"
            FROM snapshot_foreign_key fk
            JOIN snapshot_foreign_key_column fkc ON fkc.foreign_key_id = fk.id
            WHERE fk.snapshot_id = @SnapshotId
            GROUP BY fk.id
            """;

        const string latestRunSql = """
            SELECT id FROM inference_run
            WHERE snapshot_id = @SnapshotId AND status = 'complete'
            ORDER BY finished_at DESC NULLS LAST
            LIMIT 1
            """;

        const string inferredEdgesSql = """
            SELECT h.id AS "Id", 'inferred' AS "Origin",
                   h.child_schema AS "ChildSchema", h.child_table AS "ChildTable", h.child_columns AS "ChildColumns",
                   h.parent_schema AS "ParentSchema", h.parent_table AS "ParentTable", h.parent_columns AS "ParentColumns",
                   NULL::text AS "ConstraintName", NULL::text AS "OnDelete", NULL::text AS "OnUpdate",
                   h.composite_score AS "CompositeScore", h.status AS "Status"
            FROM relationship_hypothesis h
            WHERE h.run_id = @RunId
              AND (@Status::text IS NULL OR h.status = @Status)
              AND (@MinScore::real IS NULL OR h.composite_score >= @MinScore)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var nodes = (await connection.QueryAsync<SchemaGraphNodeRow>(new CommandDefinition(
            nodesSql, new { SnapshotId = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var edges = (await connection.QueryAsync<SchemaGraphEdgeRow>(new CommandDefinition(
            declaredEdgesSql, new { SnapshotId = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var effectiveRunId = runId ?? await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            latestRunSql, new { SnapshotId = snapshotId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (effectiveRunId is { } resolvedRunId)
        {
            var inferredEdges = await connection.QueryAsync<SchemaGraphEdgeRow>(new CommandDefinition(inferredEdgesSql, new
            {
                RunId = resolvedRunId,
                Status = status,
                MinScore = minScore
            }, cancellationToken: cancellationToken)).ConfigureAwait(false);
            edges.AddRange(inferredEdges);
        }

        return new SchemaGraphResult(nodes, edges, effectiveRunId);
    }
}

/// <summary>
/// Regla de TODOS los rows posicionales de Dapper en esta capa: declaran EXACTAMENTE el tipo CLR
/// que entrega el reader de Npgsql, columna a columna — Dapper busca un constructor con match
/// exacto de nombre y tipo, sin conversiones implícitas. En concreto: <c>timestamptz</c> →
/// <see cref="DateTime"/> (Kind=Utc, nunca DateTimeOffset), <c>COUNT()</c>/<c>SUM()</c> de bigint →
/// <see cref="long"/>, <c>real</c> → <see cref="float"/>. La conversión a los tipos del contrato
/// JSON (DateTimeOffset, int) vive en el mapeo explícito de la WebApi, DESPUÉS de materializar.
/// </summary>
public sealed record SnapshotSummaryRow(
    Guid Id, Guid DataSourceId, DateTime CapturedAt, string EngineVersion,
    int ModelVersion, string Status, long TableCount);

public sealed record CatalogGapRow(string CatalogName, string Impact, string Reason);

public sealed record TableSummaryRow(
    Guid Id, string SchemaName, string TableName, string ObjectKind,
    long? RowCountEstimate, long ColumnCount, long TotalCount);

public sealed record ColumnRow(
    string ColumnName, int Ordinal, string NativeType, string NormalizedType, string MappingPolicy,
    string? MappingNote, string TypeFacets, string? CollationName, int? MaxLength, int? NumericPrecision,
    int? NumericScale, bool IsNullable, bool IsPrimaryKey, bool IsAutoIncrement, bool IsComputed,
    string? ColumnComment, string? DefaultExpr);

public sealed record SchemaGraphNodeRow(
    Guid Id, string SchemaName, string TableName, string ObjectKind, long? RowCountEstimate, long ColumnCount);

/// <summary>
/// Arista del grafo de esquema. <c>Origin</c> es <c>"declared"</c> o <c>"inferred"</c>; los campos de
/// FK declarada y los de hipótesis inferida son mutuamente excluyentes según origen.
/// SIN constructor posicional a propósito: <c>ChildColumns</c>/<c>ParentColumns</c> vienen de columnas
/// <c>text[]</c> (soportan FKs/hipótesis compuestas), y Npgsql reporta <c>GetFieldType</c> para arrays
/// como <see cref="Array"/> en vez de <c>string[]</c>. El matcher de constructores posicionales de
/// Dapper exige igualdad exacta de tipo por columna y revienta con esa discrepancia; la ruta de
/// asignación por propiedades no la sufre porque no depende de <c>GetFieldType</c> para decidir cómo
/// materializar, solo convierte el valor real ya devuelto por <c>GetValue</c>.
/// </summary>
public sealed record SchemaGraphEdgeRow
{
    public Guid Id { get; init; }
    public string Origin { get; init; } = string.Empty;
    public string ChildSchema { get; init; } = string.Empty;
    public string ChildTable { get; init; } = string.Empty;
    public string[] ChildColumns { get; init; } = [];
    public string ParentSchema { get; init; } = string.Empty;
    public string ParentTable { get; init; } = string.Empty;
    public string[] ParentColumns { get; init; } = [];
    public string? ConstraintName { get; init; }
    public string? OnDelete { get; init; }
    public string? OnUpdate { get; init; }
    public float? CompositeScore { get; init; }
    public string? Status { get; init; }
}

public sealed record SchemaGraphResult(
    IReadOnlyList<SchemaGraphNodeRow> Nodes, IReadOnlyList<SchemaGraphEdgeRow> Edges, Guid? InferenceRunId);
