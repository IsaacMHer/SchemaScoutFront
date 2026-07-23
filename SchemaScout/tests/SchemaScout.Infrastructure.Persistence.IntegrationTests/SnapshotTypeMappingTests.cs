using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Persistence;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>Validan (sin Docker) que el mapeo hacia las columnas de <c>snapshot_column</c> es simétrico.</summary>
public sealed class SnapshotTypeMappingTests
{
    [Theory]
    [InlineData(CanonicalDataType.Integer, "integer")]
    [InlineData(CanonicalDataType.DateTimeOffset, "datetimeoffset")]
    [InlineData(CanonicalDataType.BitString, "bitstring")]
    [InlineData(CanonicalDataType.Unsupported, "unsupported")]
    [InlineData(CanonicalDataType.Enumeration, "enumeration")]
    public void NormalizedType_round_trips_through_the_DDL_string(CanonicalDataType type, string expected)
    {
        var serialized = SnapshotTypeMapping.ToNormalizedTypeString(type);

        Assert.Equal(expected, serialized);
        Assert.Equal(type, SnapshotTypeMapping.ToCanonicalDataType(serialized));
    }

    [Theory]
    [InlineData(MappingPolicy.Exact, "exact")]
    [InlineData(MappingPolicy.LossyDocumented, "lossy_documented")]
    [InlineData(MappingPolicy.RequiresExplicitMaskingRule, "requires_explicit_masking_rule")]
    [InlineData(MappingPolicy.Unsupported, "unsupported")]
    public void MappingPolicy_round_trips_through_the_DDL_string(MappingPolicy policy, string expected)
    {
        var serialized = SnapshotTypeMapping.ToMappingPolicyString(policy);

        Assert.Equal(expected, serialized);
        Assert.Equal(policy, SnapshotTypeMapping.ToMappingPolicy(serialized));
    }

    [Fact]
    public void TypeFacets_round_trip_preserves_enum_members_and_array_element_type()
    {
        var facets = new TypeFacets
        {
            EnumMembers = ["active", "suspended"],
            ArrayElementType = CanonicalDataType.Integer,
            ArrayElementNativeType = "int4",
            IsUnsigned = true,
            FixedScale = 4,
            IsMonetary = true,
            IsCaseInsensitive = true,
            IsUnboundedLength = true,
            IsEngineGenerated = true,
            UnderlyingNativeType = "int4"
        };

        var json = SnapshotTypeMapping.SerializeFacets(facets);
        var rebuilt = SnapshotTypeMapping.DeserializeFacets(json, collationName: "en_US.utf8");

        Assert.Equal(facets.EnumMembers, rebuilt.EnumMembers);
        Assert.Equal(facets.ArrayElementType, rebuilt.ArrayElementType);
        Assert.Equal(facets.ArrayElementNativeType, rebuilt.ArrayElementNativeType);
        Assert.Equal(facets.IsUnsigned, rebuilt.IsUnsigned);
        Assert.Equal(facets.FixedScale, rebuilt.FixedScale);
        Assert.Equal(facets.IsMonetary, rebuilt.IsMonetary);
        Assert.Equal(facets.IsCaseInsensitive, rebuilt.IsCaseInsensitive);
        Assert.Equal("en_US.utf8", rebuilt.CollationName);
        Assert.Equal(facets.IsUnboundedLength, rebuilt.IsUnboundedLength);
        Assert.Equal(facets.IsEngineGenerated, rebuilt.IsEngineGenerated);
        Assert.Equal(facets.UnderlyingNativeType, rebuilt.UnderlyingNativeType);
    }

    [Fact]
    public void TypeFacets_round_trip_of_empty_facets_produces_defaults()
    {
        var json = SnapshotTypeMapping.SerializeFacets(TypeFacets.None);
        var rebuilt = SnapshotTypeMapping.DeserializeFacets(json, collationName: null);

        // Comparación campo a campo, no Assert.Equal de todo el record: la igualdad generada para
        // propiedades IReadOnlyList<T> es por referencia (List<T> no sobreescribe Equals), así que
        // Array.Empty<string>() y una List<string> vacía nunca serían "iguales" aunque su contenido sí lo sea.
        Assert.Equal(TypeFacets.None.IsUnsigned, rebuilt.IsUnsigned);
        Assert.Equal(TypeFacets.None.FixedScale, rebuilt.FixedScale);
        Assert.Equal(TypeFacets.None.IsMonetary, rebuilt.IsMonetary);
        Assert.Equal(TypeFacets.None.EnumMembers, rebuilt.EnumMembers);
        Assert.Equal(TypeFacets.None.ArrayElementType, rebuilt.ArrayElementType);
        Assert.Equal(TypeFacets.None.ArrayElementNativeType, rebuilt.ArrayElementNativeType);
        Assert.Equal(TypeFacets.None.IsCaseInsensitive, rebuilt.IsCaseInsensitive);
        Assert.Null(rebuilt.CollationName);
        Assert.Equal(TypeFacets.None.IsUnboundedLength, rebuilt.IsUnboundedLength);
        Assert.Equal(TypeFacets.None.IsEngineGenerated, rebuilt.IsEngineGenerated);
        Assert.Equal(TypeFacets.None.UnderlyingNativeType, rebuilt.UnderlyingNativeType);
    }
}
