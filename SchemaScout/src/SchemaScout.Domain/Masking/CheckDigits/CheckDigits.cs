using System.Globalization;

namespace SchemaScout.Domain.Masking.CheckDigits;

/// <summary>
/// Dígitos verificadores oficiales (§4). Aritmética determinista pura, no criptografía: se
/// testea contra casos publicados. El verificador NO se cifra; se DERIVA de la carga útil ya
/// enmascarada, de modo que la salida pasa cualquier validador estructural del cliente (§1.2) y
/// aporta cero entropía al dominio (§4).
/// </summary>
public static class CheckDigits
{
    // Tabla de valuación de CURP: índice del carácter = su valor.
    private const string CurpAlphabet = "0123456789ABCDEFGHIJKLMNÑOPQRSTUVWXYZ";

    // Tabla oficial del SAT para el RFC (incluye espacio, Ñ y &).
    private const string RfcAlphabet = "0123456789ABCDEFGHIJKLMN&OPQRSTUVWXYZ Ñ";

    /// <summary>
    /// CLABE (dígito 18): suma ponderada de los 17 primeros con pesos cíclicos 3,7,1, cada
    /// producto mod 10; control = (10 − suma mod 10) mod 10.
    /// </summary>
    public static char Clabe(ReadOnlySpan<char> first17)
    {
        if (first17.Length != 17)
        {
            throw new ArgumentException("La CLABE requiere 17 dígitos de carga útil.", nameof(first17));
        }

        ReadOnlySpan<int> weights = stackalloc int[] { 3, 7, 1 };
        var sum = 0;
        for (var i = 0; i < 17; i++)
        {
            var digit = first17[i] - '0';
            if (digit is < 0 or > 9)
            {
                throw new ArgumentException("La CLABE solo admite dígitos.", nameof(first17));
            }

            sum += digit * weights[i % 3] % 10;
        }

        var control = (10 - sum % 10) % 10;
        return (char)('0' + control);
    }

    /// <summary>
    /// CURP (posición 18): cada uno de los 17 caracteres se valúa contra la tabla y se pondera
    /// por (18 − posición) con posición 1..17; dígito = (10 − suma mod 10) mod 10.
    /// </summary>
    public static char Curp(ReadOnlySpan<char> first17)
    {
        if (first17.Length != 17)
        {
            throw new ArgumentException("La CURP requiere 17 caracteres de carga útil.", nameof(first17));
        }

        var sum = 0;
        for (var i = 0; i < 17; i++)
        {
            var value = CurpAlphabet.IndexOf(first17[i]);
            if (value < 0)
            {
                throw new ArgumentException("Carácter fuera de la tabla de valuación de la CURP.", nameof(first17));
            }

            sum += value * (18 - (i + 1));
        }

        var control = (10 - sum % 10) % 10;
        return (char)('0' + control);
    }

    /// <summary>
    /// RFC (último carácter de la homoclave): módulo 11 sobre los 12 caracteres previos
    /// (con espacio antepuesto en persona moral para completar 12), valuados por la tabla del SAT
    /// y ponderados de 13 a 2; residuo 0 → '0', 10 → 'A', resto → 11 − residuo.
    /// </summary>
    public static char Rfc(ReadOnlySpan<char> payload)
    {
        // payload: 12 (física) o 11 (moral) caracteres previos al verificador. La convención del
        // SAT rellena por la izquierda con espacio hasta 12 y pondera de 13 a 2.
        Span<char> padded = stackalloc char[12];
        padded.Fill(' ');
        payload.CopyTo(padded[(12 - payload.Length)..]);

        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var value = RfcAlphabet.IndexOf(padded[i]);
            if (value < 0)
            {
                throw new ArgumentException("Carácter fuera de la tabla oficial del RFC.", nameof(payload));
            }

            sum += value * (13 - i);
        }

        var residue = sum % 11;
        return residue switch
        {
            0 => '0',
            1 => 'A',
            _ => Digit(11 - residue)
        };
    }

    private static char Digit(int value) =>
        value == 10 ? 'A' : (char)('0' + value);

    /// <summary>Comprueba el verificador de una CLABE completa (18 dígitos).</summary>
    public static bool IsValidClabe(string clabe) =>
        clabe.Length == 18 && clabe.All(char.IsDigit) && Clabe(clabe.AsSpan(0, 17)) == clabe[17];

    /// <summary>Comprueba el verificador de una CURP completa (18 caracteres).</summary>
    public static bool IsValidCurp(string curp) =>
        curp.Length == 18 && Curp(curp.AsSpan(0, 17)) == curp[17];

    /// <summary>Comprueba el verificador de un RFC completo (12 o 13 caracteres).</summary>
    public static bool IsValidRfc(string rfc)
    {
        if (rfc.Length is not (12 or 13))
        {
            return false;
        }

        var payload = rfc[..^1];
        return char.ToUpper(Rfc(payload), CultureInfo.InvariantCulture) == char.ToUpper(rfc[^1], CultureInfo.InvariantCulture);
    }
}
