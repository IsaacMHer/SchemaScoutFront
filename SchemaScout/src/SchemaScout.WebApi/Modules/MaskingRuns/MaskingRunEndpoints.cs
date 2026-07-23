using System.Security.Claims;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.MaskingRuns;

/// <summary>Someter y controlar runs de enmascaramiento (ADR-014): DirectUpdate/SqlScript sobre una política Activa y un destino registrado.</summary>
public static class MaskingRunEndpoints
{
    public static IEndpointRouteBuilder MapMaskingRunEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/masking-runs").WithTags("MaskingRuns");

        group.MapPost("/", SubmitAsync).WithValidation<SubmitMaskingRunRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Somete un run de enmascaramiento. Corre el preflight de integridad referencial antes de encolar (ADR-014 §C).");

        group.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Estado y progreso de un run.");

        group.MapGet("/{id:guid}/tables", ListTablesAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Checkpoint por tabla del run (ADR-014 §E): qué tablas terminaron, cuáles están en curso y desde qué clave retoman.");

        group.MapGet("/", ListByPolicyAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Historial de runs de una política.");

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization(Policies.Write)
            .WithSummary("Solicita cancelar un run. Aborta el lote en curso si corre en este proceso.");

        group.MapPost("/{id:guid}/resume", ResumeAsync)
            .RequireAuthorization(Policies.Write)
            .WithSummary("Reencola un run Failed: retoma cada tabla desde su último checkpoint (ADR-014 §E). No aplica a Cancelled (terminal).");

        return app;
    }

    private static async Task<IResult> SubmitAsync(
        SubmitMaskingRunRequest request, IMaskingRunSubmissionService runs, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        // MaskingRunPreflightFailedException (422, issues Blocking) y MaskingRunPreflightWarningsException
        // (422, issues Warning sin AcknowledgeWarnings) las traduce GlobalExceptionHandler con el
        // detalle estructurado en extensions.issues — no hace falta atraparlas aquí a mano.
        var runId = await runs.SubmitAsync(
            new MaskingRunSubmission(request.PolicyId, request.SnapshotId, request.TargetId, request.SinkKind,
                request.SinkOptions, request.AcknowledgeWarnings),
            cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_run.submit", "masking_run", runId.ToString(),
            new { request.PolicyId, request.SnapshotId, request.TargetId, SinkKind = request.SinkKind.ToString() },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/masking-runs/{runId}", new { id = runId });
    }

    private static async Task<IResult> GetAsync(Guid id, IMaskingRunSubmissionService runs, CancellationToken cancellationToken)
    {
        var run = await runs.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return run is null ? Results.NotFound() : Results.Ok(MaskingRunResponse.From(run));
    }

    private static async Task<IResult> ListTablesAsync(Guid id, MaskingRunReadModel reads, CancellationToken cancellationToken)
    {
        var rows = await reads.ListTablesAsync(id, cancellationToken).ConfigureAwait(false);
        return Results.Ok(rows.Select(MaskingRunTableResponse.From));
    }

    private static async Task<IResult> ListByPolicyAsync(Guid policyId, MaskingRunReadModel reads, CancellationToken cancellationToken)
    {
        var rows = await reads.ListByPolicyAsync(policyId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(rows.Select(MaskingRunResponse.From));
    }

    private static async Task<IResult> CancelAsync(
        Guid id, IMaskingRunSubmissionService runs, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        await runs.RequestCancellationAsync(id, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_run.cancel", "masking_run", id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Accepted();
    }

    private static async Task<IResult> ResumeAsync(
        Guid id, IMaskingRunSubmissionService runs, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        await runs.ResumeAsync(id, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_run.resume", "masking_run", id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Accepted();
    }
}
