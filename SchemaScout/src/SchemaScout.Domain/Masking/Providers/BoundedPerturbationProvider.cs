using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Perturbación multiplicativa acotada y determinista para montos (§2.8):
/// <c>masked = round_scale(v · (1 + ε))</c> con <c>ε = PRF(k_perturb, canon(v)) → uniforme en
/// [−p, +p]</c>. Preserva orden aproximado, magnitud, distribución y agregados (a diferencia de
/// cifrar el monto), y los cuadres exactos entre tablas del mismo dominio sobreviven porque es
/// determinista por valor canónico. Signo y cero se preservan.
///
/// Límite honesto (§6.5): la perturbación acotada preserva la magnitud por diseño; NO esconde
/// outliers. Para eso: bucketing, Redact o exclusión de la fila.
/// </summary>
public sealed class BoundedPerturbationProvider : IMaskingProvider
{
    private readonly double _maxRelative;

    /// <param name="maxRelative">Cota p de la perturbación relativa (default 0.10 = ±10%).</param>
    public BoundedPerturbationProvider(double maxRelative = 0.10)
    {
        if (maxRelative is <= 0 or >= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRelative), "p debe estar en (0, 1).");
        }

        _maxRelative = maxRelative;
    }

    public MaskingMethod Method => MaskingMethod.BoundedPerturbation;

    public bool Supports(ValueDomainDescriptor domain) => domain.Kind == ValueDomainKind.Decimal;

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        if (!decimal.TryParse(canonicalValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatNotMaskableException("El valor canónico no es un decimal.");
        }

        // Cero es semántico: se preserva.
        if (value == 0m)
        {
            return Format(0m, context.OutputDomain.Scale);
        }

        // ε uniforme en [−p, +p] a partir de los 64 bits altos del HMAC (sin mod ingenuo, §2.8).
        var epsilon = SignedFraction(context.Key.Material.Subkey(SubkeyPurpose.Perturbation), context.Tweak.Span, canonicalValue) * _maxRelative;
        var factor = 1m + (decimal)epsilon;
        var masked = value * factor;

        // El signo se preserva: |1 + ε| < 1 + p < 2, y ε > −1, así que el factor es positivo.
        return Format(masked, context.OutputDomain.Scale);
    }

    private static string Format(decimal value, int scale)
    {
        var rounded = Math.Round(value, Math.Max(0, scale), MidpointRounding.ToEven);
        return rounded.ToString("F" + Math.Max(0, scale), CultureInfo.InvariantCulture);
    }

    /// <summary>PRF → fracción con signo en (−1, 1), uniforme, usando 64 bits altos del HMAC.</summary>
    private static double SignedFraction(ReadOnlySpan<byte> key, ReadOnlySpan<byte> tweak, string value)
    {
        var valueBytes = Encoding.UTF8.GetBytes(value);
        var input = new byte[tweak.Length + valueBytes.Length];
        tweak.CopyTo(input);
        valueBytes.CopyTo(input.AsSpan(tweak.Length));

        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(key, input, mac);

        // 63 bits para magnitud (denominador 2^53 conserva precisión double), 1 bit para signo.
        var high = BinaryPrimitives.ReadUInt64BigEndian(mac);
        var sign = (high & 1UL) == 0 ? 1.0 : -1.0;
        var magnitude = (high >> 11) / (double)(1UL << 53); // uniforme en [0, 1), sesgo < 2⁻⁵³.
        return sign * magnitude;
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.Decimal },
        MinimumDomainSize = 1,
        IsInjective = false
    };
}
