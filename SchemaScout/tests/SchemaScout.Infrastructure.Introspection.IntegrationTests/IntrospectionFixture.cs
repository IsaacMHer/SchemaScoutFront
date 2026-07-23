using System.Data.Common;
using Dapper;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Introspection;
using Xunit;

namespace SchemaScout.Infrastructure.Introspection.IntegrationTests;

/// <summary>
/// Base de las fixtures: arranca el contenedor, aplica el seed y expone dos introspectores
/// —uno con credencial de solo lectura y otro con la administrativa— para poder verificar
/// tanto la captura como el rechazo del probe ante permisos de escritura (ADR-006).
/// Si Docker no está disponible, la fixture no falla: registra el motivo y los tests se saltan.
/// </summary>
public abstract class IntrospectionFixture : IAsyncLifetime
{
    private readonly Guid _readOnlyId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();

    public string? SkipReason { get; private set; }

    public ISchemaIntrospector Introspector { get; private set; } = null!;
    public ISchemaIntrospector AdminIntrospector { get; private set; } = null!;
    public DataSourceRef ReadOnlySource => new(_readOnlyId, Engine);
    public DataSourceRef AdminSource => new(_adminId, Engine);

    protected abstract DatabaseEngine Engine { get; }
    protected abstract ITypeMapper TypeMapper { get; }

    protected abstract Task StartContainerAsync();
    protected abstract Task StopContainerAsync();
    protected abstract string AdminConnectionString { get; }
    protected abstract string ReadOnlyConnectionString { get; }
    protected abstract DbConnection CreateConnection(string connectionString);

    /// <summary>Sentencias del seed, ejecutadas una a una con la credencial administrativa.</summary>
    protected abstract IReadOnlyList<string> SeedStatements { get; }

    protected abstract ISchemaIntrospector CreateIntrospector(ISecretStore secretStore);

    public async Task InitializeAsync()
    {
        try
        {
            await StartContainerAsync();
            await SeedAsync();

            var secrets = new StaticSecretStore()
                .Register(ReadOnlySource, ReadOnlyConnectionString)
                .Register(AdminSource, AdminConnectionString);

            Introspector = CreateIntrospector(secrets);
            AdminIntrospector = CreateIntrospector(secrets);
        }
        catch (Exception ex)
        {
            SkipReason = $"No se pudo levantar el contenedor de {Engine}: {ex.Message}";
        }
    }

    public Task DisposeAsync() => SkipReason is null ? StopContainerAsync() : Task.CompletedTask;

    private async Task SeedAsync()
    {
        await using var connection = CreateConnection(AdminConnectionString);
        await connection.OpenAsync();

        foreach (var statement in SeedStatements)
        {
            await connection.ExecuteAsync(statement);
        }
    }
}
