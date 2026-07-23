using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking;

/// <summary>
/// Entidad hija del agregado <see cref="MaskingPolicy"/> (§4.4 arquitectura). Todas las columnas
/// que comparten un dominio de identidad comparten método, formato, referencia de clave,
/// <c>scheme_version</c> y reglas de canonicalización: esta invariante ES la garantía de
/// integridad referencial del masking (ADR-002).
/// </summary>
public sealed class IdentityDomain
{
    /// <summary>
    /// Métodos válidos para un dominio de identidad (mirror de la CHECK de <c>identity_domain.method</c>).
    /// Los demás miembros de <see cref="MaskingMethod"/> son standalone por naturaleza: Passthrough
    /// no necesita dominio; DictionarySubstitution no es inyectiva (§2.4 diseño de masking) y por
    /// tanto no preserva la identidad compartida que este agregado garantiza; BoundedPerturbation,
    /// DateShift y CompositeFormat aplican a una columna concreta, no a un dominio compartido.
    /// </summary>
    private static readonly HashSet<MaskingMethod> AllowedMethods =
    [
        MaskingMethod.FpeNumeric,
        MaskingMethod.FpeAlphanumeric,
        MaskingMethod.DomainPermutation,
        MaskingMethod.DeterministicToken,
        MaskingMethod.Redact
    ];

    public IdentityDomain(
        Guid id,
        string name,
        MaskingMethod method,
        ValueDomainDescriptor format,
        CanonicalizationRules canonicalization,
        int schemeVersion = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(canonicalization);

        if (!AllowedMethods.Contains(method))
        {
            throw new ArgumentOutOfRangeException(
                nameof(method), method, $"'{method}' no es un método válido para un dominio de identidad compartido.");
        }

        Id = id;
        Name = name;
        Method = method;
        Format = format;
        Canonicalization = canonicalization;
        SchemeVersion = schemeVersion;
    }

    public Guid Id { get; }
    public string Name { get; }
    public MaskingMethod Method { get; }
    public ValueDomainDescriptor Format { get; }
    public CanonicalizationRules Canonicalization { get; }

    /// <summary>Versión del contrato de determinismo (algoritmo + canonicalización + tweak, §4.4). Rotar la clave es emitir una versión nueva.</summary>
    public int SchemeVersion { get; }

    /// <summary>Referencia para resolver la clave vía <see cref="IKeyVault"/> (ADR-002, ADR-008).</summary>
    public KeyReference KeyReference => new(Id, SchemeVersion);
}
