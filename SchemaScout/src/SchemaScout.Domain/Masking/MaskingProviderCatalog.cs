namespace SchemaScout.Domain.Masking;

/// <summary>
/// Resuelve el <see cref="IMaskingProvider"/> que implementa un <see cref="MaskingMethod"/> para un
/// dominio de valores concreto (§6.3 arquitectura). Varios proveedores pueden declarar el mismo
/// <see cref="IMaskingProvider.Method"/> (las tres variantes de <c>CompositeFormat</c> — RFC, CURP,
/// CLABE — comparten método y se distinguen por <see cref="IMaskingProvider.Supports"/> sobre
/// <c>CompositeFormatId</c>): por eso la resolución es una búsqueda, no un diccionario 1:1.
/// </summary>
public sealed class MaskingProviderCatalog
{
    private readonly IReadOnlyList<IMaskingProvider> _providers;

    public MaskingProviderCatalog(IEnumerable<IMaskingProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToList();
    }

    /// <exception cref="FormatNotMaskableException">Ningún proveedor registrado implementa el método para ese dominio.</exception>
    public IMaskingProvider Resolve(MaskingMethod method, ValueDomainDescriptor domain) =>
        TryResolve(method, domain) ?? throw new FormatNotMaskableException(
            $"Ningún IMaskingProvider registrado implementa '{method}' para el dominio '{domain.Kind}'.");

    public IMaskingProvider? TryResolve(MaskingMethod method, ValueDomainDescriptor domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        return _providers.FirstOrDefault(p => p.Method == method && p.Supports(domain));
    }
}
