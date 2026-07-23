using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.CheckDigits;
using SchemaScout.Domain.Masking.Providers.CompositeFormat;
using SchemaScout.Masking.Tests.Support;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Sobre un lote de identificadores válidos, ningún valor enmascarado coincide con su original y
/// todos siguen siendo estructuralmente válidos. A nivel de identificador compuesto la
/// auto-igualdad es astronómicamente improbable (varios subcampos independientes + verificador
/// derivado), y se exige estrictamente.
/// </summary>
public sealed class NoSelfEqualityTests
{
    [Fact]
    public void No_masked_clabe_equals_its_original()
    {
        using var harness = new MaskingHarness();
        var provider = new ClabeMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(ClabeMaskingProvider.FormatId));

        foreach (var clabe in GenerateValidClabes(500))
        {
            var masked = provider.Mask(clabe, context);
            Assert.True(CheckDigits.IsValidClabe(masked));
            Assert.NotEqual(clabe, masked);
        }
    }

    [Fact]
    public void No_masked_rfc_equals_its_original()
    {
        using var harness = new MaskingHarness();
        var provider = new RfcMaskingProvider();
        var context = harness.Context(ValueDomainDescriptor.Composite(RfcMaskingProvider.FormatId));

        foreach (var rfc in GenerateValidRfcs(500))
        {
            var masked = provider.Mask(rfc, context);
            Assert.True(CheckDigits.IsValidRfc(masked));
            Assert.NotEqual(rfc, masked);
        }
    }

    private static IEnumerable<string> GenerateValidClabes(int count)
    {
        var rng = new Random(20260719);
        for (var produced = 0; produced < count; produced++)
        {
            var payload = new char[17];
            payload[0] = '0';
            payload[1] = '0';
            payload[2] = '2'; // banco 002, en el catálogo
            for (var i = 3; i < 17; i++)
            {
                payload[i] = (char)('0' + rng.Next(10));
            }

            yield return new string(payload) + CheckDigits.Clabe(payload);
        }
    }

    private static IEnumerable<string> GenerateValidRfcs(int count)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string homo = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var rng = new Random(42);
        for (var n = 0; n < count; n++)
        {
            var body = new char[12];
            for (var i = 0; i < 4; i++)
            {
                body[i] = letters[rng.Next(letters.Length)];
            }

            // Fecha válida yyMMdd. yy en 1..25 ⇒ el proveedor resuelve 2001..2025 (≤ hoy),
            // el mismo siglo que usamos aquí para validar el día.
            var year = rng.Next(1, 26);
            var month = rng.Next(1, 13);
            var day = rng.Next(1, DateTime.DaysInMonth(2000 + year, month) + 1);
            var date = $"{year:D2}{month:D2}{day:D2}";
            date.CopyTo(0, body, 4, 6);
            body[10] = homo[rng.Next(homo.Length)];
            body[11] = homo[rng.Next(homo.Length)];

            yield return new string(body) + CheckDigits.Rfc(body);
        }
    }
}
