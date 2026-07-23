using SchemaScout.Domain.Masking.Crypto;

namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// FPE (FF1) sobre un dominio numérico cerrado de longitud fija: teléfonos (10 dígitos), claves
/// numéricas de join. Biyectivo y determinista ⇒ preserva joins sin colisiones. El dominio debe
/// cumplir el piso de FF1 (10⁶): un dominio numérico de longitud L cumple si 10ᴸ ≥ 10⁶ (L ≥ 6).
/// </summary>
public sealed class FpeNumericProvider : IMaskingProvider
{
    public MaskingMethod Method => MaskingMethod.FpeNumeric;

    public bool Supports(ValueDomainDescriptor domain) =>
        domain.Kind == ValueDomainKind.NumericString
        && domain.Length >= 6; // 10⁶: piso de FF1 (§3.1).

    public string Mask(string canonicalValue, in MaskingContext context)
    {
        var domain = context.OutputDomain;
        if (!Supports(domain))
        {
            throw new FormatNotMaskableException("El dominio numérico no cumple el piso de FF1 (longitud ≥ 6).");
        }

        var finite = new NumericStringDomain(domain.Length);
        return DomainFpe.Mask(finite, canonicalValue, context.Key.Material.Ff1, context.Tweak.Span);
    }

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = new[] { ValueDomainKind.NumericString },
        MinimumDomainSize = 1_000_000,
        IsInjective = true
    };
}
