using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.Snapshots;

/// <summary>
/// Exploración de snapshots: todo por <see cref="SnapshotReadModel"/> (SQL directo), nunca
/// rehidratando el agregado <c>SchemaSnapshot</c> (ADR-010) — con miles de columnas por snapshot,
/// eso es exactamente el antipatrón que motivó CQRS-lite (§5 arquitectura).
/// </summary>
public static class SnapshotEndpoints
{
    public static IEndpointRouteBuilder MapSnapshotEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/data-sources/{dataSourceId:guid}/snapshots", ListByDataSourceAsync)
            .WithTags("Snapshots").RequireAuthorization(Policies.AnyRole)
            .WithSummary("Snapshots capturados de una fuente, más reciente primero.");

        var group = app.MapGroup("/api/snapshots").WithTags("Snapshots").RequireAuthorization(Policies.AnyRole);

        group.MapGet("/{id:guid}", GetAsync)
            .WithSummary("Resumen de un snapshot, incluidos los huecos de catálogo (ADR-012).");

        group.MapGet("/{id:guid}/tables", ListTablesAsync)
            .WithSummary("Página de tablas del snapshot, filtrable por esquema o substring del nombre.");

        group.MapGet("/{id:guid}/tables/{schema}/{table}/columns", ListColumnsAsync)
            .WithSummary("Columnas de una tabla del snapshot, en orden ordinal.");

        group.MapGet("/{id:guid}/schema-graph", GetSchemaGraphAsync)
            .WithSummary("Grafo completo del snapshot: nodos = todas las tablas; aristas = FKs declaradas "
                + "+ hipótesis inferidas (del run indicado o el último completo). Sin paginar: son metadatos, no filas.");

        return app;
    }

    private static async Task<IResult> ListByDataSourceAsync(
        Guid dataSourceId, SnapshotReadModel reads, CancellationToken cancellationToken)
    {
        var rows = await reads.ListByDataSourceAsync(dataSourceId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(rows.Select(SnapshotSummaryResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, SnapshotReadModel reads, CancellationToken cancellationToken)
    {
        var summary = await reads.GetSummaryAsync(id, cancellationToken).ConfigureAwait(false);
        if (summary is null)
        {
            return Results.NotFound();
        }

        var gaps = await reads.ListGapsAsync(id, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new SnapshotDetailResponse(SnapshotSummaryResponse.From(summary), gaps.Select(CatalogGapResponse.From).ToList()));
    }

    private static async Task<IResult> ListTablesAsync(
        Guid id, string? schema, string? search, int? page, int? pageSize, SnapshotReadModel reads, CancellationToken cancellationToken)
    {
        var (p, size) = Paging.Normalize(page, pageSize);
        var (items, total) = await reads.ListTablesAsync(id, schema, search, p, size, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new PagedResponse<TableSummaryResponse>(items.Select(TableSummaryResponse.From).ToList(), p, size, total));
    }

    private static async Task<IResult> ListColumnsAsync(
        Guid id, string schema, string table, SnapshotReadModel reads, CancellationToken cancellationToken)
    {
        var columns = await reads.ListColumnsAsync(id, schema, table, cancellationToken).ConfigureAwait(false);
        return Results.Ok(columns.Select(ColumnResponse.From));
    }

    private static async Task<IResult> GetSchemaGraphAsync(
        Guid id, Guid? runId, string? status, double? minScore, SnapshotReadModel reads, CancellationToken cancellationToken)
    {
        var result = await reads.GetSchemaGraphAsync(id, runId, status?.ToLowerInvariant(), minScore, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(SchemaGraphResponse.From(result));
    }
}
