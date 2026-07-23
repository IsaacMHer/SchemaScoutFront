using Microsoft.AspNetCore.SignalR;
using SchemaScout.Domain.Masking.Execution;

namespace SchemaScout.WebApi;

/// <summary>
/// Hub SignalR para el progreso de runs de enmascaramiento (ADR-014 §F). El cliente se une al grupo
/// de un run tras someterlo (con el id que devuelve <c>POST /api/masking-runs</c>) y recibe el
/// evento <c>"progress"</c> con cada <see cref="MaskingRunStatusUpdate"/> publicado.
/// </summary>
public sealed class MaskingRunProgressHub : Hub
{
    public Task JoinRun(Guid runId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupName(runId));

    public Task LeaveRun(Guid runId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(runId));

    internal static string GroupName(Guid runId) => $"masking-run:{runId}";
}

/// <summary>Adaptador de <see cref="IMaskingRunProgressPublisher"/> que difunde por SignalR al grupo del run.</summary>
public sealed class SignalRMaskingRunProgressPublisher(IHubContext<MaskingRunProgressHub> hub) : IMaskingRunProgressPublisher
{
    public Task PublishAsync(MaskingRunStatusUpdate update, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(MaskingRunProgressHub.GroupName(update.RunId)).SendAsync("progress", update, cancellationToken);
}
