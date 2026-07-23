using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Fábrica de producción de <see cref="IColumnSampler"/> (docs/inference-engine.md §9.5): resuelve
/// motor y credencial reutilizando el mismo patrón que la Fase 1 (<c>IDataSourceRepository</c> +
/// <c>ISecretStore</c>, igual que <c>FullAnalysisOrchestrator</c>) y despacha al dialecto correcto.
/// </summary>
public sealed class ColumnSamplerFactory(
    ISecretStore secretStore,
    IDataSourceRepository dataSources,
    ColumnSamplerOptions? options = null) : IColumnSamplerFactory
{
    private readonly ColumnSamplerOptions _options = options ?? ColumnSamplerOptions.Default;

    public IColumnSampler Create(SchemaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new LazyResolvingColumnSampler(snapshot.DataSourceId, secretStore, dataSources, _options);
    }
}

/// <summary>
/// <see cref="IColumnSamplerFactory.Create"/> es síncrono (§9.5): la resolución de motor y
/// credencial requiere I/O, así que se aplaza a la primera llamada real de
/// <see cref="SampleAsync"/> y se memoiza para el resto del run (un <c>InferencePipeline</c>
/// crea el sampler una sola vez por <c>InferAsync</c>/<c>ReevaluateAsync</c> y lo reutiliza en todas
/// las llamadas de esa ejecución).
/// </summary>
internal sealed class LazyResolvingColumnSampler(
    Guid dataSourceId,
    ISecretStore secretStore,
    IDataSourceRepository dataSources,
    ColumnSamplerOptions options) : IColumnSampler
{
    private readonly Lazy<Task<IColumnSampler>> _inner = new(
        () => ResolveAsync(dataSourceId, secretStore, dataSources, options),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public async Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken cancellationToken = default)
    {
        var sampler = await _inner.Value.ConfigureAwait(false);
        return await sampler.SampleAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IColumnSampler> ResolveAsync(
        Guid dataSourceId, ISecretStore secretStore, IDataSourceRepository dataSources, ColumnSamplerOptions options)
    {
        var dataSource = await dataSources.GetAsync(dataSourceId).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"La fuente {dataSourceId} no existe: no se puede muestrear.");

        var resolved = await secretStore.ResolveAsync(new DataSourceRef(dataSource.Id, dataSource.Engine)).ConfigureAwait(false);

        return resolved.Engine switch
        {
            DatabaseEngine.PostgreSql => new PostgreSqlColumnSampler(resolved.ConnectionString, options),
            DatabaseEngine.SqlServer => new SqlServerColumnSampler(resolved.ConnectionString, options),
            DatabaseEngine.MySql => new MySqlColumnSampler(resolved.ConnectionString, options),
            _ => throw new NotSupportedException($"No hay IColumnSampler para el motor '{resolved.Engine}'.")
        };
    }
}
