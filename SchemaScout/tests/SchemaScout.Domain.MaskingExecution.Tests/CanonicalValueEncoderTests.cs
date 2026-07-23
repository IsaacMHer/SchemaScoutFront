using SchemaScout.Domain.Masking;
using SchemaScout.Domain.MaskingExecution.Tests.Support;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

/// <summary>
/// ADR-014 §D: representaciones heterogéneas del mismo valor lógico deben producir el mismo
/// canónico (R2/R11) — la mitad del contrato de determinismo, junto con los IMaskingProvider.
/// </summary>
public sealed class CanonicalValueEncoderTests
{
    private readonly CanonicalValueEncoder _encoder = new();

    [Theory]
    [InlineData("0042", "42")]
    [InlineData(42, "42")]
    [InlineData("-7", "-7")]
    [InlineData("1,234", "1234")]
    public void ToCanonical_normalizes_integer_representations_to_the_same_form(object raw, string expected)
    {
        var result = _encoder.ToCanonical(raw, TestFixtures.IntegerType(), CanonicalizationRules.None);

        Assert.True(result.Success);
        Assert.Equal(expected, result.Canonical);
    }

    [Fact]
    public void ToCanonical_decimal_strips_incidental_trailing_zeros()
    {
        // Sin fixed_scale declarado: 10.50 y 10.5 deben colapsar al mismo canónico.
        var type = new TypeDescriptor
        {
            CanonicalType = CanonicalDataType.Decimal,
            Native = new NativeTypeSpec { TypeName = "decimal" },
            Policy = MappingPolicy.Exact
        };

        var first = _encoder.ToCanonical("10.50", type, CanonicalizationRules.None);
        var second = _encoder.ToCanonical("10.5", type, CanonicalizationRules.None);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(first.Canonical, second.Canonical);
    }

    [Fact]
    public void ToCanonical_decimal_respects_fixed_scale_from_facets()
    {
        var type = TestFixtures.DecimalType(scale: 4);

        var result = _encoder.ToCanonical("10.5", type, CanonicalizationRules.None);

        Assert.True(result.Success);
        Assert.Equal("10.5000", result.Canonical);
    }

    [Theory]
    [InlineData("MarÍa", "MARÍA")]
    [InlineData("  spaced  ", "SPACED")]
    public void ToCanonical_text_applies_trim_and_case_fold_rules(string raw, string expected)
    {
        var rules = new CanonicalizationRules { Trim = true, CaseFold = true };

        var result = _encoder.ToCanonical(raw, TestFixtures.TextType(), rules);

        Assert.True(result.Success);
        Assert.Equal(expected, result.Canonical);
    }

    [Fact]
    public void ToCanonical_text_numeric_normalization_strips_leading_zeros_only_when_it_looks_numeric()
    {
        var rules = new CanonicalizationRules { NumericNormalization = true };

        var numeric = _encoder.ToCanonical("00123", TestFixtures.TextType(), rules);
        var nonNumeric = _encoder.ToCanonical("ABC123", TestFixtures.TextType(), rules);

        Assert.Equal("123", numeric.Canonical);
        Assert.Equal("ABC123", nonNumeric.Canonical);
    }

    [Fact]
    public void ToCanonical_enum_out_of_declared_domain_fails_without_throwing()
    {
        var type = new TypeDescriptor
        {
            CanonicalType = CanonicalDataType.Enumeration,
            Native = new NativeTypeSpec { TypeName = "enum" },
            Policy = MappingPolicy.Exact,
            Facets = new TypeFacets { EnumMembers = ["active", "inactive"] }
        };

        var result = _encoder.ToCanonical("unknown", type, CanonicalizationRules.None);

        Assert.False(result.Success);
        Assert.Equal(CanonicalizationFailure.OutOfDeclaredDomain, result.Failure);
    }

    [Fact]
    public void ToCanonical_unparseable_value_fails_as_a_result_not_an_exception()
    {
        var result = _encoder.ToCanonical("not-a-number", TestFixtures.IntegerType(), CanonicalizationRules.None);

        Assert.False(result.Success);
        Assert.Equal(CanonicalizationFailure.Unparseable, result.Failure);
    }

    [Fact]
    public void FromCanonical_integer_round_trips_as_long()
    {
        var canonical = _encoder.ToCanonical("0042", TestFixtures.IntegerType(), CanonicalizationRules.None).Canonical!;

        var value = _encoder.FromCanonical(canonical, TestFixtures.IntegerType());

        Assert.Equal(42L, value);
    }

    [Fact]
    public void FromCanonical_date_round_trips_as_dateonly()
    {
        var type = new TypeDescriptor
        {
            CanonicalType = CanonicalDataType.Date,
            Native = new NativeTypeSpec { TypeName = "date" },
            Policy = MappingPolicy.Exact
        };

        var canonical = _encoder.ToCanonical(new DateTime(2024, 3, 15), type, CanonicalizationRules.None).Canonical!;
        var value = _encoder.FromCanonical(canonical, type);

        Assert.Equal(new DateOnly(2024, 3, 15), value);
    }

    [Fact]
    public void FromCanonical_uuid_round_trips_as_guid()
    {
        var type = TestFixtures.UuidType();
        var original = Guid.NewGuid();

        var canonical = _encoder.ToCanonical(original, type, CanonicalizationRules.None).Canonical!;
        var value = _encoder.FromCanonical(canonical, type);

        Assert.Equal(original, value);
    }
}
