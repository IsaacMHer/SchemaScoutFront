using System.Numerics;
using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// FPE (FF1) sobre un alfabeto cerrado de longitud fija. Biyectivo y determinista. El dominio
/// cumple el piso de FF1 si <c>|alfabeto|^longitud ≥ 10⁶</c>.
/// </summary>
public sealed class FpeAlphanumericProvider : IMaskingProvider
{
    public MaskingMethod Method => MaskingMethod.FpeAlphanumeric;

    public bool Supports(ValueDomainDescriptor domain)
    {
        if (domain.Kind != ValueDomainKind.FixedAlphabet || string.IsNullOrEmpty(domain.Alphabet) || domain.Length < 1)
        {
            return false;
        }

        return BigInteger.Pow(domain.Alphabet.Length, domain.Length) >= 1_000_000;
    }

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        var domain = context.OutputDomain;
        if (!Supports(domain))
        {
            throw new FormatNotMaskableException("El dominio alfanumérico no cumple el piso de FF1 (10⁶).");
        }

        var finite = new FixedAlphabetDomain(domain.Alphabet!, domain.Length);
        return DomainFpe.Mask(finite, canonicalValue, context.Key.Material.Ff1, context.Tweak.Span);
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.FixedAlphabet },
        MinimumDomainSize = 1_000_000,
        IsInjective = true
    };
}
