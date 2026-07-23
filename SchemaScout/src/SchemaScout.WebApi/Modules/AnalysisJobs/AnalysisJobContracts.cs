using SchemaScout.Domain.Orchestration;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.AnalysisJobs;

/// <summary>DTO de salida de <c>GET /api/analysis-jobs/{id}</c>: nunca expone <see cref="FullAnalysisOptions"/> completo (podría filtrar detalles de sampling que no le importan a la UI).</summary>
public sealed record AnalysisJobResponse(
    Guid Id,
    Guid DataSourceId,
    string Status,
    string? Phase,
    double ProgressPercent,
    string? ProgressMessage,
    Guid? SnapshotId,
    Guid? InferenceRunId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    bool CancellationRequested,
    int Attempt,
    string? LastError,
    string? LastErrorKind)
{
    public static AnalysisJobResponse From(AnalysisJob job) => new(
        job.Id,
        job.DataSourceId,
        job.Status.ToString(),
        job.Phase?.ToString(),
        job.ProgressPercent,
        job.ProgressMessage,
        job.SnapshotId,
        job.InferenceRunId,
        job.RequestedAt,
        job.StartedAt,
        job.FinishedAt,
        job.CancellationRequested,
        job.Attempt,
        job.LastError,
        job.LastErrorKind?.ToString());

    public static AnalysisJobResponse From(AnalysisJobRow row) => new(
        row.Id, row.DataSourceId, row.Status, row.Phase, row.ProgressPercent, row.ProgressMessage,
        row.SnapshotId, row.InferenceRunId, row.RequestedAt.AsUtcOffset(), row.StartedAt.AsUtcOffset(),
        row.FinishedAt.AsUtcOffset(), row.CancellationRequested, row.Attempt, row.LastError, row.LastErrorKind);
}

/// <summary>Body de <c>POST /api/analysis-jobs</c>. Sin overrides de opciones por ahora: usa <see cref="FullAnalysisOptions.Default"/> — exponerlas es trabajo futuro, no parte de ADR-013.</summary>
public sealed record SubmitAnalysisJobRequest(Guid DataSourceId);
