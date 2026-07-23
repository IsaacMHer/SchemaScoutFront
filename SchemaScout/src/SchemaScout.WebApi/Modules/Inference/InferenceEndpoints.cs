using System.Security.Claims;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.Inference;

/// <summary>
/// Grafo inferido y revisión humana de hipótesis (ADR-007). Los GET van por
/// <see cref="InferenceReadModel"/> (SQL directo, ADR-010); confirm/reject son los únicos casos de
/// uso que rehidratan el agregado <c>InferenceRun</c> completo, vía <see cref="IInferenceRepository"/>
/// — exactamente lo que ese puerto documenta como su propósito.
/// </summary>
public static class InferenceEndpoints
{
    public static IEndpointRouteBuilder MapInferenceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/relationships/{id:guid}/evidence", GetEvidenceAsync)
            .WithTags("Inference").RequireAuthorization(Policies.AnyRole)
            .WithSummary("Desglose de evidencia por señal (score, peso, rationale) de una hipótesis, "
                + "tal como quedó persistido por el pipeline. Nunca re-ejecuta inferencia.");

        var group = app.MapGroup("/api/inference-runs").WithTags("Inference");

        group.MapGet("/{runId:guid}", GetRunAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Resumen de un run: conteos de hipótesis por estado.");

        group.MapGet("/{runId:guid}/hypotheses", ListHypothesesAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Página de hipótesis del run, filtrable por estado/score mínimo/tabla, ordenada por score.");

        group.MapGet("/{runId:guid}/graph", GetGraphAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Vecindario a k saltos desde una tabla, siguiendo solo hipótesis del run (nunca el grafo completo, §5/R9 arquitectura).");

        group.MapPost("/{runId:guid}/hypotheses/{hypothesisId:guid}/confirm", (Guid runId, Guid hypothesisId, ReviewHypothesisRequest? request,
                IInferenceRepository inference, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken ct) =>
                ReviewAsync(runId, hypothesisId, request, HypothesisState.Confirmed, inference, auditLog, actor, ct))
            .RequireAuthorization(Policies.Write)
            .WithSummary("Confirma una hipótesis propuesta (ADR-007). Transición sin retorno.");

        group.MapPost("/{runId:guid}/hypotheses/{hypothesisId:guid}/reject", (Guid runId, Guid hypothesisId, ReviewHypothesisRequest? request,
                IInferenceRepository inference, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken ct) =>
                ReviewAsync(runId, hypothesisId, request, HypothesisState.Rejected, inference, auditLog, actor, ct))
            .RequireAuthorization(Policies.Write)
            .WithSummary("Rechaza una hipótesis propuesta (ADR-007). Transición sin retorno.");

        return app;
    }

    private static async Task<IResult> GetRunAsync(Guid runId, InferenceReadModel reads, CancellationToken cancellationToken)
    {
        var summary = await reads.GetRunSummaryAsync(runId, cancellationToken).ConfigureAwait(false);
        return summary is null ? Results.NotFound() : Results.Ok(InferenceRunSummaryResponse.From(summary));
    }

    private static async Task<IResult> GetEvidenceAsync(Guid id, InferenceReadModel reads, CancellationToken cancellationToken)
    {
        var row = await reads.GetEvidenceAsync(id, cancellationToken).ConfigureAwait(false);
        return row is null ? Results.NotFound() : Results.Ok(HypothesisEvidenceResponse.From(row));
    }

    private static async Task<IResult> ListHypothesesAsync(
        Guid runId, string? status, double? minScore, string? table, int? page, int? pageSize,
        InferenceReadModel reads, CancellationToken cancellationToken)
    {
        var (p, size) = Paging.Normalize(page, pageSize);
        var (items, total) = await reads.ListHypothesesAsync(runId, status?.ToLowerInvariant(), minScore, table, p, size, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(new PagedResponse<HypothesisSummaryResponse>(items.Select(HypothesisSummaryResponse.From).ToList(), p, size, total));
    }

    private static async Task<IResult> GetGraphAsync(
        Guid runId, string schema, string table, int? depth, string? status, double? minScore,
        InferenceReadModel reads, CancellationToken cancellationToken)
    {
        var boundedDepth = Math.Clamp(depth ?? 2, 1, 5);
        var result = await reads.GetNeighborhoodAsync(runId, schema, table, boundedDepth, status?.ToLowerInvariant(), minScore, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(GraphResponse.From(result));
    }

    private static async Task<IResult> ReviewAsync(
        Guid runId, Guid hypothesisId, ReviewHypothesisRequest? request, HypothesisState newState,
        IInferenceRepository inference, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var run = await inference.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return Results.NotFound();
        }

        var hypothesis = run.Hypotheses.FirstOrDefault(h => h.Id == hypothesisId);
        if (hypothesis is null)
        {
            return Results.NotFound();
        }

        // Confirm()/Reject() lanzan DomainConflictException si la hipótesis ya salió de Proposed
        // (transición sin retorno, ADR-007) — GlobalExceptionHandler la traduce a 409.
        if (newState == HypothesisState.Confirmed)
        {
            hypothesis.Confirm();
        }
        else
        {
            hypothesis.Reject();
        }

        var reviewedBy = actor.Identity?.Name ?? "unknown";
        await inference.UpdateHypothesisStatusAsync(hypothesisId, newState, reviewedBy, request?.Note, cancellationToken)
            .ConfigureAwait(false);

        var action = newState == HypothesisState.Confirmed ? "hypothesis.confirm" : "hypothesis.reject";
        await auditLog.RecordAsync(actor, action, "relationship_hypothesis", hypothesisId.ToString(),
            new { RunId = runId, request?.Note }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }
}
