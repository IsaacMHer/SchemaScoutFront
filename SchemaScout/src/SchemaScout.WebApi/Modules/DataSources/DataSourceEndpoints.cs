using System.Security.Claims;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.DataSources;

/// <summary>
/// Proyectos/conexiones: en este dominio no hay un concepto de "proyecto" separado de la fuente
/// registrada (§4.1 arquitectura, comentario de <c>IDataSourceRepository</c>) — <c>DataSource</c>
/// es ambas cosas. Rotar credencial y retirar son Admin-only: tocan directamente el secreto de
/// conexión a la base del cliente.
/// </summary>
public static class DataSourceEndpoints
{
    public static IEndpointRouteBuilder MapDataSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/data-sources").WithTags("DataSources");

        group.MapPost("/", RegisterAsync).WithValidation<RegisterDataSourceRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Registra una fuente nueva. Arranca sin verificar: nada se captura contra ella todavía.");

        group.MapGet("/", ListAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Lista fuentes registradas, opcionalmente filtradas por estado.");

        group.MapGet("/{id:guid}", GetAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Detalle de una fuente.");

        group.MapPost("/{id:guid}/verify", VerifyAsync)
            .RequireAuthorization(Policies.Write)
            .WithSummary("Prueba conectividad y la garantía de solo lectura (ADR-006); si pasa, marca la fuente como verificada.");

        group.MapPost("/{id:guid}/rotate-secret", RotateSecretAsync).WithValidation<RotateSecretRequest>()
            .RequireAuthorization(Policies.AdminOnly)
            .WithSummary("Rota la credencial de conexión. Vuelve la fuente a 'registered': hay que reverificarla.");

        group.MapPost("/{id:guid}/retire", RetireAsync)
            .RequireAuthorization(Policies.AdminOnly)
            .WithSummary("Retira la fuente. Terminal: no vuelve a registrarse ni verificarse.");

        return app;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterDataSourceRequest request, IDataSourceRepository dataSources, DataProtectionSecretStore secretStore,
        IAuditLog auditLog, ClaimsPrincipal actor, TimeProvider clock, CancellationToken cancellationToken)
    {
        var connection = new ConnectionDescriptor(request.Host, request.Port, request.DatabaseName);
        var secret = new SecretReference(secretStore.Protect(new DataSourceCredential(request.Username, request.Password)));

        var source = DataSource.Register(Guid.NewGuid(), request.Name, request.Engine, connection, secret, clock.GetUtcNow());
        await dataSources.AddAsync(source, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "data_source.register", "data_source", source.Id.ToString(),
            new { source.Name, Engine = source.Engine.ToString(), request.Host, request.Port, request.DatabaseName },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/data-sources/{source.Id}", DataSourceResponse.From(source));
    }

    private static async Task<IResult> ListAsync(
        IDataSourceRepository dataSources, DataSourceStatus? status, CancellationToken cancellationToken)
    {
        var all = await dataSources.ListAsync(status, cancellationToken).ConfigureAwait(false);
        return Results.Ok(all.Select(DataSourceResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, IDataSourceRepository dataSources, CancellationToken cancellationToken)
    {
        var source = await dataSources.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return source is null ? Results.NotFound() : Results.Ok(DataSourceResponse.From(source));
    }

    private static async Task<IResult> VerifyAsync(
        Guid id, IDataSourceRepository dataSources, ISchemaIntrospectorResolver introspectors, IAuditLog auditLog,
        ClaimsPrincipal actor, TimeProvider clock, CancellationToken cancellationToken)
    {
        var source = await dataSources.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return Results.NotFound();
        }

        var introspector = introspectors.Resolve(source.Engine);
        EngineCapabilities capabilities;
        try
        {
            capabilities = await introspector.ProbeAsync(new DataSourceRef(source.Id, source.Engine), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ReadOnlyGuaranteeViolationException ex)
        {
            await auditLog.RecordAsync(actor, "data_source.verify", "data_source", source.Id.ToString(),
                new { Reason = ex.Message }, success: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }

        source.MarkVerified(clock.GetUtcNow());
        await dataSources.SaveAsync(source, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "data_source.verify", "data_source", source.Id.ToString(),
            new { capabilities.EngineVersionDescription, ReadOnlyGuarantee = capabilities.ReadOnlyGuarantee.ToString() },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(VerifyDataSourceResponse.From(source, capabilities));
    }

    private static async Task<IResult> RotateSecretAsync(
        Guid id, RotateSecretRequest request, IDataSourceRepository dataSources, DataProtectionSecretStore secretStore,
        IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var source = await dataSources.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return Results.NotFound();
        }

        source.RotateSecret(new SecretReference(secretStore.Protect(new DataSourceCredential(request.Username, request.Password))));
        await dataSources.SaveAsync(source, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "data_source.rotate_secret", "data_source", source.Id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(DataSourceResponse.From(source));
    }

    private static async Task<IResult> RetireAsync(
        Guid id, IDataSourceRepository dataSources, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var source = await dataSources.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return Results.NotFound();
        }

        source.Retire();
        await dataSources.SaveAsync(source, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "data_source.retire", "data_source", source.Id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(DataSourceResponse.From(source));
    }
}
