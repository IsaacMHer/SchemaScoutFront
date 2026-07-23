using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Desplazamiento determinista y acotado de fechas (§2.9): <c>±w</c> días con w configurable.
/// Preserva orden aproximado y distribuciones; distorsiona día de semana y cortes de mes
/// (documentado). Determinista por valor canónico. Para fechas incrustadas en identificadores se
/// usa FPE sobre el dominio de fechas válidas (CompositeFormat), no este proveedor.
///
/// El formato canónico de E/S es ISO <c>yyyy-MM-dd</c>.
/// </summary>
public sealed class DateShiftProvider : IMaskingProvider
{
    private readonly int _windowDays;

    /// <param name="windowDays">Semiamplitud w del desplazamiento (default 30).</param>
    public DateShiftProvider(int windowDays = 30)
    {
        if (windowDays < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(windowDays));
        }

        _windowDays = windowDays;
    }

    public MaskingMethod Method => MaskingMethod.DateShift;

    public bool Supports(ValueDomainDescriptor domain) => domain.Kind == ValueDomainKind.DateRange;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        if (!DateOnly.TryParseExact(canonicalValue, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new FormatNotMaskableException("La fecha canónica no está en formato yyyy-MM-dd.");
        }

        // Desplazamiento uniforme en [−w, +w]: 2w+1 valores posibles, muestreo por rechazo.
        var span = (uint)(2 * _windowDays + 1);
        var draw = UniformBelow(context.Key.Material.Subkey(SubkeyPurpose.DateShift), context.Tweak.Span, canonicalValue, span);
        var shift = (int)draw - _windowDays;

        return date.AddDays(shift).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static uint UniformBelow(ReadOnlySpan<byte> key, ReadOnlySpan<byte> tweak, string value, uint bound)
    {
        var valueBytes = Encoding.UTF8.GetBytes(value);
        var counter = 0u;
        var limit = uint.MaxValue - (uint.MaxValue % bound);
        var inputLength = tweak.Length + valueBytes.Length + 4;
        Span<byte> input = inputLength <= 256 ? stackalloc byte[inputLength] : new byte[inputLength];
        Span<byte> mac = stackalloc byte[32];
        tweak.CopyTo(input);
        valueBytes.CopyTo(input[tweak.Length..]);
        while (true)
        {
            BinaryPrimitives.WriteUInt32BigEndian(input[(tweak.Length + valueBytes.Length)..], counter);
            HMACSHA256.HashData(key, input, mac);
            var candidate = BinaryPrimitives.ReadUInt32LittleEndian(mac);
            if (candidate < limit)
            {
                return candidate % bound;
            }

            counter++;
        }
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.DateRange },
        MinimumDomainSize = 1,
        IsInjective = false
    };
}
