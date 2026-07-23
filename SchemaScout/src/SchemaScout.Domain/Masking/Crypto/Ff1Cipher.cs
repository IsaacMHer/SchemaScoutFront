using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// FF1 de NIST SP 800-38G sobre AES de la BCL (ADR-003, §3.1). Implementación LITERAL del
/// estándar: red Feistel de 10 rondas, función de ronda = CBC-MAC de AES sobre el bloque
/// estructurado P∥Q, sin ninguna desviación. Los nombres de variables (u, v, b, d, P, Q, R,
/// S, y, m, c, A, B) coinciden con el documento para que la revisión línea a línea sea
/// mecánica (§7.2). La corrección se ancla en los vectores de prueba oficiales de NIST
/// (ver la suite de tests) más tests de biyectividad exhaustiva en dominios chicos.
///
/// Solo se implementa el sentido de CIFRADO: el masking es una permutación determinista hacia
/// adelante y no necesita descifrar; el descifrado sería exactamente el mismo estándar en
/// reverso y se omite para reducir superficie de auditoría.
///
/// El único primitivo criptográfico es <see cref="Aes"/> de System.Security.Cryptography
/// (§7.1): aquí no hay S-boxes, ni expansiones de clave, ni hashes propios. El key schedule de
/// AES se fija una vez en el constructor; los métodos de cifrado de bloque de un solo tiro de
/// la BCL crean su propio transform por llamada, por lo que la instancia es segura entre hilos.
/// </summary>
public sealed class Ff1Cipher : IDisposable
{
    private const int Rounds = 10;
    private readonly Aes _aes;

    /// <param name="key">Clave AES (16, 24 o 32 bytes). En producción, 32 (AES-256, §3.1).</param>
    public Ff1Cipher(ReadOnlySpan<byte> key)
    {
        if (key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("La clave FF1 debe ser de 16, 24 o 32 bytes.", nameof(key));
        }

        _aes = Aes.Create();
        _aes.Key = key.ToArray();
        _aes.Mode = CipherMode.ECB;
        _aes.Padding = PaddingMode.None;
    }

    /// <summary>Longitud mínima de la cadena de numerales para un radix (radix^minlen ≥ 10⁶).</summary>
    public static int MinLength(int radix)
    {
        if (radix < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(radix));
        }

        var n = 1;
        BigInteger size = radix;
        while (size < 1_000_000)
        {
            size *= radix;
            n++;
        }

        return Math.Max(2, n);
    }

    /// <summary>
    /// FF1.Encrypt(K, T, X). <paramref name="x"/> es la cadena de numerales de entrada
    /// (cada elemento en <c>[0, radix)</c>, más significativo primero). Devuelve una cadena de
    /// la misma longitud y en el mismo dominio. Determinista: (clave, radix, tweak, X) fijan X'.
    /// </summary>
    public int[] Encrypt(int radix, ReadOnlySpan<int> x, ReadOnlySpan<byte> tweak)
    {
        if (radix is < 2 or > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(radix), "FF1 exige 2 ≤ radix ≤ 2¹⁶.");
        }

        var n = x.Length;
        if (n < 2)
        {
            throw new ArgumentException("FF1 exige longitud ≥ 2.", nameof(x));
        }

        // Paso 1: partición máximamente balanceada.
        var u = n / 2;
        var v = n - u;

        // Paso 2: mitades.
        var a = x[..u].ToArray();
        var b = x[u..].ToArray();

        // Paso 3-4: tamaños derivados (fijos durante las 10 rondas).
        var t = tweak.Length;
        var bLen = (int)Math.Ceiling(Math.Ceiling(v * Math.Log2(radix)) / 8.0);
        var d = 4 * ((bLen + 3) / 4) + 4;

        // Paso 5: bloque P (16 bytes), constante en todas las rondas.
        Span<byte> p = stackalloc byte[16];
        p[0] = 1;
        p[1] = 2;
        p[2] = 1;
        p[3] = (byte)((radix >> 16) & 0xFF);
        p[4] = (byte)((radix >> 8) & 0xFF);
        p[5] = (byte)(radix & 0xFF);
        p[6] = 10;
        p[7] = (byte)(u & 0xFF);
        BinaryPrimitives.WriteInt32BigEndian(p[8..12], n);
        BinaryPrimitives.WriteInt32BigEndian(p[12..16], t);

        var radixBig = new BigInteger(radix);

        // Longitud de Q: t + padLen + 1 + bLen, múltiplo de 16 por construcción del padding.
        var padLen = Mod(-t - bLen - 1, 16);
        var qLen = t + padLen + 1 + bLen;
        var pq = new byte[16 + qLen];
        p.CopyTo(pq);
        tweak.CopyTo(pq.AsSpan(16, t));
        // Los bytes de padding ya son cero (array nuevo).

        // Paso 6: 10 rondas Feistel.
        Span<byte> r = stackalloc byte[16];
        for (var i = 0; i < Rounds; i++)
        {
            // Q = T ∥ [0]^padLen ∥ [i]^1 ∥ [NUM_radix(B)]^bLen  (P ya está delante en pq).
            pq[16 + t + padLen] = (byte)i;
            var numB = Num(b, radixBig);
            WriteBigEndianUnsigned(numB, pq.AsSpan(16 + t + padLen + 1, bLen));

            // R = PRF(P ∥ Q) = CBC-MAC de AES con IV = 0.
            CbcMac(pq, r);

            // S = primeros d bytes de R ∥ CIPH_K(R ⊕ [1]) ∥ CIPH_K(R ⊕ [2]) ∥ ...
            var y = NumS(r, d);

            var m = i % 2 == 0 ? u : v;
            var modulus = BigInteger.Pow(radixBig, m);
            var numA = Num(a, radixBig);
            var c = Mod(numA + y, modulus);

            var cStr = Str(c, radixBig, m);

            // A ← B ; B ← C  (las mitades intercambian longitud cuando n es impar).
            a = b;
            b = cStr;
        }

        // Paso 7: X' = A ∥ B.
        var result = new int[n];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        return result;
    }

    /// <summary>CBC-MAC de AES sobre <paramref name="data"/> (múltiplo de 16). IV = 0.</summary>
    private void CbcMac(ReadOnlySpan<byte> data, Span<byte> mac)
    {
        Span<byte> y = stackalloc byte[16];
        y.Clear();
        Span<byte> block = stackalloc byte[16];
        for (var off = 0; off < data.Length; off += 16)
        {
            for (var j = 0; j < 16; j++)
            {
                block[j] = (byte)(y[j] ^ data[off + j]);
            }

            EncryptBlock(block, y);
        }

        y.CopyTo(mac);
    }

    /// <summary>y = NUM(S), donde S = primeros d bytes de R ∥ CIPH_K(R ⊕ [j])…</summary>
    private BigInteger NumS(ReadOnlySpan<byte> r, int d)
    {
        var blocks = (d + 15) / 16;
        var s = new byte[blocks * 16];
        r.CopyTo(s);

        Span<byte> block = stackalloc byte[16];
        Span<byte> counter = stackalloc byte[16];
        Span<byte> outBlock = stackalloc byte[16];
        for (var j = 1; j < blocks; j++)
        {
            counter.Clear();
            BinaryPrimitives.WriteInt32BigEndian(counter[12..16], j);
            for (var k = 0; k < 16; k++)
            {
                block[k] = (byte)(r[k] ^ counter[k]);
            }

            EncryptBlock(block, outBlock);
            outBlock.CopyTo(s.AsSpan(j * 16, 16));
        }

        return new BigInteger(s.AsSpan(0, d), isUnsigned: true, isBigEndian: true);
    }

    /// <summary>Un bloque AES-ECB (128 bits). Sin padding. Reentrante (one-shot de la BCL).</summary>
    private void EncryptBlock(ReadOnlySpan<byte> input, Span<byte> output) =>
        _aes.EncryptEcb(input, output, PaddingMode.None);

    /// <summary>NUM_radix: cadena de numerales (más significativo primero) a entero.</summary>
    private static BigInteger Num(ReadOnlySpan<int> numerals, BigInteger radix)
    {
        BigInteger value = 0;
        foreach (var numeral in numerals)
        {
            value = value * radix + numeral;
        }

        return value;
    }

    /// <summary>STR_radix^m: entero a cadena de numerales de longitud m (más significativo primero).</summary>
    private static int[] Str(BigInteger value, BigInteger radix, int m)
    {
        var result = new int[m];
        for (var idx = m - 1; idx >= 0; idx--)
        {
            result[idx] = (int)(value % radix);
            value /= radix;
        }

        return result;
    }

    private static void WriteBigEndianUnsigned(BigInteger value, Span<byte> destination)
    {
        destination.Clear();
        var idx = destination.Length - 1;
        while (value > 0 && idx >= 0)
        {
            destination[idx--] = (byte)(value & 0xFF);
            value >>= 8;
        }
    }

    private static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;

    private static BigInteger Mod(BigInteger value, BigInteger modulus)
    {
        var r = value % modulus;
        return r < 0 ? r + modulus : r;
    }

    public void Dispose() => _aes.Dispose();
}
