using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.MaskingRuns;

/// <summary>Body de <c>POST /api/masking-runs</c>. <c>AcknowledgeWarnings</c> resomete tras revisar advertencias de preflight (ADR-014 §B).</summary>
public sealed record SubmitMaskingRunRequest(
    Guid PolicyId,
    Guid SnapshotId,
    Guid TargetId,
    MaskedSinkKind SinkKind,
    IReadOnlyDictionary<string, string>? SinkOptions,
    bool AcknowledgeWarnings = false);

public sealed record MaskingRunResponse(
    Guid Id, Guid PolicyId, Guid SnapshotId, Guid TargetId, string SinkKind, DateTimeOffset RequestedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsProcessed, string Status, string? ErrorDetail,
    bool CancellationRequested)
{
    public static MaskingRunResponse From(MaskingRun run) => new(
        run.Id, run.PolicyId, run.SnapshotId, run.TargetId, run.SinkKind.ToString(), run.RequestedAt, run.StartedAt,
        run.FinishedAt, run.RowsProcessed, run.Status.ToString(), run.ErrorDetail, run.CancellationRequested);

    public static MaskingRunResponse From(MaskingRunRow row) => new(
        row.Id, row.PolicyId, row.SnapshotId, row.TargetId, row.SinkKind, row.RequestedAt.AsUtcOffset(),
        row.StartedAt.AsUtcOffset(), row.FinishedAt.AsUtcOffset(), row.RowsProcessed, row.Status,
        row.ErrorDetail, row.CancellationRequested);
}

public sealed record MaskingRunTableResponse(
    string SchemaName, string TableName, string Status, long RowsProcessed, long InvalidValues,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string? ErrorDetail)
{
    public static MaskingRunTableResponse From(MaskingRunTableRow row) => new(
        row.SchemaName, row.TableName, row.Status, row.RowsProcessed, row.InvalidValues,
        row.StartedAt.AsUtcOffset(), row.FinishedAt.AsUtcOffset(), row.ErrorDetail);
}

public sealed record PreflightIssueResponse(string Severity, string Code, string Detail, string? Table)
{
    public static PreflightIssueResponse From(PreflightIssue issue) => new(
        issue.Severity.ToString(), issue.Code, issue.Detail, issue.Table?.ToString());
}
