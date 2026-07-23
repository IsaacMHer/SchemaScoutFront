using System.Security.Claims;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.MaskedTargets;

/// <summary>
/// Destinos de escritura de un run de masking (ADR-014 §A). Sin endpoint de "verificar": a
/// diferencia de una fuente (que se prueba con <c>ISchemaIntrospector.ProbeAsync</c>), un destino se
/// prueba empíricamente — fingerprint ≠ fuente, permisos — dentro de <c>IMaskedDataSink.PreflightAsync</c>,
/// al arrancar un run real (ADR-014 §A mitigación 2). Rotar credencial y retirar son Admin-only.
/// </summary>
public static class MaskedTargetEndpoints
{
    public static IEndpointRouteBuilder MapMaskedTargetEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/masked-targets").WithTags("MaskedTargets");

        group.MapPost("/", RegisterAsync).WithValidation<RegisterMaskedTargetRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Registra un destino nuevo. Ningún run puede escribir en él hasta que pase el preflight de un run real.");

        group.MapGet("/", ListAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Lista destinos registrados, opcionalmente filtrados por estado.");

        group.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Detalle de un destino.");

        group.MapPost("/{id:guid}/rotate-secret", RotateSecretAsync).WithValidation<RotateTargetSecretRequest>()
            .RequireAuthorization(Policies.AdminOnly)
            .WithSummary("Rota la credencial de conexión. Vuelve el destino a 'registered'.");

        group.MapPost("/{id:guid}/retire", RetireAsync)
            .RequireAuthorization(Policies.AdminOnly)
            .WithSummary("Retira el destino. Terminal: no vuelve a registrarse.");

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterMaskedTargetRequest request, IMaskedTargetRepository targets, MaskedTargetSecretStore secretStore,
        IAuditLog auditLog, ClaimsPrincipal actor, TimeProvider clock, CancellationToken cancellationToken)
    {
        var connection = new ConnectionDescriptor(request.Host, request.Port, request.DatabaseName);
        var secret = new SecretReference(secretStore.Protect(new DataSourceCredential(request.Username, request.Password)));

        var target = MaskedTarget.Register(Guid.NewGuid(), request.Name, request.Engine, connection, secret, clock.GetUtcNow());
        await targets.AddAsync(target, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masked_target.register", "masked_target", target.Id.ToString(),
            new { target.Name, Engine = target.Engine.ToString(), request.Host, request.Port, request.DatabaseName },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/masked-targets/{target.Id}", MaskedTargetResponse.From(target));
    }

    private static async Task<IResult> ListAsync(
        IMaskedTargetRepository targets, MaskedTargetStatus? status, CancellationToken cancellationToken)
    {
        var all = await targets.ListAsync(status, cancellationToken).ConfigureAwait(false);
        return Results.Ok(all.Select(MaskedTargetResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, IMaskedTargetRepository targets, CancellationToken cancellationToken)
    {
        var target = await targets.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return target is null ? Results.NotFound() : Results.Ok(MaskedTargetResponse.From(target));
    }

    private static async Task<IResult> RotateSecretAsync(
        Guid id, RotateTargetSecretRequest request, IMaskedTargetRepository targets, MaskedTargetSecretStore secretStore,
        IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var target = await targets.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return Results.NotFound();
        }

        target.RotateSecret(new SecretReference(secretStore.Protect(new DataSourceCredential(request.Username, request.Password))));
        await targets.SaveAsync(target, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masked_target.rotate_secret", "masked_target", target.Id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(MaskedTargetResponse.From(target));
    }

    private static async Task<IResult> RetireAsync(
        Guid id, IMaskedTargetRepository targets, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var target = await targets.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return Results.NotFound();
        }

        target.Retire();
        await targets.SaveAsync(target, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masked_target.retire", "masked_target", target.Id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(MaskedTargetResponse.From(target));
    }
}
