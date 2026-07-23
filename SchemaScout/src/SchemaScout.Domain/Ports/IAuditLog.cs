namespace SchemaScout.Domain.Ports;

/// <summary>
/// Una entrada de auditoría, append-only. <see cref="Action"/> es vocabulario de dominio
/// ("data_source.rotate_secret", "hypothesis.confirm", "masking_policy.activate"), nunca la ruta
/// HTTP cruda: la auditoría debe seguir siendo legible aunque cambie la forma de la API.
/// <see cref="Detail"/> es JSON ya serializado; el llamador es responsable de nunca incluir
/// credenciales ni material de clave en claro.
/// </summary>
public sealed record AuditEntry(
    string ActorUsername,
    string ActorRole,
    string Action,
    string EntityType,
    string? EntityId,
    string? Detail,
    bool Success = true);

/// <summary>Puerto de escritura del audit log (toda operación sobre datos sensibles, §WebApi).</summary>
public interface IAuditLog
{
    Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}
