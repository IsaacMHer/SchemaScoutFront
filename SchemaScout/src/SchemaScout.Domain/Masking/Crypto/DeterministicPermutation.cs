using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Permutación con clave de <c>[0, m)</c> por Fisher–Yates determinista alimentado por un
/// stream AES-CTR (§3.6). La clave del stream es <c>HKDF(k_perm, info = tweak ∥ "perm")</c>,
/// de modo que cada tweak induce una permutación independiente pero estable. Los índices se
/// obtienen por muestreo por rechazo sobre el stream (sin sesgo de módulo). O(m) memoria y
/// construcción; las consultas posteriores son O(1). Toda la aleatoriedad es criptográfica
/// (AES de la BCL): no hay DRBG propio (§7.1).
/// </summary>
public sealed class DeterministicPermutation
{
    private readonly int[] _forward;

    private DeterministicPermutation(int[] forward) => _forward = forward;

    /// <summary>Imagen de <paramref name="index"/> bajo la permutación.</summary>
    public int MapForward(int index) => _forward[index];

    /// <summary>
    /// Construye la permutación de tamaño <paramref name="size"/> con la subclave de permutación
    /// del dominio y el tweak dado. Determinista: (permKey, tweak, size) fijan la permutación.
    /// </summary>
    public static DeterministicPermutation Build(int size, ReadOnlySpan<byte> permKey, ReadOnlySpan<byte> tweak)
    {
        if (size < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        // info = tweak ∥ "perm"
        Span<byte> info = tweak.Length + 4 <= 256 ? stackalloc byte[tweak.Length + 4] : new byte[tweak.Length + 4];
        tweak.CopyTo(info);
        "perm"u8.CopyTo(info[tweak.Length..]);

        Span<byte> streamKey = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, permKey, streamKey, salt: ReadOnlySpan<byte>.Empty, info);

        var forward = new int[size];
        for (var i = 0; i < size; i++)
        {
            forward[i] = i;
        }

        using var stream = new AesCtrStream(streamKey);
        CryptographicOperations.ZeroMemory(streamKey);

        // Fisher–Yates: para i de m-1 hacia 1, j = uniforme en [0, i]; swap(i, j).
        for (var i = size - 1; i >= 1; i--)
        {
            var j = stream.NextBelow((uint)(i + 1));
            (forward[i], forward[(int)j]) = (forward[(int)j], forward[i]);
        }

        return new DeterministicPermutation(forward);
    }

    /// <summary>
    /// Stream AES-CTR determinista (contador de 128 bits desde cero) como fuente de enteros sin
    /// sesgo por rechazo. AES es el único primitivo (§7.1).
    /// </summary>
    private sealed class AesCtrStream : IDisposable
    {
        private readonly Aes _aes;
        private ulong _counter;
        private readonly byte[] _block = new byte[16];
        private int _offset = 16;

        public AesCtrStream(ReadOnlySpan<byte> key)
        {
            _aes = Aes.Create();
            _aes.Key = key.ToArray();
            _aes.Mode = CipherMode.ECB;
            _aes.Padding = PaddingMode.None;
        }

        /// <summary>Entero uniforme en <c>[0, bound)</c> por muestreo por rechazo (sin sesgo).</summary>
        public uint NextBelow(uint bound)
        {
            if (bound <= 1)
            {
                return 0;
            }

            // Umbral de rechazo: descarta la cola que rompería la uniformidad.
            var limit = uint.MaxValue - (uint.MaxValue % bound);
            while (true)
            {
                var candidate = NextUInt32();
                if (candidate < limit)
                {
                    return candidate % bound;
                }
            }
        }

        private uint NextUInt32()
        {
            if (_offset > 12)
            {
                RefillBlock();
            }

            var value = BinaryPrimitives.ReadUInt32LittleEndian(_block.AsSpan(_offset, 4));
            _offset += 4;
            return value;
        }

        private void RefillBlock()
        {
            Span<byte> counterBlock = stackalloc byte[16];
            counterBlock.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(counterBlock[8..16], _counter);
            _counter++;
            _aes.EncryptEcb(counterBlock, _block, PaddingMode.None);
            _offset = 0;
        }

        public void Dispose() => _aes.Dispose();
    }
}
