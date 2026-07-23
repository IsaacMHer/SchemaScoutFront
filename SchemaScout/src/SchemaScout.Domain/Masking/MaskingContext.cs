namespace SchemaScout.Domain.Masking;

/// <summary>
/// Contexto de enmascarado (§6.3). NO contiene material criptográfico: solo el
/// <see cref="KeyHandle"/> opaco, el tweak público del dominio de identidad, el descriptor del
/// dominio de valores de salida y el <c>scheme_version</c>. Es un <c>readonly record struct</c>
/// para pasarse por <c>in</c> sin alocar.
/// </summary>
public readonly record struct MaskingContext(
    KeyHandle Key,
    ReadOnlyMemory<byte> Tweak,
    ValueDomainDescriptor OutputDomain,
    int SchemeVersion);
