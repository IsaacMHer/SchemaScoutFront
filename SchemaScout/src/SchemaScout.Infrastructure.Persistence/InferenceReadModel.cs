using System.Text.Json;
using Dapper;
using Npgsql;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Read model de exploración de runs de inferencia (ADR-010, §5 arquitectura): lista hipótesis y
/// sirve el grafo por SQL directo contra <c>relationship_hypothesis</c>, nunca rehidratando el
/// agregado <c>InferenceRun</c> completo (eso es exclusivo de <c>IInferenceRepository</c>, reservado
/// a <c>ReviewHypothesis</c>). El grafo sirve vecindarios acotados por profundidad — nunca el grafo
/// completo por defecto (riesgo R9, §5).
/// </summary>
public sealed class InferenceReadModel(NpgsqlDataSource dataSource)
{
    public async Task<InferenceRunSummaryRow?> GetRunSummaryAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ir.id AS "Id", ir.snapshot_id AS "SnapshotId", ss.data_source_id AS "DataSourceId",
                   ir.started_at AS "StartedAt", ir.finished_at AS "FinishedAt", ir.status AS "Status",
                   COUNT(*) FILTER (WHERE h.status = 'proposed') AS "ProposedCount",
                   COUNT(*) FILTER (WHERE h.status = 'confirmed') AS "ConfirmedCount",
                   COUNT(*) FILTER (WHERE h.status = 'rejected') AS "RejectedCount"
            FROM inference_run ir
            JOIN schema_snapshot ss ON ss.id = ir.snapshot_id
            LEFT JOIN relationship_hypothesis h ON h.run_id = ir.id
            WHERE ir.id = @RunId
            GROUP BY ir.id, ir.snapshot_id, ss.data_source_id, ir.started_at, ir.finished_at, ir.status
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<InferenceRunSummaryRow>(
            new CommandDefinition(sql, new { RunId = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<(IReadOnlyList<HypothesisSummaryRow> Items, int TotalCount)> ListHypothesesAsync(
        Guid runId, string? status, double? minScore, string? table, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT h.id AS "Id", h.child_schema AS "ChildSchema", h.child_table AS "ChildTable",
                   h.child_columns AS "ChildColumns", h.parent_schema AS "ParentSchema",
                   h.parent_table AS "ParentTable", h.parent_columns AS "ParentColumns",
                   h.name_similarity AS "NameSimilarity", h.jaccard_estimate AS "JaccardEstimate",
                   h.containment_child AS "ContainmentChild", h.type_compatibility AS "TypeCompatibility",
                   h.composite_score AS "CompositeScore", h.status AS "Status",
                   h.reviewed_by AS "ReviewedBy", h.reviewed_at AS "ReviewedAt", h.review_note AS "ReviewNote",
                   COUNT(*) OVER() AS "TotalCount"
            FROM relationship_hypothesis h
            WHERE h.run_id = @RunId
              AND (@Status::text IS NULL OR h.status = @Status)
              AND (@MinScore::real IS NULL OR h.composite_score >= @MinScore)
              AND (@Table::text IS NULL OR h.child_table = @Table OR h.parent_table = @Table)
            ORDER BY h.composite_score DESC
            OFFSET @Offset LIMIT @PageSize
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = (await connection.QueryAsync<HypothesisSummaryRow>(new CommandDefinition(sql, new
        {
            RunId = runId,
            Status = status,
            MinScore = minScore,
            Table = table,
            Offset = (page - 1) * pageSize,
            PageSize = pageSize
        }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return (rows, rows.Count > 0 ? (int)rows[0].TotalCount : 0);
    }

    /// <summary>
    /// Subgrafo a <paramref name="depth"/> saltos desde (<paramref name="schema"/>, <paramref name="table"/>),
    /// siguiendo únicamente hipótesis del run (sin FKs declaradas: es "el grafo inferido", no el diagrama
    /// entero de esquema). CTE recursiva para los nodos alcanzables + una consulta de aristas acotada a
    /// ese conjunto de nodos.
    /// </summary>
    public async Task<GraphResult> GetNeighborhoodAsync(
        Guid runId, string schema, string table, int depth, string? status, double? minScore,
        CancellationToken cancellationToken = default)
    {
        const string nodesSql = """
            WITH RECURSIVE reachable(schema_name, table_name, depth) AS (
                SELECT @Schema::text, @Table::text, 0
                UNION
                SELECT
                    CASE WHEN h.child_schema = r.schema_name AND h.child_table = r.table_name
                         THEN h.parent_schema ELSE h.child_schema END,
                    CASE WHEN h.child_schema = r.schema_name AND h.child_table = r.table_name
                         THEN h.parent_table ELSE h.child_table END,
                    r.depth + 1
                FROM reachable r
                JOIN relationship_hypothesis h
                    ON h.run_id = @RunId
                   AND ((h.child_schema = r.schema_name AND h.child_table = r.table_name)
                     OR (h.parent_schema = r.schema_name AND h.parent_table = r.table_name))
                WHERE r.depth < @Depth
                  AND (@Status::text IS NULL OR h.status = @Status)
                  AND (@MinScore::real IS NULL OR h.composite_score >= @MinScore)
            )
            SELECT schema_name AS "SchemaName", table_name AS "TableName", MIN(depth) AS "Depth"
            FROM reachable
            GROUP BY schema_name, table_name
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var nodes = (await connection.QueryAsync<GraphNode>(new CommandDefinition(nodesSql, new
        {
            RunId = runId,
            Schema = schema,
            Table = table,
            Depth = depth,
            Status = status,
            MinScore = minScore
        }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        if (nodes.Count == 0)
        {
            return new GraphResult([], []);
        }

        const string edgesSql = """
            WITH nodes(schema_name, table_name) AS (
                SELECT * FROM UNNEST(@Schemas::text[], @Tables::text[])
            )
            SELECT h.id AS "Id", h.child_schema AS "ChildSchema", h.child_table AS "ChildTable",
                   h.child_columns AS "ChildColumns", h.parent_schema AS "ParentSchema",
                   h.parent_table AS "ParentTable", h.parent_columns AS "ParentColumns",
                   h.composite_score AS "CompositeScore", h.status AS "Status"
            FROM relationship_hypothesis h
            JOIN nodes cn ON cn.schema_name = h.child_schema AND cn.table_name = h.child_table
            JOIN nodes pn ON pn.schema_name = h.parent_schema AND pn.table_name = h.parent_table
            WHERE h.run_id = @RunId
              AND (@Status::text IS NULL OR h.status = @Status)
              AND (@MinScore::real IS NULL OR h.composite_score >= @MinScore)
            """;

        var edges = (await connection.QueryAsync<GraphEdge>(new CommandDefinition(edgesSql, new
        {
            Schemas = nodes.Select(n => n.SchemaName).ToArray(),
            Tables = nodes.Select(n => n.TableName).ToArray(),
            RunId = runId,
            Status = status,
            MinScore = minScore
        }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        return new GraphResult(nodes, edges);
    }

    /// <summary>
    /// Desglose completo de evidencia de una hipótesis (panel de revisión del frontend): cada señal
    /// con su LLR, peso y rationale, más el resto del envoltorio ya persistido en
    /// <c>relationship_hypothesis.evidence</c> (clase, motivo de tope, verificación). Proyección de
    /// solo lectura: deserializa lo que el pipeline ya calculó, nunca vuelve a correr inferencia.
    /// </summary>
    public async Task<HypothesisEvidenceRow?> GetEvidenceAsync(Guid hypothesisId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT h.id AS "Id", h.child_schema AS "ChildSchema", h.child_table AS "ChildTable",
                   h.child_columns AS "ChildColumns", h.parent_schema AS "ParentSchema",
                   h.parent_table AS "ParentTable", h.parent_columns AS "ParentColumns",
                   h.composite_score AS "CompositeScore", h.status AS "Status",
                   h.evidence::text AS "EvidenceJson"
            FROM relationship_hypothesis h
            WHERE h.id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var raw = await connection.QuerySingleOrDefaultAsync<RawHypothesisEvidenceRow>(new CommandDefinition(
            sql, new { Id = hypothesisId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (raw is null)
        {
            return null;
        }

        var envelope = JsonSerializer.Deserialize<HypothesisEvidenceEnvelope>(raw.EvidenceJson, HypothesisEvidenceEnvelope.JsonOptions)
            ?? throw new InvalidOperationException($"Evidence envelope corrupto para la hipótesis {hypothesisId}.");

        return new HypothesisEvidenceRow(
            raw.Id, raw.ChildSchema, raw.ChildTable, raw.ChildColumns, raw.ParentSchema, raw.ParentTable, raw.ParentColumns,
            raw.CompositeScore, raw.Status, envelope.Class, envelope.ClassCapReason, envelope.VerificationPassed,
            envelope.LowPowerReason, envelope.Name, envelope.Type, envelope.Cardinality, envelope.Values, envelope.Breakdown);
    }
}

/// <summary>Row posicional de Dapper: tipos EXACTOS del reader (timestamptz → DateTime UTC,
/// COUNT() → long, real → float) — ver el comentario de <see cref="SnapshotSummaryRow"/>.</summary>
public sealed record InferenceRunSummaryRow(
    Guid Id, Guid SnapshotId, Guid DataSourceId, DateTime StartedAt, DateTime? FinishedAt,
    string Status, long ProposedCount, long ConfirmedCount, long RejectedCount);

/// <summary>
/// SIN constructor posicional a propósito: <c>ChildColumns</c>/<c>ParentColumns</c> son <c>text[]</c>
/// (hipótesis compuestas) y Npgsql reporta su <c>GetFieldType</c> como <see cref="Array"/>, no
/// <c>string[]</c> — el matcher posicional de Dapper exige igualdad exacta y revienta con esa
/// discrepancia (mismo caso que <see cref="SchemaGraphEdgeRow"/>). La ruta de propiedades no depende
/// de <c>GetFieldType</c> para decidir cómo materializar.
/// </summary>
public sealed record HypothesisSummaryRow
{
    public Guid Id { get; init; }
    public string ChildSchema { get; init; } = string.Empty;
    public string ChildTable { get; init; } = string.Empty;
    public string[] ChildColumns { get; init; } = [];
    public string ParentSchema { get; init; } = string.Empty;
    public string ParentTable { get; init; } = string.Empty;
    public string[] ParentColumns { get; init; } = [];
    public float NameSimilarity { get; init; }
    public float? JaccardEstimate { get; init; }
    public float? ContainmentChild { get; init; }
    public float TypeCompatibility { get; init; }
    public float CompositeScore { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? ReviewedBy { get; init; }
    public DateTime? ReviewedAt { get; init; }
    public string? ReviewNote { get; init; }
    public long TotalCount { get; init; }
}

public sealed record GraphNode(string SchemaName, string TableName, int Depth);

/// <summary>SIN constructor posicional: mismo motivo que <see cref="HypothesisSummaryRow"/>.</summary>
public sealed record GraphEdge
{
    public Guid Id { get; init; }
    public string ChildSchema { get; init; } = string.Empty;
    public string ChildTable { get; init; } = string.Empty;
    public string[] ChildColumns { get; init; } = [];
    public string ParentSchema { get; init; } = string.Empty;
    public string ParentTable { get; init; } = string.Empty;
    public string[] ParentColumns { get; init; } = [];
    public float CompositeScore { get; init; }
    public string Status { get; init; } = string.Empty;
}

public sealed record GraphResult(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges);

/// <summary>
/// Fila cruda leída de <c>relationship_hypothesis</c>, con el jsonb de evidencia aún sin deserializar.
/// SIN constructor posicional: mismo motivo que <see cref="HypothesisSummaryRow"/>.
/// </summary>
internal sealed record RawHypothesisEvidenceRow
{
    public Guid Id { get; init; }
    public string ChildSchema { get; init; } = string.Empty;
    public string ChildTable { get; init; } = string.Empty;
    public string[] ChildColumns { get; init; } = [];
    public string ParentSchema { get; init; } = string.Empty;
    public string ParentTable { get; init; } = string.Empty;
    public string[] ParentColumns { get; init; } = [];
    public float CompositeScore { get; init; }
    public string Status { get; init; } = string.Empty;
    public string EvidenceJson { get; init; } = "{}";
}

/// <summary>Desglose de evidencia de una hipótesis, ya deserializado desde el envoltorio jsonb persistido.</summary>
public sealed record HypothesisEvidenceRow(
    Guid Id, string ChildSchema, string ChildTable, string[] ChildColumns,
    string ParentSchema, string ParentTable, string[] ParentColumns,
    float CompositeScore, string Status, string Class, string? ClassCapReason, bool VerificationPassed,
    string? LowPowerReason, NameSimilarityEvidence Name, TypeCompatibilityEvidence Type,
    CardinalityEvidence Cardinality, ValueOverlapEvidence? Values, ScoreBreakdown Breakdown);
