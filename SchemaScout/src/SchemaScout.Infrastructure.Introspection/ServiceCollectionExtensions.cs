using Microsoft.Extensions.DependencyInjection;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.TypeMapping;

namespace SchemaScout.Infrastructure.Introspection;

/// <summary>Composición del adaptador de introspección para el contenedor de DI del host.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra un <see cref="ISchemaIntrospector"/> por motor (cada uno con SU <c>ITypeMapper</c>
    /// concreto — no hay un único <c>ITypeMapper</c> ambiguo compartido) y el
    /// <see cref="ISchemaIntrospectorResolver"/> que los indexa por motor. El llamador debe
    /// registrar <see cref="ISecretStore"/> por su cuenta (lo hace <c>AddSchemaScoutPersistence</c>).
    /// </summary>
    public static IServiceCollection AddSchemaScoutIntrospection(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<MySqlTypeMapper>();
        services.AddSingleton<PostgreSqlTypeMapper>();
        services.AddSingleton<SqlServerTypeMapper>();

        services.AddSingleton<ISchemaIntrospector>(sp =>
            new MySqlSchemaIntrospector(sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<MySqlTypeMapper>()));
        services.AddSingleton<ISchemaIntrospector>(sp =>
            new PostgreSqlSchemaIntrospector(sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<PostgreSqlTypeMapper>()));
        services.AddSingleton<ISchemaIntrospector>(sp =>
            new SqlServerSchemaIntrospector(sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<SqlServerTypeMapper>()));

        services.AddSingleton<ISchemaIntrospectorResolver, SchemaIntrospectorResolver>();

        return services;
    }
}
