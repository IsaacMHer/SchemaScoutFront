using SchemaScout.Domain.Masking;
using SchemaScout.Infrastructure.Persistence;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>Sin Docker: validan el mapeo hacia las columnas de política (§4.4, §8 arquitectura).</summary>
public sealed class PolicyJsonMappingTests
{
    [Theory]
    [InlineData(MaskingMethod.FpeNumeric)]
    [InlineData(MaskingMethod.FpeAlphanumeric)]
    [InlineData(MaskingMethod.DomainPermutation)]
    [InlineData(MaskingMethod.DeterministicToken)]
    [InlineData(MaskingMethod.DictionarySubstitution)]
    [InlineData(MaskingMethod.BoundedPerturbation)]
    [InlineData(MaskingMethod.DateShift)]
    [InlineData(MaskingMethod.CompositeFormat)]
    [InlineData(MaskingMethod.Redact)]
    [InlineData(MaskingMethod.Passthrough)]
    public void MaskingMethod_round_trips(MaskingMethod method)
    {
        Assert.Equal(method, PolicyJsonMapping.ToMaskingMethod(PolicyJsonMapping.ToMethodString(method)));
    }

    [Theory]
    [InlineData(MaskingPolicyStatus.Draft)]
    [InlineData(MaskingPolicyStatus.Active)]
    [InlineData(MaskingPolicyStatus.Superseded)]
    public void MaskingPolicyStatus_round_trips(MaskingPolicyStatus status)
    {
        Assert.Equal(status, PolicyJsonMapping.ToPolicyStatus(PolicyJsonMapping.ToStatusString(status)));
    }

    [Fact]
    public void ValueDomainDescriptor_round_trips_a_catalog_domain()
    {
        var format = ValueDomainDescriptor.CatalogDomain(["a", "b", "c"], "estados-mx", "abc123");

        var rebuilt = PolicyJsonMapping.DeserializeFormat(PolicyJsonMapping.SerializeFormat(format));

        // Campo a campo: la igualdad de record en propiedades IReadOnlyList<T> es por referencia
        // (List<T> no sobreescribe Equals), así que un array y una List<T> con el mismo contenido
        // no serían "iguales" para Assert.Equal(format, rebuilt).
        Assert.Equal(format.Kind, rebuilt.Kind);
        Assert.Equal(format.Catalog, rebuilt.Catalog);
        Assert.Equal(format.CatalogId, rebuilt.CatalogId);
        Assert.Equal(format.CatalogHash, rebuilt.CatalogHash);
    }

    [Fact]
    public void ValueDomainDescriptor_round_trips_a_numeric_domain()
    {
        var format = ValueDomainDescriptor.Numeric(10);

        var rebuilt = PolicyJsonMapping.DeserializeFormat(PolicyJsonMapping.SerializeFormat(format));

        Assert.Equal(format.Kind, rebuilt.Kind);
        Assert.Equal(format.Length, rebuilt.Length);
    }

    [Fact]
    public void CanonicalizationRules_round_trip()
    {
        var rules = new CanonicalizationRules { Trim = true, CaseFold = true, NumericNormalization = false };

        var rebuilt = PolicyJsonMapping.DeserializeCanonicalization(PolicyJsonMapping.SerializeCanonicalization(rules));

        Assert.Equal(rules, rebuilt);
    }
}
