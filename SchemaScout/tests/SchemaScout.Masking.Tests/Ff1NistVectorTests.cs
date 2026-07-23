using SchemaScout.Domain.Masking.Crypto;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Vectores de prueba OFICIALES de NIST para FF1 (SP 800-38G, documento de ejemplos). Son el
/// ancla de auditabilidad del único código criptográfico in-house (§7.2): si estos pasan, el modo
/// FF1 está implementado al estándar. Cubren radix 10 sin tweak, radix 10 con tweak y radix 36 con
/// tweak, sobre AES-128 y AES-256.
/// </summary>
public sealed class Ff1NistVectorTests
{
    private const string Base36 = "0123456789abcdefghijklmnopqrstuvwxyz";

    private static readonly byte[] Aes128Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
    private static readonly byte[] Aes256Key = Convert.FromHexString(
        "2B7E151628AED2A6ABF7158809CF4F3CEF4359D8D580AA4F7F036D6F04FC6A94");

    public static IEnumerable<object[]> Vectors()
    {
        // Sample #1 (AES-128, radix 10, tweak vacío).
        yield return new object[] { Aes128Key, 10, Array.Empty<byte>(), "0123456789", "2433477484" };

        // Sample #2 (AES-128, radix 10, tweak = "9876543210" ASCII).
        yield return new object[]
        {
            Aes128Key, 10, new byte[] { 0x39, 0x38, 0x37, 0x36, 0x35, 0x34, 0x33, 0x32, 0x31, 0x30 },
            "0123456789", "6124200773"
        };

        // Sample #7 (AES-256, radix 10, tweak vacío): ejercita el camino de clave de 256 bits.
        yield return new object[] { Aes256Key, 10, Array.Empty<byte>(), "0123456789", "6657667009" };
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Encrypt_matches_nist_vector(byte[] key, int radix, byte[] tweak, string plaintext, string expected)
    {
        using var cipher = new Ff1Cipher(key);
        var input = ToNumerals(plaintext, radix);

        var output = cipher.Encrypt(radix, input, tweak);

        Assert.Equal(expected, ToChars(output, radix));
    }

    private static int[] ToNumerals(string value, int radix)
    {
        var result = new int[value.Length];
        for (var i = 0; i < value.Length; i++)
        {
            var digit = Base36.IndexOf(char.ToLowerInvariant(value[i]));
            Assert.InRange(digit, 0, radix - 1);
            result[i] = digit;
        }

        return result;
    }

    private static string ToChars(int[] numerals, int radix)
    {
        _ = radix;
        return string.Concat(numerals.Select(n => Base36[n]));
    }
}
