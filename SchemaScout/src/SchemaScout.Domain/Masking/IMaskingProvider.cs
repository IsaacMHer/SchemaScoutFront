namespace SchemaScout.Domain.Masking;

/// <summary>
/// Proveedor de enmascaramiento (§6.3 de architecture.md). Una implementación por método/tipo.
/// Contrato de determinismo: para la misma clave, el mismo tweak, el mismo <c>scheme_version</c>
/// y el mismo valor canónico, el resultado es SIEMPRE idéntico. Junto con la invariante de
/// <c>IdentityDomain</c>, esto preserva la integridad referencial (ADR-002).
///
/// Los proveedores son puros y thread-safe: se invocan desde múltiples hilos sobre un mismo
/// contexto sin estado mutable compartido (salvo cachés internas thread-safe de permutaciones,
/// materializadas una vez por dominio).
/// </summary>
public interface IMaskingProvider
{
    /// <summary>Método que implementa este proveedor.</summary>
    MaskingMethod Method { get; }

    /// <summary>
    /// Indica si el proveedor puede enmascarar valores del dominio dado. La validación ocurre al
    /// activar la política, no en mitad de un run (§3.1).
    /// </summary>
    bool Supports(ValueDomainDescriptor domain);

    /// <summary>
    /// Enmascara un valor en su representación canónica. NULL nunca llega aquí (se preserva aguas
    /// arriba). Puro y thread-safe.
    /// </summary>
    /// <param name="canonicalValue">Valor canónico, nunca null ni vacío.</param>
    /// <param name="context">Handle de clave opaco, tweak, dominio de salida y scheme_version.</param>
    /// <returns>Valor enmascarado, perteneciente al dominio de salida.</returns>
    /// <exception cref="FormatNotMaskableException">El valor no pertenece al dominio declarado.</exception>
    string Mask(string canonicalValue, in MaskingContext context);

    /// <summary>Capacidades del proveedor, para validar políticas en tiempo de diseño.</summary>
    MaskingCapabilities DescribeCapabilities();
}
