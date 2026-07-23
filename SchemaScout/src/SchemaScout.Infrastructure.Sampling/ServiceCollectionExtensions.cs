using Microsoft.Extensions.DependencyInjection;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>Composición del adaptador de muestreo para el contenedor de DI del host.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra el <see cref="IColumnSamplerFactory"/> de producción. El llamador debe registrar
    /// <see cref="ISecretStore"/> y <see cref="IDataSourceRepository"/> por su cuenta (lo hace
    /// <c>AddSchemaScoutPersistence</c>) — mismo contrato que exige
    /// <c>AddSchemaScoutIntrospection</c> para <see cref="ISecretStore"/>.
    /// </summary>
    public static IServiceCollection AddSchemaScoutSampling(
        this IServiceCollection services, ColumnSamplerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(options ?? ColumnSamplerOptions.Default);
        services.AddSingleton<IColumnSamplerFactory, ColumnSamplerFactory>();

        return services;
    }
}
