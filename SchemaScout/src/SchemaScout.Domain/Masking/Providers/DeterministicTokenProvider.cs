using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Tokenización determinista por HMAC-SHA256 (§2.5): inyectiva en la práctica (colisión ~2⁻¹²⁸),
/// preserva la FORMA superficial (longitud y clase de carácter por posición) pero no la gramática
/// interna. Es el fallback universal: dominios &lt; 10⁶ que no encajan en un catálogo, tipos
/// exóticos y, sobre todo, valores inválidos que deben seguir siendo inválidos (§1.3, §4).
///
/// No recomputa dígitos verificadores: preserva la partición válido/inválido. Un separador
/// estructural (guiones, arrobas) se mantiene; solo se sustituyen dígitos y letras, respetando su
/// clase, de modo que la salida conserva exactamente la forma de la entrada.
/// </summary>
public sealed class DeterministicTokenProvider : IMaskingProvider
{
    public MaskingMethod Method => MaskingMethod.DeterministicToken;

    // Soporta cualquier dominio: es el fallback universal.
    public bool Supports(ValueDomainDescriptor domain) => true;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        var key = context.Key.Material.Subkey(SubkeyPurpose.HmacToken);
        using var stream = new HmacStream(key, context.Tweak.Span, canonicalValue);

        var result = new char[canonicalValue.Length];
        for (var i = 0; i < canonicalValue.Length; i++)
        {
            var ch = canonicalValue[i];
            result[i] = ch switch
            {
                >= '0' and <= '9' => (char)('0' + (int)stream.NextBelow(10)),
                >= 'A' and <= 'Z' => (char)('A' + (int)stream.NextBelow(26)),
                >= 'a' and <= 'z' => (char)('a' + (int)stream.NextBelow(26)),
                _ => ch // separadores estructurales preservados (guiones, arrobas, espacios)
            };
        }

        return new string(result);
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = Enum.GetValues<ValueDomainKind>(),
        MinimumDomainSize = 1,
        IsInjective = true
    };

    /// <summary>
    /// Stream determinista de enteros sin sesgo, derivado por bloques de HMAC-SHA256 con contador.
    /// La entrada del MAC liga tweak y valor canónico, garantizando determinismo por (clave, tweak,
    /// valor).
    /// </summary>
    private sealed class HmacStream : IDisposable
    {
        private readonly IncrementalHash _seedTemplate;
        private readonly byte[] _prefix;
        private uint _counter;
        private byte[] _block = Array.Empty<byte>();
        private int _offset;

        public HmacStream(ReadOnlySpan<byte> key, ReadOnlySpan<byte> tweak, string value)
        {
            var valueBytes = Encoding.UTF8.GetBytes(value);
            _prefix = new byte[tweak.Length + valueBytes.Length];
            tweak.CopyTo(_prefix);
            valueBytes.CopyTo(_prefix.AsSpan(tweak.Length));
            _seedTemplate = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.ToArray());
            _offset = int.MaxValue;
        }

        public uint NextBelow(uint bound)
        {
            if (bound <= 1)
            {
                return 0;
            }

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
            if (_block.Length - _offset < 4)
            {
                Refill();
            }

            var value = BinaryPrimitives.ReadUInt32LittleEndian(_block.AsSpan(_offset, 4));
            _offset += 4;
            return value;
        }

        private void Refill()
        {
            Span<byte> counterBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(counterBytes, _counter);
            _counter++;
            _seedTemplate.AppendData(_prefix);
            _seedTemplate.AppendData(counterBytes);
            _block = _seedTemplate.GetHashAndReset();
            _offset = 0;
        }

        public void Dispose() => _seedTemplate.Dispose();
    }
}
