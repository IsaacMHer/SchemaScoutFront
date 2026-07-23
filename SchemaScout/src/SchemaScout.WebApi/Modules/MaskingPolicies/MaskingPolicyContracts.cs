using SchemaScout.Domain.Masking;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.MaskingPolicies;

/// <summary>Body de creación. <see cref="Version"/> es opcional: si se omite, se calcula como (versión Activa vigente con ese nombre) + 1, o 1 si no hay ninguna.</summary>
public sealed record CreatePolicyRequest(string Name, int? Version);

/// <summary>Reusa los VOs de dominio tal cual: son value objects planos, ya validados por el constructor de <see cref="IdentityDomain"/> — duplicar su forma en un DTO aparte no añadiría nada.</summary>
public sealed record AddIdentityDomainRequest(string Name, MaskingMethod Method, ValueDomainDescriptor Format, CanonicalizationRules Canonicalization, int SchemeVersion);

public sealed record AddRuleRequest(string SchemaName, string TableName, string ColumnName, Guid? IdentityDomainId, MaskingMethod? Method, string? ParamsJson);

public sealed record PolicySummaryResponse(
    Guid Id, Guid DataSourceId, string Name, int Version, string Status, DateTimeOffset CreatedAt, int DomainCount, int RuleCount)
{
    public static PolicySummaryResponse From(PolicySummaryRow row) => new(
        row.Id, row.DataSourceId, row.Name, row.Version, row.Status, row.CreatedAt.AsUtcOffset(),
        (int)row.DomainCount, (int)row.RuleCount);
}

public sealed record IdentityDomainResponse(Guid Id, string Name, string Method, string ValueDomainKind, int SchemeVersion)
{
    public static IdentityDomainResponse From(IdentityDomainSummaryRow row) => new(row.Id, row.Name, row.Method, row.ValueDomainKind, row.SchemeVersion);
}

public sealed record MaskingRuleResponse(Guid Id, string SchemaName, string TableName, string ColumnName, Guid? IdentityDomainId, string? Method)
{
    public static MaskingRuleResponse From(MaskingRuleSummaryRow row) => new(row.Id, row.SchemaName, row.TableName, row.ColumnName, row.IdentityDomainId, row.Method);
}

public sealed record PolicyDetailResponse(
    Guid Id, Guid DataSourceId, string Name, int Version, string Status, DateTimeOffset CreatedAt,
    IReadOnlyList<IdentityDomainResponse> IdentityDomains, IReadOnlyList<MaskingRuleResponse> Rules)
{
    public static PolicyDetailResponse From(PolicyDetailRow row) => new(
        row.Id, row.DataSourceId, row.Name, row.Version, row.Status, row.CreatedAt.AsUtcOffset(),
        row.Domains.Select(IdentityDomainResponse.From).ToList(), row.Rules.Select(MaskingRuleResponse.From).ToList());
}

/// <summary>
/// Body de preview: igual que <see cref="AddRuleRequest"/> menos la ubicación de columna (el
/// preview nunca toca una columna real), más los valores de ejemplo que tipeó el analista — nunca
/// datos reales del cliente — y el tipo normalizado de la columna destino (gobierna cómo se
/// canonicaliza cada valor, igual que en un run real).
/// </summary>
public sealed record PreviewMaskingRequest(Guid? IdentityDomainId, MaskingMethod? Method, string NormalizedType, IReadOnlyList<string> SampleValues);

public sealed record MaskedSampleResponse(string SampleValue, string? MaskedValue, string? Error);

public sealed record PreviewMaskingResponse(IReadOnlyList<MaskedSampleResponse> Samples);
