using Microsoft.AspNetCore.SignalR;
using SchemaScout.Domain.Orchestration;

namespace SchemaScout.WebApi;

/// <summary>
/// Hub SignalR para el progreso de jobs de análisis (ADR-013). El cliente se une al grupo de un job
/// tras someterlo (con el id que devuelve <c>POST /api/analysis-jobs</c>) y recibe el evento
/// <c>"progress"</c> con cada <see cref="AnalysisJobProgressUpdate"/> publicado.
/// </summary>
public sealed class AnalysisProgressHub : Hub
{
    public Task JoinJob(Guid jobId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(jobId));

    public Task LeaveJob(Guid jobId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(jobId));

    internal static string GroupName(Guid jobId) => $"analysis-job:{jobId}";
}

/// <summary>Adaptador de <see cref="IAnalysisProgressPublisher"/> que difunde por SignalR al grupo del job.</summary>
public sealed class SignalRAnalysisProgressPublisher(IHubContext<AnalysisProgressHub> hub) : IAnalysisProgressPublisher
{
    public Task PublishAsync(AnalysisJobProgressUpdate update, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(AnalysisProgressHub.GroupName(update.JobId)).SendAsync("progress", update, cancellationToken);
}
