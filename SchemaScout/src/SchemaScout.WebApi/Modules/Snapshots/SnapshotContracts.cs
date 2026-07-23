using System.Text.Json;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.Snapshots;

// Los From(row) de este módulo son el punto de conversión row → contrato: los rows de Dapper
// declaran los tipos crudos del reader (DateTime UTC, long para COUNT()) y aquí se pasan a la
// forma pública del JSON (DateTimeOffset, int), que no cambia.
public sealed record SnapshotSummaryResponse(
    Guid Id, Guid DataSourceId, DateTimeOffset CapturedAt, string EngineVersion, int ModelVersion,
    string Status, int TableCount)
{
    public static SnapshotSummaryResponse From(SnapshotSummaryRow row) => new(
        row.Id, row.DataSourceId, row.CapturedAt.AsUtcOffset(), row.EngineVersion, row.ModelVersion,
        row.Status, (int)row.TableCount);
}

public sealed record CatalogGapResponse(string CatalogName, string Impact, string Reason)
{
    public static CatalogGapResponse From(CatalogGapRow row) => new(row.CatalogName, row.Impact, row.Reason);
}

public sealed record SnapshotDetailResponse(SnapshotSummaryResponse Snapshot, IReadOnlyList<CatalogGapResponse> Gaps);

public sealed record TableSummaryResponse(Guid Id, string SchemaName, string TableName, string ObjectKind, long? RowCountEstimate, int ColumnCount)
{
    public static TableSummaryResponse From(TableSummaryRow row) => new(
        row.Id, row.SchemaName, row.TableName, row.ObjectKind, row.RowCountEstimate, (int)row.ColumnCount);
}

public sealed record ColumnResponse(
    string ColumnName, int Ordinal, string NativeType, string NormalizedType, string MappingPolicy,
    string? MappingNote, JsonElement TypeFacets, string? CollationName, int? MaxLength, int? NumericPrecision,
    int? NumericScale, bool IsNullable, bool IsPrimaryKey, bool IsAutoIncrement, bool IsComputed,
    string? ColumnComment, string? DefaultExpr)
{
    public static ColumnResponse From(ColumnRow row) => new(
        row.ColumnName, row.Ordinal, row.NativeType, row.NormalizedType, row.MappingPolicy, row.MappingNote,
        JsonDocument.Parse(row.TypeFacets).RootElement, row.CollationName, row.MaxLength, row.NumericPrecision,
        row.NumericScale, row.IsNullable, row.IsPrimaryKey, row.IsAutoIncrement, row.IsComputed,
        row.ColumnComment, row.DefaultExpr);
}

public sealed record SchemaGraphNodeResponse(
    Guid Id, string SchemaName, string TableName, string ObjectKind, long? RowCountEstimate, int ColumnCount)
{
    public static SchemaGraphNodeResponse From(SchemaGraphNodeRow row) => new(
        row.Id, row.SchemaName, row.TableName, row.ObjectKind, row.RowCountEstimate, (int)row.ColumnCount);
}

/// <summary>
/// Arista del grafo de esquema. <c>Origin</c> es <c>"declared"</c> o <c>"inferred"</c>.
/// Para <c>"declared"</c>: <c>ConstraintName</c>/<c>OnDelete</c>/<c>OnUpdate</c> vienen poblados,
/// <c>CompositeScore</c>/<c>Status</c> son null. Para <c>"inferred"</c>: al revés.
/// </summary>
public sealed record SchemaGraphEdgeResponse(
    Guid Id, string Origin, string ChildSchema, string ChildTable, string[] ChildColumns,
    string ParentSchema, string ParentTable, string[] ParentColumns,
    string? ConstraintName, string? OnDelete, string? OnUpdate, float? CompositeScore, string? Status)
{
    public static SchemaGraphEdgeResponse From(SchemaGraphEdgeRow row) => new(
        row.Id, row.Origin, row.ChildSchema, row.ChildTable, row.ChildColumns, row.ParentSchema, row.ParentTable,
        row.ParentColumns, row.ConstraintName, row.OnDelete, row.OnUpdate, row.CompositeScore, row.Status);
}

public sealed record SchemaGraphResponse(
    IReadOnlyList<SchemaGraphNodeResponse> Nodes, IReadOnlyList<SchemaGraphEdgeResponse> Edges, Guid? InferenceRunId)
{
    public static SchemaGraphResponse From(SchemaGraphResult result) => new(
        result.Nodes.Select(SchemaGraphNodeResponse.From).ToList(),
        result.Edges.Select(SchemaGraphEdgeResponse.From).ToList(),
        result.InferenceRunId);
}
