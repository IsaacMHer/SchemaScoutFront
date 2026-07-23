using System.Security.Claims;
using System.Text.Json;
using SchemaScout.Domain.Ports;

namespace SchemaScout.WebApi.Auditing;

/// <summary>
/// Azúcar para registrar auditoría desde un handler de minimal API sin repetir la extracción de
/// username/rol del <see cref="ClaimsPrincipal"/> en cada endpoint mutador.
/// </summary>
public static class AuditContextExtensions
{
    public static Task RecordAsync(
        this IAuditLog auditLog,
        ClaimsPrincipal actor,
        string action,
        string entityType,
        string? entityId,
        object? detail = null,
        bool success = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditLog);
        ArgumentNullException.ThrowIfNull(actor);

        var username = actor.Identity?.Name ?? "unknown";
        var role = actor.FindFirst(ClaimTypes.Role)?.Value ?? "unknown";
        var json = detail is null ? null : JsonSerializer.Serialize(detail);

        return auditLog.RecordAsync(new AuditEntry(username, role, action, entityType, entityId, json, success), cancellationToken);
    }
}
