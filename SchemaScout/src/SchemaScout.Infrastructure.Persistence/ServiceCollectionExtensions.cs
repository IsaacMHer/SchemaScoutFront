using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Orchestration;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Masking;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Composición del adaptador de persistencia para el contenedor de DI del host.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra los cuatro repositorios (§6 arquitectura), <see cref="PostgresWrappedKeyStore"/> y
    /// <see cref="DataProtectionSecretStore"/> contra el metadata store PostgreSQL. El llamador
    /// debe registrar <see cref="IMasterKeyProvider"/> por su cuenta antes de resolver
    /// <see cref="IPolicyRepository"/> (§7.1: DPAPI en Windows u otro backend según el host — es
    /// una decisión de despliegue, no algo que esta librería deba fijar).
    /// </summary>
    public static IServiceCollection AddSchemaScoutPersistence(
        this IServiceCollection services, string metadataStoreConnectionString, DirectoryInfo dataProtectionKeyRing)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataStoreConnectionString);
        ArgumentNullException.ThrowIfNull(dataProtectionKeyRing);

        services.AddSingleton(_ => NpgsqlDataSourceFactory.Create(metadataStoreConnectionString));

        services.AddDataProtection()
            .SetApplicationName("SchemaScout")
            .PersistKeysToFileSystem(dataProtectionKeyRing);

        services.AddSingleton<IDataSourceRepository, DataSourceRepository>();
        services.AddSingleton<ISnapshotRepository, SnapshotRepository>();
        services.AddSingleton<IInferenceRepository, InferenceRepository>();
        services.AddSingleton<IWrappedKeyStore, PostgresWrappedKeyStore>();
        services.AddSingleton<IPolicyRepository, PolicyRepository>();
        // Registrado también por tipo concreto: WebApi necesita DataProtectionSecretStore.Protect
        // (cifra la credencial al registrar/rotar una fuente), que no es parte del puerto de
        // dominio ISecretStore — ese solo resuelve, nunca protege (protegerla es un detalle del
        // caso de uso de registro, no algo que el dominio necesite pedir).
        services.AddSingleton<DataProtectionSecretStore>();
        services.AddSingleton<ISecretStore>(sp => sp.GetRequiredService<DataProtectionSecretStore>());
        services.AddSingleton<IAnalysisJobRepository, AnalysisJobRepository>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IAuditLog, AuditLogRepository>();

        // ADR-014: destinos de masking y el estado ejecutable de un run (masking_run/masking_run_table).
        services.AddSingleton<IMaskedTargetRepository, MaskedTargetRepository>();
        services.AddSingleton<MaskedTargetSecretStore>();
        services.AddSingleton<IMaskedTargetSecretStore>(sp => sp.GetRequiredService<MaskedTargetSecretStore>());
        services.AddSingleton<IMaskingRunStore, MaskingRunStore>();

        // Read models CQRS-lite (§5 arquitectura): SQL directo contra el metadata store para los
        // casos de uso de exploración de la WebApi, nunca a través de los repositorios de arriba
        // (esos rehidratan agregados, reservados a comandos que mutan estado protegido).
        services.AddSingleton<SnapshotReadModel>();
        services.AddSingleton<InferenceReadModel>();
        services.AddSingleton<PolicyReadModel>();
        services.AddSingleton<AnalysisJobReadModel>();
        services.AddSingleton<MaskingRunReadModel>();

        return services;
    }
}
