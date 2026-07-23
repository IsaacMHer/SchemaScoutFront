using System.Data.Common;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Sampling;
using Xunit;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

/// <summary>
/// Base de las fixtures de muestreo: arranca el contenedor, siembra un par padre/hija con una
/// relación de contención conocida (no exacta a propósito — se mide contra la fuente, no se
/// asume) y expone un <see cref="IColumnSampler"/> listo para usar. Si Docker no está disponible,
/// los tests se saltan en vez de fallar (mismo criterio que <c>IntrospectionFixture</c> de la Fase 1).
/// </summary>
public abstract class SamplingFixture : IAsyncLifetime
{
    public string? SkipReason { get; private set; }

    public IColumnSampler Sampler { get; private set; } = null!;

    protected abstract DatabaseEngine Engine { get; }

    protected abstract Task StartContainerAsync();

    protected abstract Task StopContainerAsync();

    /// <summary>Pública: los tests la usan para abrir su propia conexión de referencia (ground truth, sin muestrear).</summary>
    public abstract string ConnectionString { get; }

    protected abstract DbConnection CreateConnection(string connectionString);

    protected abstract IColumnSampler CreateSampler(string connectionString, ColumnSamplerOptions options);

    /// <summary>Sentencias del seed: un padre con N ids únicos y una hija con containment alto pero no total.</summary>
    protected abstract IReadOnlyList<string> SeedStatements { get; }

    public async Task InitializeAsync()
    {
        try
        {
            await StartContainerAsync();
            await SeedAsync();

            // Guardia baja a propósito (§9.2/§9.4 de docs/inference-engine.md): fuerza el camino
            // TABLESAMPLE/sondas por rango incluso sobre la tabla modesta del seed, en vez de caer
            // en la lectura directa de "tabla pequeña" — es justo el camino que estos tests miden.
            var options = ColumnSamplerOptions.Default with { TableSampleMinRowsGuard = 100 };
            Sampler = CreateSampler(ConnectionString, options);
        }
        catch (Exception ex)
        {
            SkipReason = $"No se pudo levantar el contenedor de {Engine}: {ex.Message}";
        }
    }

    public Task DisposeAsync() => SkipReason is null ? StopContainerAsync() : Task.CompletedTask;

    private async Task SeedAsync()
    {
        await using var connection = CreateConnection(ConnectionString);
        await connection.OpenAsync();

        foreach (var statement in SeedStatements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync();
        }
    }
}
