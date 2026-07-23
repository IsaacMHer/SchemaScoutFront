using System.Security.Claims;
using SchemaScout.Domain.Orchestration;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.AnalysisJobs;

/// <summary>Someter y controlar jobs de análisis completo (ADR-013): captura de snapshot + inferencia encadenadas.</summary>
public static class AnalysisJobEndpoints
{
    public static IEndpointRouteBuilder MapAnalysisJobEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/analysis-jobs").WithTags("AnalysisJobs");

        group.MapPost("/", SubmitAsync).WithValidation<SubmitAnalysisJobRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Encola un análisis completo (snapshot + inferencia). El trabajo (~20 min) corre en background.");

        group.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Estado y progreso de un job.");

        group.MapGet("/", ListAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Historial de jobs de una fuente.");

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization(Policies.Write)
            .WithSummary("Solicita cancelar un job. Aborta la consulta en curso si corre en este proceso.");

        return app;
    }

    private static async Task<IResult> SubmitAsync(
        SubmitAnalysisJobRequest request, IAnalysisJobSubmissionService jobs, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var jobId = await jobs.SubmitAsync(request.DataSourceId, FullAnalysisOptions.Default, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "analysis_job.submit", "analysis_job", jobId.ToString(),
            new { request.DataSourceId }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/analysis-jobs/{jobId}", new { id = jobId });
    }

    private static async Task<IResult> GetAsync(Guid id, IAnalysisJobSubmissionService jobs, CancellationToken cancellationToken)
    {
        var job = await jobs.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return job is null ? Results.NotFound() : Results.Ok(AnalysisJobResponse.From(job));
    }

    private static async Task<IResult> ListAsync(
        Guid dataSourceId, AnalysisJobReadModel reads, CancellationToken cancellationToken)
    {
        var rows = await reads.ListByDataSourceAsync(dataSourceId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(rows.Select(AnalysisJobResponse.From));
    }

    private static async Task<IResult> CancelAsync(
        Guid id, IAnalysisJobSubmissionService jobs, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        // KeyNotFoundException (404) y DomainConflictException (409, job ya en estado terminal:
        // AnalysisJob.RequireNotTerminal) los traduce GlobalExceptionHandler — vocabulario compartido
        // por todo el host, ya no hace falta atraparlas aquí a mano.
        await jobs.RequestCancellationAsync(id, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "analysis_job.cancel", "analysis_job", id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Accepted();
    }
}
