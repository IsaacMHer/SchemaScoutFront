using SchemaScout.Domain.Masking.CheckDigits;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Verifica los dígitos verificadores (§4) contra vectores calculados de forma independiente al
/// código (a mano o de una fuente real), no contra sí mismos.
/// </summary>
public sealed class CheckDigitTests
{
    [Fact]
    public void Clabe_validates_a_real_world_value()
    {
        // Ejemplo real (18 dígitos) con control 9: verificado a mano con pesos 3,7,1
        // (suma ponderada mod 10 = 61 → control = (10 − 1) mod 10 = 9).
        Assert.True(CheckDigits.IsValidClabe("032180000118359719"));
    }

    [Fact]
    public void Clabe_rejects_a_tampered_check_digit()
    {
        Assert.False(CheckDigits.IsValidClabe("032180000118359710"));
    }

    [Theory]
    [InlineData("00000000000000000", '0')] // carga cero → control 0
    [InlineData("10000000000000000", '7')] // 1×3 = 3 → control (10 − 3) = 7
    public void Clabe_control_digit_matches_hand_computation(string payload17, char expected)
    {
        Assert.Equal(expected, CheckDigits.Clabe(payload17));
    }

    [Theory]
    // "PECJ920907HDFRMS0": suma ponderada por (18 − pos) sobre la tabla de la CURP = 1907;
    // control = (10 − 1907 mod 10) mod 10 = 3.
    [InlineData("PECJ920907HDFRMS0", '3')]
    [InlineData("00000000000000000", '0')]
    public void Curp_control_digit_matches_hand_computation(string payload17, char expected)
    {
        Assert.Equal(expected, CheckDigits.Curp(payload17));
    }

    [Theory]
    // Persona física (12 caracteres de carga), pesos 13..2 sobre la tabla del SAT, módulo 11.
    [InlineData("AAAA010101AA", '0')] // suma 528, 528 mod 11 = 0 → '0'
    [InlineData("AAAA010101AB", '9')] // suma 530, 530 mod 11 = 2 → 11 − 2 = 9
    // Persona moral (11 caracteres): se antepone espacio (peso 13, valor 37) hasta 12.
    // suma 879, 879 mod 11 = 10; valor = 11 − 10 = 1 → '1' (regla del SAT: 11→'0', 10→'A').
    [InlineData("AAA010101AA", '1')]
    public void Rfc_control_char_matches_hand_computation(string payload, char expected)
    {
        Assert.Equal(expected, CheckDigits.Rfc(payload));
    }

    [Fact]
    public void Rfc_validates_full_values()
    {
        Assert.True(CheckDigits.IsValidRfc("AAAA010101AA0"));
        Assert.True(CheckDigits.IsValidRfc("AAA010101AA1"));
        Assert.False(CheckDigits.IsValidRfc("AAAA010101AA5"));
    }

    [Fact]
    public void Curp_validates_full_values()
    {
        Assert.True(CheckDigits.IsValidCurp("PECJ920907HDFRMS03"));
        Assert.False(CheckDigits.IsValidCurp("PECJ920907HDFRMS08"));
    }
}
