using Microsoft.Extensions.DependencyInjection;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.Masking.Providers.CompositeFormat;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Masking;

/// <summary>
/// Composición del subsistema de enmascaramiento (masking-engine.md) para el contenedor de DI del
/// host: los <see cref="IMaskingProvider"/> concretos (puros, sin dependencias de infraestructura),
/// el catálogo que los resuelve por método+dominio, el <see cref="CanonicalValueEncoder"/> y la
/// fábrica de <see cref="IKeyVault"/>. El llamador debe registrar por su cuenta
/// <see cref="IMasterKeyProvider"/> y <see cref="IWrappedKeyStore"/> antes de resolver
/// <see cref="IKeyVaultFactory"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSchemaScoutMasking(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IKeyVaultFactory, LocalKeyVaultFactory>();

        services.AddSingleton<IMaskingProvider, FpeNumericProvider>();
        services.AddSingleton<IMaskingProvider, FpeAlphanumericProvider>();
        services.AddSingleton<IMaskingProvider, DomainPermutationProvider>();
        services.AddSingleton<IMaskingProvider, DeterministicTokenProvider>();
        services.AddSingleton<IMaskingProvider, BoundedPerturbationProvider>();
        services.AddSingleton<IMaskingProvider, DateShiftProvider>();
        services.AddSingleton<IMaskingProvider, RedactProvider>();
        services.AddSingleton<IMaskingProvider, PassthroughProvider>();
        services.AddSingleton<IMaskingProvider, RfcMaskingProvider>();
        services.AddSingleton<IMaskingProvider, CurpMaskingProvider>();
        services.AddSingleton<IMaskingProvider, ClabeMaskingProvider>();
        // DictionarySubstitution no tiene proveedor todavía (pendiente: diccionarios curados de
        // nombres, ver memoria del proyecto) — MaskingProviderCatalog.Resolve lanza
        // FormatNotMaskableException con un mensaje claro si una regla lo necesita.

        services.AddSingleton<MaskingProviderCatalog>();
        services.AddSingleton<CanonicalValueEncoder>();

        return services;
    }
}
