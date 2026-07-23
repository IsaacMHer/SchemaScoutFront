using System.Security.Claims;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.MaskingPolicies;

/// <summary>
/// Gestión de políticas de masking (§4.4 arquitectura): crear draft, agregar dominios de
/// identidad/reglas, activar, previsualizar. El pipeline extraer→canonicalizar→enmascarar→escribir
/// completo (ejecución real contra un destino) vive en <c>Modules/MaskingRuns</c> — este módulo es
/// solo definición de política más <c>preview</c>, que corre el mismo <c>IMaskingProvider</c> real
/// sobre valores tipeados por el analista (nunca datos reales del cliente, ADR-004).
/// GET explora vía <see cref="PolicyReadModel"/> — <c>IPolicyRepository.GetAsync</c> es un puerto de
/// escritura (ver su propio comentario) reservado a los comandos de abajo, que sí necesitan el
/// agregado completo para proteger sus invariantes.
/// </summary>
public static class MaskingPolicyEndpoints
{
    public static IEndpointRouteBuilder MapMaskingPolicyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/data-sources/{dataSourceId:guid}/masking-policies", CreateDraftAsync)
            .WithValidation<CreatePolicyRequest>().WithTags("MaskingPolicies").RequireAuthorization(Policies.Write)
            .WithSummary("Crea una política en Draft. Sin dominios ni reglas todavía.");

        app.MapGet("/api/data-sources/{dataSourceId:guid}/masking-policies", ListByDataSourceAsync)
            .WithTags("MaskingPolicies").RequireAuthorization(Policies.AnyRole)
            .WithSummary("Políticas de una fuente, todas las versiones.");

        var group = app.MapGroup("/api/masking-policies").WithTags("MaskingPolicies");

        group.MapGet("/{id:guid}", GetDetailAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Detalle de una política: dominios de identidad y reglas.");

        group.MapPost("/{id:guid}/identity-domains", AddIdentityDomainAsync).WithValidation<AddIdentityDomainRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Agrega un dominio de identidad (§4.4: método/formato/clave compartidos por todas sus columnas). Solo en Draft.");

        group.MapPost("/{id:guid}/rules", AddRuleAsync).WithValidation<AddRuleRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Agrega una regla sobre una columna: hereda de un dominio de identidad o declara método standalone. Solo en Draft.");

        group.MapPost("/{id:guid}/activate", ActivateAsync)
            .RequireAuthorization(Policies.Write)
            .WithSummary("Activa la política. A partir de aquí ya no se puede editar (§4.4).");

        group.MapPost("/{id:guid}/preview", PreviewAsync).WithValidation<PreviewMaskingRequest>()
            .RequireAuthorization(Policies.Write)
            .WithSummary("Aplica el pipeline real de enmascarado (mismo IMaskingProvider y clave que un run real) "
                + "sobre valores de ejemplo tipeados por el analista. Nunca lee la base del cliente (ADR-004).");

        return app;
    }

    private static async Task<IResult> CreateDraftAsync(
        Guid dataSourceId, CreatePolicyRequest request, IPolicyRepository policies, IAuditLog auditLog, ClaimsPrincipal actor,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        var version = request.Version;
        if (version is null)
        {
            var active = await policies.FindActiveAsync(dataSourceId, request.Name, cancellationToken).ConfigureAwait(false);
            version = (active?.Version ?? 0) + 1;
        }

        var policy = MaskingPolicy.CreateDraft(Guid.NewGuid(), dataSourceId, request.Name, version.Value, clock.GetUtcNow());
        await policies.AddAsync(policy, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_policy.create", "masking_policy", policy.Id.ToString(),
            new { policy.Name, policy.Version, DataSourceId = dataSourceId }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/masking-policies/{policy.Id}", new { id = policy.Id, version = policy.Version });
    }

    private static async Task<IResult> ListByDataSourceAsync(
        Guid dataSourceId, PolicyReadModel reads, CancellationToken cancellationToken)
    {
        var rows = await reads.ListByDataSourceAsync(dataSourceId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(rows.Select(PolicySummaryResponse.From));
    }

    private static async Task<IResult> GetDetailAsync(Guid id, PolicyReadModel reads, CancellationToken cancellationToken)
    {
        var detail = await reads.GetDetailAsync(id, cancellationToken).ConfigureAwait(false);
        return detail is null ? Results.NotFound() : Results.Ok(PolicyDetailResponse.From(detail));
    }

    private static async Task<IResult> AddIdentityDomainAsync(
        Guid id, AddIdentityDomainRequest request, IPolicyRepository policies, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (policy is null)
        {
            return Results.NotFound();
        }

        // AddIdentityDomain()/RequireDraft() lanzan DomainConflictException si la política ya no
        // está en Draft o el nombre está duplicado — 409 vía GlobalExceptionHandler.
        var domain = policy.AddIdentityDomain(
            Guid.NewGuid(), request.Name, request.Method, request.Format, request.Canonicalization, request.SchemeVersion);
        await policies.SaveAsync(policy, cancellationToken).ConfigureAwait(false);

        // Nunca el Format completo (podría incluir un catálogo grande de valores reales del
        // cliente): solo lo que identifica la regla, no su contenido.
        await auditLog.RecordAsync(actor, "masking_policy.add_identity_domain", "identity_domain", domain.Id.ToString(),
            new { PolicyId = id, domain.Name, Method = domain.Method.ToString(), domain.SchemeVersion },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/masking-policies/{id}", new { id = domain.Id });
    }

    private static async Task<IResult> AddRuleAsync(
        Guid id, AddRuleRequest request, IPolicyRepository policies, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (policy is null)
        {
            return Results.NotFound();
        }

        var rule = request.IdentityDomainId is { } domainId
            ? MaskingRule.ForIdentityDomain(Guid.NewGuid(), request.SchemaName, request.TableName, request.ColumnName, domainId)
            : MaskingRule.Standalone(
                Guid.NewGuid(), request.SchemaName, request.TableName, request.ColumnName,
                request.Method!.Value, request.ParamsJson);

        // AddRule() lanza DomainConflictException si la política no está en Draft, el dominio no
        // pertenece a esta política, o ya existe una regla para esa columna — 409 vía el handler global.
        policy.AddRule(rule);
        await policies.SaveAsync(policy, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_policy.add_rule", "masking_rule", rule.Id.ToString(),
            new { PolicyId = id, rule.SchemaName, rule.TableName, rule.ColumnName, rule.IdentityDomainId, Method = rule.Method?.ToString() },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/masking-policies/{id}", new { id = rule.Id });
    }

    private static async Task<IResult> ActivateAsync(
        Guid id, IPolicyRepository policies, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (policy is null)
        {
            return Results.NotFound();
        }

        policy.Activate();
        await policies.SaveAsync(policy, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "masking_policy.activate", "masking_policy", policy.Id.ToString(), null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> PreviewAsync(
        Guid id, PreviewMaskingRequest request, IPolicyRepository policies, IKeyVaultFactory keyVaultFactory,
        MaskingProviderCatalog providers, CanonicalValueEncoder encoder, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (policy is null)
        {
            return Results.NotFound();
        }

        CanonicalDataType canonicalType;
        try
        {
            canonicalType = Enum.Parse<CanonicalDataType>(request.NormalizedType, ignoreCase: true);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { title = $"'{request.NormalizedType}' no es un tipo normalizado reconocido." });
        }

        // Regla efímera, jamás persistida: solo para pasar por el mismo resolutor que usa un run
        // real (MaskingRuleResolver), que es quien decide método/dominio/clave efectivos y marca
        // los standalone sin ruta de aprovisionamiento de clave (ver su propio comentario).
        var ephemeralRule = request.IdentityDomainId is { } domainId
            ? MaskingRule.ForIdentityDomain(Guid.NewGuid(), "__preview__", "__preview__", "__preview__", domainId)
            : MaskingRule.Standalone(Guid.NewGuid(), "__preview__", "__preview__", "__preview__", request.Method!.Value, paramsJson: null);

        ResolvedMaskingRule resolved;
        try
        {
            resolved = MaskingRuleResolver.Resolve(ephemeralRule, policy);
        }
        catch (InvalidOperationException ex)
        {
            return Results.NotFound(new { title = ex.Message });
        }

        if (resolved.RequiresUnprovisionedKey)
        {
            var blocked = request.SampleValues.Select(v => new MaskedSampleResponse(v, null,
                $"'{resolved.Method}' necesita una clave determinista que esta política no provisiona: solo los " +
                "Identity Domains provisionan clave. Este método solo puede usarse dentro de un Identity Domain.")).ToList();
            return Results.Ok(new PreviewMaskingResponse(blocked));
        }

        var columnType = new TypeDescriptor
        {
            CanonicalType = canonicalType,
            Native = new NativeTypeSpec { TypeName = request.NormalizedType },
            Policy = MappingPolicy.Exact,
            IsNullable = true
        };

        var provider = providers.TryResolve(resolved.Method, resolved.OutputDomain);
        using var vault = resolved.KeyReference is not null ? keyVaultFactory.Create() : null;

        var samples = new List<MaskedSampleResponse>();
        foreach (var sample in request.SampleValues)
        {
            if (provider is null)
            {
                samples.Add(new MaskedSampleResponse(sample, null, $"'{resolved.Method}' no tiene un proveedor implementado todavía."));
                continue;
            }

            var canon = encoder.ToCanonical(sample, columnType, resolved.Canonicalization);
            if (!canon.Success)
            {
                samples.Add(new MaskedSampleResponse(sample, null, $"No se pudo interpretar '{sample}' como {request.NormalizedType}."));
                continue;
            }

            try
            {
                // vault no es null aquí: RequiresUnprovisionedKey ya cortó arriba, así que
                // resolved.KeyReference is not null <=> vault fue creado.
                var context = MaskingContextFactory.Build(resolved.KeyReference, resolved.OutputDomain, vault!);
                var masked = provider.Mask(canon.Canonical!, context);
                samples.Add(new MaskedSampleResponse(sample, masked, null));
            }
            catch (FormatNotMaskableException ex)
            {
                samples.Add(new MaskedSampleResponse(sample, null, ex.Message));
            }
            catch (KeyUnavailableException ex)
            {
                samples.Add(new MaskedSampleResponse(sample, null, ex.Message));
            }
        }

        // Nunca los valores de ejemplo ni el resultado enmascarado en el audit log: solo qué
        // método/dominio se usó y cuántos valores, igual que add_identity_domain no audita el Format completo.
        await auditLog.RecordAsync(actor, "masking_policy.preview", "masking_policy", id.ToString(),
            new { request.IdentityDomainId, Method = resolved.Method.ToString(), SampleCount = request.SampleValues.Count },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(new PreviewMaskingResponse(samples));
    }
}
