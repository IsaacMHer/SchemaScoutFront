using System.Numerics;
using SchemaScout.Domain.Masking.Crypto;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Tests de propiedad del primitivo FF1 y de la construcción entera (§7.2): biyectividad
/// exhaustiva en dominios chicos muestreables y determinismo bajo re-ejecución. Cubren el camino
/// radix &gt; 10 (radix 16 y 36) sin depender de un vector recordado.
/// </summary>
public sealed class Ff1PropertyTests
{
    private static readonly byte[] Key = Convert.FromHexString(
        "0F1E2D3C4B5A69788796A5B4C3D2E1F0FFEEDDCCBBAA99887766554433221100");

    [Theory]
    [InlineData(10, 4)] // 10 000
    [InlineData(16, 4)] // 65 536
    [InlineData(36, 3)] // 46 656
    public void Encrypt_is_a_bijection_over_the_full_domain(int radix, int length)
    {
        using var cipher = new Ff1Cipher(Key);
        var tweak = "ctx"u8.ToArray();
        var domainSize = (int)BigInteger.Pow(radix, length);
        var seen = new HashSet<string>(domainSize);

        for (var value = 0; value < domainSize; value++)
        {
            var input = ToNumerals(value, radix, length);
            var output = cipher.Encrypt(radix, input, tweak);

            Assert.Equal(length, output.Length);
            Assert.All(output, digit => Assert.InRange(digit, 0, radix - 1));
            Assert.True(seen.Add(string.Join(',', output)), "FF1 produjo una colisión: no es biyectivo.");
        }

        Assert.Equal(domainSize, seen.Count);
    }

    [Fact]
    public void Encrypt_is_deterministic()
    {
        using var cipher = new Ff1Cipher(Key);
        var input = ToNumerals(12345, 10, 6);
        var tweak = "same"u8.ToArray();

        var first = cipher.Encrypt(10, input, tweak);
        var second = cipher.Encrypt(10, input, tweak);

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(1_000_003)] // primo, para forzar cycle-walking sobre un dominio no potencia de 2
    public void IntegerFpe_permutes_the_interval(int size)
    {
        using var cipher = new Ff1Cipher(Key);
        var tweak = "iv"u8.ToArray();
        var seen = new HashSet<BigInteger>(size);

        for (var i = 0; i < size; i++)
        {
            var enciphered = IntegerFpe.Encrypt(cipher, size, i, tweak);
            Assert.InRange((int)enciphered, 0, size - 1);
            Assert.True(seen.Add(enciphered), "IntegerFpe produjo una colisión.");
        }

        Assert.Equal(size, seen.Count);
    }

    private static int[] ToNumerals(int value, int radix, int length)
    {
        var result = new int[length];
        for (var i = length - 1; i >= 0; i--)
        {
            result[i] = value % radix;
            value /= radix;
        }

        return result;
    }
}
