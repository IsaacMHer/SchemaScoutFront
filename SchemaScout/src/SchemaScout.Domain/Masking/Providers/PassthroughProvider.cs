namespace SchemaScout.Domain.Masking.Providers;

/// <summary>
/// Sin enmascarar. SOLO por decisión explícita y documentada (cuasi-identificador preservado,
/// p. ej. el sexo en la CURP, cuyo dominio de 2 elementos hace degenerada cualquier permutación
/// con clave, §2.3). Nunca es un default silencioso: la política total de tipos exige regla
/// explícita para tipos exóticos (§8 de architecture.md).
/// </summary>
public sealed class PassthroughProvider : IMaskingProvider
{
    public MaskingMethod Method => MaskingMethod.Passthrough;

    public bool Supports(ValueDomainDescriptor domain) => true;

    public string Mask(string canonicalValue, in MaskingContext context) => canonicalValue;

    public MaskingCapabilities DescribeCapabilities() => new()
    {
        Method = Method,
        SupportedKinds = Enum.GetValues<ValueDomainKind>(),
        MinimumDomainSize = 1,
        IsInjective = true,
        UsesTweak = false
    };
}
