using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using SchemaScout.Infrastructure.Masking;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.Infrastructure.Persistence.Migrations;
using Testcontainers.PostgreSql;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>
/// Levanta un PostgreSQL efímero, aplica <c>db/metadata-store.sql</c> vía
/// <see cref="DatabaseMigrator"/> y expone los repositorios listos para usar. Si Docker no está
/// disponible, no falla: registra el motivo y los tests se saltan (mismo patrón que
/// <c>IntrospectionFixture</c> en <c>SchemaScout.Infrastructure.Introspection.IntegrationTests</c>).
/// </summary>
public sealed class PersistenceFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private DirectoryInfo? _dataProtectionKeyRing;

    public string? SkipReason { get; private set; }

    public DataSourceRepository DataSources { get; private set; } = null!;
    public SnapshotRepository Snapshots { get; private set; } = null!;
    public InferenceRepository Inferences { get; private set; } = null!;
    public PolicyRepository Policies { get; private set; } = null!;
    public PostgresWrappedKeyStore KeyStore { get; private set; } = null!;
    public DataProtectionSecretStore SecretStore { get; private set; } = null!;
    public SnapshotReadModel SnapshotReads { get; private set; } = null!;
    public InferenceReadModel InferenceReads { get; private set; } = null!;
    public IMasterKeyProvider MasterKeyProvider { get; } = RawMasterKeyProvider.CreateRandom();

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("schemascout_metadata")
                .WithUsername("postgres")
                .WithPassword("test-secret")
                .Build();

            await _container.StartAsync();

            var connectionString = _container.GetConnectionString();
            DatabaseMigrator.Migrate(connectionString);

            var dataSource = NpgsqlDataSourceFactory.Create(connectionString);
            _dataProtectionKeyRing = Directory.CreateTempSubdirectory("schemascout-dp-");

            DataSources = new DataSourceRepository(dataSource);
            Snapshots = new SnapshotRepository(dataSource);
            Inferences = new InferenceRepository(dataSource);
            KeyStore = new PostgresWrappedKeyStore(dataSource);
            Policies = new PolicyRepository(dataSource, MasterKeyProvider);
            SnapshotReads = new SnapshotReadModel(dataSource);
            InferenceReads = new InferenceReadModel(dataSource);

            var dataProtectionProvider = DataProtectionProvider.Create(_dataProtectionKeyRing);
            SecretStore = new DataProtectionSecretStore(dataProtectionProvider, DataSources);
        }
        catch (Exception ex)
        {
            SkipReason = $"No se pudo levantar PostgreSQL para los tests de persistencia: {ex.Message}";
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_dataProtectionKeyRing is { Exists: true } dir)
        {
            dir.Delete(recursive: true);
        }

        (MasterKeyProvider as IDisposable)?.Dispose();
    }
}
