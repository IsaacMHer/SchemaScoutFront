using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

/// <summary>Solo implementa lo que <see cref="FullAnalysisOrchestrator"/> usa (<see cref="GetAsync"/>); el resto no se ejerce en estas pruebas.</summary>
internal sealed class FakeDataSourceRepository : IDataSourceRepository
{
    private readonly Dictionary<Guid, DataSource> _sources = [];

    public void Seed(DataSource source) => _sources[source.Id] = source;

    public Task<DataSource?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.GetValueOrDefault(id));

    public Task AddAsync(DataSource dataSource, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task SaveAsync(DataSource dataSource, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DataSource?> FindByNameAsync(string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<DataSource>> ListAsync(DataSourceStatus? status = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
