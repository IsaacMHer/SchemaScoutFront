namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Redacción a valor fijo. La opción más segura cuando nada aguas abajo necesita el valor
/// (texto libre, observaciones) y el default para <c>normalized_type = 'other'</c> (§2.1).
/// Determinista y trivialmente no reversible.
/// </summary>
public sealed class RedactProvider : IMaskingProvider
{
    private readonly string _replacement;

    public RedactProvider(string replacement = "REDACTED") => _replacement = replacement;

    public MaskingMethod Method => MaskingMethod.Redact;

    public bool Supports(ValueDomainDescriptor domain) => true;

    public string Mask(string canonicalValue, in MaskingContext context) => _replacement;

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = Enum.GetValues<ValueDomainKind>(),
        MinimumDomainSize = 1,
        IsInjective = false,
        UsesTweak = false
    };
}
