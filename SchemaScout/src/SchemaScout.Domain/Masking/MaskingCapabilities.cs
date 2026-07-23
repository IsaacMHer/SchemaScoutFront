namespace SchemaScout.Domain.Masking;

/// <summary>
/// Capacidades declaradas de un proveedor, para validar políticas en tiempo de diseño
/// (§6.3): qué método implementa, qué familias de dominio soporta, el piso de tamaño de
/// dominio y si preserva inyectividad (integridad referencial exacta) o no.
/// </summary>
public sealed record MaskingCapabilities
{
    public required MaskingMethod Method { get; init; }

    /// <summary>Familias de <see cref="ValueDomainKind"/> que el proveedor sabe enmascarar.</summary>
    public required IReadOnlyList<ValueDomainKind> SupportedKinds { get; init; }

    /// <summary>
    /// Tamaño mínimo de dominio exigido. FF1 exige 10⁶ (SP 800-38G, §3.1); DomainPermutation
    /// no tiene piso; el resto no aplica (1 = sin restricción).
    /// </summary>
    public long MinimumDomainSize { get; init; } = 1;

    /// <summary>
    /// El método es inyectivo sobre el dominio observado: mismos valores distintos ⇒ salidas
    /// distintas (salvo colisión criptográfica). FPE/DomainPermutation/Token: sí; diccionario: no (§2.5).
    /// </summary>
    public required bool IsInjective { get; init; }

    /// <summary>Usa el tweak del dominio de identidad para separar contextos (§3.5).</summary>
    public bool UsesTweak { get; init; } = true;
}
