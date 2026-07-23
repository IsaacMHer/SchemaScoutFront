using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.WebApi.Modules.MaskedTargets;

/// <summary>Body de registro. La credencial nunca se persiste en claro (se cifra con <c>MaskedTargetSecretStore.Protect</c>) ni se registra en logs o audit_log.</summary>
public sealed record RegisterMaskedTargetRequest(
    string Name, DatabaseEngine Engine, string Host, int Port, string DatabaseName, string Username, string Password);

public sealed record RotateTargetSecretRequest(string Username, string Password);

public sealed record MaskedTargetResponse(
    Guid Id, string Name, string Engine, string Host, int Port, string DatabaseName,
    string Status, DateTimeOffset? VerifiedAt, DateTimeOffset CreatedAt)
{
    public static MaskedTargetResponse From(MaskedTarget target) => new(
        target.Id, target.Name, target.Engine.ToString(), target.Connection.Host, target.Connection.Port,
        target.Connection.DatabaseName, target.Status.ToString(), target.VerifiedAt, target.CreatedAt);
}
