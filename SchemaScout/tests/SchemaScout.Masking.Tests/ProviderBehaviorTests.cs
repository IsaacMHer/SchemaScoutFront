using System.Globalization;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.CheckDigits;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.Masking.Providers.CompositeFormat;
using SchemaScout.Masking.Tests.Support;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Comportamiento por proveedor: determinismo (incluida la reproducibilidad entre instancias del
/// vault), preservación de formato/validez estructural, separación por tweak y —para
/// identificadores— que ningún valor enmascarado coincide con su original.
/// </summary>
public sealed class ProviderBehaviorTests
{
    // Entradas válidas, con verificador correcto calculado a mano (ver CheckDigitTests).
    private const string ValidRfcFisica = "AAAA010101AA0";
    private const string ValidRfcMoral = "AAA010101AA1";
    private const string ValidCurp = "MARA900101HDFRRL01";
    private const string ValidClabe = "002000000000000008";

    [Fact]
    public void FpeNumeric_preserves_format_and_is_deterministic()
    {
        using var harness = new MaskingHarness();
        var provider = new FpeNumericProvider();
        var context = harness.Context(ValueDomainDescriptor.Numeric(10));

        var first = provider.Mask("5512345678", context);
        var second = provider.Mask("5512345678", context);

        Assert.Equal(first, second);
        Assert.Equal(10, first.Length);
        Assert.All(first, ch => Assert.True(char.IsAsciiDigit(ch)));
    }

    [Fact]
    public void FpeNumeric_is_reproducible_across_vault_instances()
    {
        using var harnessA = new MaskingHarness();
        using var harnessB = new MaskingHarness();
        var provider = new FpeNumericProvider();

        var a = provider.Mask("5512345678", harnessA.Context(ValueDomainDescriptor.Numeric(10)));
        var b = provider.Mask("5512345678", harnessB.Context(ValueDomainDescriptor.Numeric(10)));

        Assert.Equal(a, b);
    }

    [Fact]
    public void Different_tweak_yields_different_permutation()
    {
        using var harness = new MaskingHarness();
        var provider = new FpeNumericProvider();

        var underA = provider.Mask("5512345678", harness.Context(ValueDomainDescriptor.Numeric(10), "dom/A"));
        var underB = provider.Mask("5512345678", harness.Context(ValueDomainDescriptor.Numeric(10), "dom/B"));

        Assert.NotEqual(underA, underB);
    }

    [Fact]
    public void DomainPermutation_maps_into_the_catalog_bijectively()
    {
        using var harness = new MaskingHarness();
        var provider = new DomainPermutationProvider();
        var members = new[] { "activo", "inactivo", "suspendido", "cancelado", "moroso" };
        var domain = ValueDomainDescriptor.CatalogDomain(members, "estatus", "hash-estatus-v1");
        var context = harness.Context(domain);

        var outputs = members.Select(m => provider.Mask(m, context)).ToArray();

        Assert.All(outputs, o => Assert.Contains(o, members));
        Assert.Equal(members.Length, outputs.Distinct().Count()); // biyección: sin colisiones
        Assert.Equal(outputs[0], provider.Mask(members[0], context)); // determinista
    }

    [Fact]
    public void BoundedPerturbation_stays_within_bounds_preserves_zero_and_is_deterministic()
    {
        using var harness = new MaskingHarness();
        var provider = new BoundedPerturbationProvider(0.10);
        var domain = new ValueDomainDescriptor { Kind = ValueDomainKind.Decimal, Scale = 2 };
        var context = harness.Context(domain);

        var masked = provider.Mask("1250.00", context);
        var value = decimal.Parse(masked, CultureInfo.InvariantCulture);

        Assert.InRange(value, 1125.00m, 1375.00m); // ±10%
        Assert.Equal(masked, provider.Mask("1250.00", context)); // determinista
        Assert.Equal("0.00", provider.Mask("0.00", context)); // cero preservado
    }

    [Fact]
    public void DateShift_stays_within_window_and_is_deterministic()
    {
        using var harness = new MaskingHarness();
        var provider = new DateShiftProvider(30);
        var domain = ValueDomainDescriptor.Dates(new DateOnly(1900, 1, 1), new DateOnly(2100, 1, 1));
        var context = harness.Context(domain);

        var masked = provider.Mask("1990-05-15", context);
        var date = DateOnly.ParseExact(masked, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var original = new DateOnly(1990, 5, 15);

        Assert.InRange(Math.Abs(date.DayNumber - original.DayNumber), 0, 30);
        Assert.Equal(masked, provider.Mask("1990-05-15", context));
    }

    [Fact]
    public void DeterministicToken_preserves_shape_and_injectivity()
    {
        using var harness = new MaskingHarness();
        var provider = new DeterministicTokenProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite("CLABE"));

        var a = provider.Mask("ABC-123-xyz", context);
        var b = provider.Mask("ABC-123-xyz", context);
        var c = provider.Mask("ABC-124-xyz", context);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal("ABC-123-xyz".Length, a.Length);
        Assert.Equal('-', a[3]); // separadores estructurales preservados
        Assert.Equal('-', a[7]);
        Assert.True(char.IsAsciiLetterUpper(a[0]));
        Assert.True(char.IsAsciiDigit(a[4]));
        Assert.True(char.IsAsciiLetterLower(a[8]));
    }

    [Theory]
    [InlineData(ValidRfcFisica)]
    [InlineData(ValidRfcMoral)]
    public void Rfc_output_is_valid_deterministic_and_differs_from_original(string rfc)
    {
        using var harness = new MaskingHarness();
        var provider = new RfcMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(RfcMaskingProvider.FormatId));

        var masked = provider.Mask(rfc, context);

        Assert.Equal(rfc.Length, masked.Length);
        Assert.True(CheckDigits.IsValidRfc(masked), "El RFC enmascarado debe tener verificador válido.");
        Assert.NotEqual(rfc, masked);
        Assert.Equal(masked, provider.Mask(rfc, context));
    }

    [Fact]
    public void Curp_output_is_valid_deterministic_preserves_sex_and_century()
    {
        using var harness = new MaskingHarness();
        var provider = new CurpMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(CurpMaskingProvider.FormatId));

        var masked = provider.Mask(ValidCurp, context);

        Assert.Equal(18, masked.Length);
        Assert.True(CheckDigits.IsValidCurp(masked), "La CURP enmascarada debe tener verificador válido.");
        Assert.NotEqual(ValidCurp, masked);
        Assert.Equal(ValidCurp[10], masked[10]); // sexo preservado (passthrough documentado)
        Assert.True(char.IsDigit(masked[16])); // siglo preservado: homonimia sigue siendo dígito
        Assert.Equal(masked, provider.Mask(ValidCurp, context));
    }

    [Fact]
    public void Clabe_output_is_valid_deterministic_and_bank_is_real()
    {
        using var harness = new MaskingHarness();
        var provider = new ClabeMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(ClabeMaskingProvider.FormatId));

        var masked = provider.Mask(ValidClabe, context);

        Assert.Equal(18, masked.Length);
        Assert.True(CheckDigits.IsValidClabe(masked), "La CLABE enmascarada debe tener control válido.");
        Assert.NotEqual(ValidClabe, masked);
        Assert.Equal(masked, provider.Mask(ValidClabe, context));
    }

    [Fact]
    public void Invalid_identifier_is_diverted_to_token_without_recomputing_check_digit()
    {
        using var harness = new MaskingHarness();
        var provider = new RfcMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(RfcMaskingProvider.FormatId));

        // Verificador incorrecto (…AA5 en vez de …AA0): se preserva como inválido.
        const string dirty = "AAAA010101AA5";
        var masked = provider.Mask(dirty, context);

        Assert.Equal(dirty.Length, masked.Length);
        Assert.False(CheckDigits.IsValidRfc(masked), "Un RFC inválido no debe 'lavarse' a válido (§1.3).");
    }

    [Fact]
    public void Redact_and_passthrough_behave_as_specified()
    {
        using var harness = new MaskingHarness();
        var redact = new RedactProvider();
        var passthrough = new PassthroughProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite("X"));

        Assert.Equal("REDACTED", redact.Mask("cualquier cosa", context));
        Assert.Equal("cualquier cosa", passthrough.Mask("cualquier cosa", context));
    }
}
