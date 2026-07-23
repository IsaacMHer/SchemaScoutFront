using System.Text.Json;
using System.Text.Json.Serialization;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Conversión entre <c>SchemaScout.Domain.TypeSystem</c> y las columnas de <c>snapshot_column</c>
/// (§8 arquitectura, ADR-005). <see cref="CanonicalDataType"/> se guarda en minúsculas — coincide
/// letra a letra con el CHECK de <c>normalized_type</c>, así que el mapeo es directo — pero
/// <see cref="MappingPolicy"/> necesita snake_case explícito.
/// </summary>
internal static class SnapshotTypeMapping
{
    private static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string ToNormalizedTypeString(CanonicalDataType type) => type.ToString().ToLowerInvariant();

    public static CanonicalDataType ToCanonicalDataType(string value) =>
        Enum.Parse<CanonicalDataType>(value, ignoreCase: true);

    public static string ToMappingPolicyString(MappingPolicy policy) => policy switch
    {
        MappingPolicy.Exact => "exact",
        MappingPolicy.LossyDocumented => "lossy_documented",
        MappingPolicy.RequiresExplicitMaskingRule => "requires_explicit_masking_rule",
        MappingPolicy.Unsupported => "unsupported",
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null)
    };

    public static MappingPolicy ToMappingPolicy(string value) => value switch
    {
        "exact" => MappingPolicy.Exact,
        "lossy_documented" => MappingPolicy.LossyDocumented,
        "requires_explicit_masking_rule" => MappingPolicy.RequiresExplicitMaskingRule,
        "unsupported" => MappingPolicy.Unsupported,
        _ => throw new InvalidOperationException($"mapping_policy desconocida en el metadata store: '{value}'.")
    };

    /// <summary>
    /// Serializa las facetas a JSON para <c>type_facets</c>. <c>collation_name</c> tiene su
    /// propia columna en <c>snapshot_column</c> (útil para índices/joins directos): no se
    /// duplica aquí.
    /// </summary>
    public static string SerializeFacets(TypeFacets facets)
    {
        var dto = new TypeFacetsJson
        {
            Unsigned = facets.IsUnsigned ? true : null,
            FixedScale = facets.FixedScale,
            Money = facets.IsMonetary ? true : null,
            EnumMembers = facets.EnumMembers.Count > 0 ? facets.EnumMembers.ToList() : null,
            ArrayOf = facets.ArrayElementNativeType,
            ArrayOfCanonical = facets.ArrayElementType is { } elementType ? ToNormalizedTypeString(elementType) : null,
            CaseInsensitive = facets.IsCaseInsensitive ? true : null,
            UnboundedLength = facets.IsUnboundedLength ? true : null,
            EngineGenerated = facets.IsEngineGenerated ? true : null,
            UnderlyingNativeType = facets.UnderlyingNativeType
        };

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    /// <summary><paramref name="collationName"/> viene de la columna <c>collation_name</c>, no del JSON.</summary>
    public static TypeFacets DeserializeFacets(string json, string? collationName)
    {
        var dto = JsonSerializer.Deserialize<TypeFacetsJson>(json, JsonOptions) ?? new TypeFacetsJson();

        return new TypeFacets
        {
            IsUnsigned = dto.Unsigned ?? false,
            FixedScale = dto.FixedScale,
            IsMonetary = dto.Money ?? false,
            EnumMembers = dto.EnumMembers ?? [],
            ArrayElementType = dto.ArrayOfCanonical is null ? null : ToCanonicalDataType(dto.ArrayOfCanonical),
            ArrayElementNativeType = dto.ArrayOf,
            IsCaseInsensitive = dto.CaseInsensitive ?? false,
            CollationName = collationName,
            IsUnboundedLength = dto.UnboundedLength ?? false,
            IsEngineGenerated = dto.EngineGenerated ?? false,
            UnderlyingNativeType = dto.UnderlyingNativeType
        };
    }

    private sealed class TypeFacetsJson
    {
        [JsonPropertyName("unsigned")] public bool? Unsigned { get; init; }
        [JsonPropertyName("fixed_scale")] public int? FixedScale { get; init; }
        [JsonPropertyName("money")] public bool? Money { get; init; }
        [JsonPropertyName("enum_members")] public List<string>? EnumMembers { get; init; }
        [JsonPropertyName("array_of")] public string? ArrayOf { get; init; }
        [JsonPropertyName("array_of_canonical")] public string? ArrayOfCanonical { get; init; }
        [JsonPropertyName("case_insensitive")] public bool? CaseInsensitive { get; init; }
        [JsonPropertyName("unbounded_length")] public bool? UnboundedLength { get; init; }
        [JsonPropertyName("engine_generated")] public bool? EngineGenerated { get; init; }
        [JsonPropertyName("underlying_native_type")] public string? UnderlyingNativeType { get; init; }
    }
}
