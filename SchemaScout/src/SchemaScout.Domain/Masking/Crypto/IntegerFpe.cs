using System.Numerics;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// FPE sobre un intervalo entero <c>[0, N)</c> por rank-then-encipher con radix 2 y
/// cycle-walking (§3.3–§3.4). Elegir radix 2 con <c>n = ⌈log₂ N⌉</c> no es estético: garantiza
/// <c>2ⁿ &lt; 2N</c> SIEMPRE, acotando el cycle-walking a esperanza &lt; 2 iteraciones sea cual
/// sea el tamaño del dominio (§3.3). Es el primitivo que usan los subcampos de un identificador
/// compuesto, cuyo dominio puede ser &lt; 10⁶.
///
/// El piso de seguridad de FF1 (radix^n ≥ 10⁶, SP 800-38G) NO se impone aquí: aplica a columnas
/// FPE STANDALONE y lo verifican los proveedores en <c>Supports()</c> al activar la política
/// (§3.1). Un subcampo (la homoclave de un RFC, la posición 17 de una CURP) es parte de un
/// compuesto cuya seguridad descansa en el todo y en el verificador derivado (§4), y su
/// biyectividad/determinismo —lo que importa para la integridad referencial— es exacta con
/// n = ⌈log₂ N⌉. Alternativa de diseño equivalente para dominios pequeños: DomainPermutation
/// (§3.6); aquí se prefiere el mismo primitivo FF1 para no materializar una tabla O(N) por
/// subcampo.
///
/// La biyección sobre <c>[0, N)</c> es exacta: la restricción de una permutación a la
/// intersección de sus ciclos con S es una permutación de S. Determinista: mismo índice ⇒
/// mismo camino ⇒ misma salida.
/// </summary>
public static class IntegerFpe
{
    // Tope defensivo (§3.4): con 2ⁿ < 2N, P(>128) es criptográficamente inalcanzable. Superarlo
    // es un bug de invariante, nunca un error de datos.
    private const int MaxCycleWalk = 128;

    /// <summary>Número de bits (numerales radix 2) del dominio ambiente: <c>⌈log₂ N⌉</c>, mínimo 2
    /// (FF1 exige longitud ≥ 2). Con esto <c>2ⁿ &lt; 2N</c>, el régimen barato de cycle-walking.</summary>
    public static int AmbientBits(BigInteger size)
    {
        if (size <= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "El dominio FPE debe tener tamaño ≥ 2.");
        }

        var bits = 0;
        var pow = BigInteger.One;
        while (pow < size)
        {
            pow <<= 1;
            bits++;
        }

        return Math.Max(2, bits);
    }

    /// <summary>Cifra un índice de <c>[0, size)</c> a <c>[0, size)</c> con la clave y el tweak dados.</summary>
    public static BigInteger Encrypt(Ff1Cipher cipher, BigInteger size, BigInteger index, ReadOnlySpan<byte> tweak)
    {
        if (index < 0 || index >= size)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "El índice está fuera del dominio.");
        }

        var bits = AmbientBits(size);
        Span<int> buffer = bits <= 256 ? stackalloc int[bits] : new int[bits];

        var current = index;
        for (var iteration = 0; iteration < MaxCycleWalk; iteration++)
        {
            ToBits(current, buffer);
            var enciphered = cipher.Encrypt(2, buffer, tweak);
            var candidate = FromBits(enciphered);
            if (candidate < size)
            {
                return candidate;
            }

            current = candidate;
        }

        throw new MaskingInvariantViolationException(
            "El cycle-walking superó el tope defensivo; revísese la construcción del dominio.");
    }

    private static void ToBits(BigInteger value, Span<int> destination)
    {
        for (var idx = destination.Length - 1; idx >= 0; idx--)
        {
            destination[idx] = (int)(value & 1);
            value >>= 1;
        }
    }

    private static BigInteger FromBits(ReadOnlySpan<int> bits)
    {
        BigInteger value = 0;
        foreach (var bit in bits)
        {
            value = (value << 1) | (uint)bit;
        }

        return value;
    }
}
