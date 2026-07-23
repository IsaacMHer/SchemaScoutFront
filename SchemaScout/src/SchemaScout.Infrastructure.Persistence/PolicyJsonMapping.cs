using System.Text.Json;
using System.Text.Json.Serialization;
using SchemaScout.Domain.Masking;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Conversión entre <c>SchemaScout.Domain.Masking</c> y las columnas de política (§4.4, §8 arquitectura).</summary>
internal static class PolicyJsonMapping
{
    private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static string SerializeFormat(ValueDomainDescriptor format) => JsonSerializer.Serialize(format, JsonOptions);

    public static ValueDomainDescriptor DeserializeFormat(string json) =>
        JsonSerializer.Deserialize<ValueDomainDescriptor>(json, JsonOptions)
        ?? throw new InvalidOperationException("identity_domain.format ilegible.");

    public static string SerializeCanonicalization(CanonicalizationRules rules) => JsonSerializer.Serialize(rules, JsonOptions);

    public static CanonicalizationRules DeserializeCanonicalization(string json) =>
        JsonSerializer.Deserialize<CanonicalizationRules>(json, JsonOptions) ?? CanonicalizationRules.None;

    /// <summary>
    /// Cubre los 10 miembros de <see cref="MaskingMethod"/>: <c>masking_rule.method</c> (regla
    /// standalone) no tiene CHECK y admite cualquiera; <c>identity_domain.method</c> sí lo
    /// restringe, pero esa validación vive en el constructor de <see cref="IdentityDomain"/>, no aquí.
    /// </summary>
    public static string ToMethodString(MaskingMethod method) => method switch
    {
        MaskingMethod.FpeNumeric => "fpe_numeric",
        MaskingMethod.FpeAlphanumeric => "fpe_alphanumeric",
        MaskingMethod.DomainPermutation => "domain_permutation",
        MaskingMethod.DeterministicToken => "deterministic_token",
        MaskingMethod.DictionarySubstitution => "dictionary_substitution",
        MaskingMethod.BoundedPerturbation => "bounded_perturbation",
        MaskingMethod.DateShift => "date_shift",
        MaskingMethod.CompositeFormat => "composite_format",
        MaskingMethod.Redact => "redact",
        MaskingMethod.Passthrough => "passthrough",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, null)
    };

    public static MaskingMethod ToMaskingMethod(string value) => value switch
    {
        "fpe_numeric" => MaskingMethod.FpeNumeric,
        "fpe_alphanumeric" => MaskingMethod.FpeAlphanumeric,
        "domain_permutation" => MaskingMethod.DomainPermutation,
        "deterministic_token" => MaskingMethod.DeterministicToken,
        "dictionary_substitution" => MaskingMethod.DictionarySubstitution,
        "bounded_perturbation" => MaskingMethod.BoundedPerturbation,
        "date_shift" => MaskingMethod.DateShift,
        "composite_format" => MaskingMethod.CompositeFormat,
        "redact" => MaskingMethod.Redact,
        "passthrough" => MaskingMethod.Passthrough,
        _ => throw new InvalidOperationException($"method desconocido en el metadata store: '{value}'.")
    };

    public static string ToStatusString(MaskingPolicyStatus status) => status switch
    {
        MaskingPolicyStatus.Draft => "draft",
        MaskingPolicyStatus.Active => "active",
        MaskingPolicyStatus.Superseded => "superseded",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static MaskingPolicyStatus ToPolicyStatus(string value) => value switch
    {
        "draft" => MaskingPolicyStatus.Draft,
        "active" => MaskingPolicyStatus.Active,
        "superseded" => MaskingPolicyStatus.Superseded,
        _ => throw new InvalidOperationException($"status desconocido en masking_policy: '{value}'.")
    };
}
