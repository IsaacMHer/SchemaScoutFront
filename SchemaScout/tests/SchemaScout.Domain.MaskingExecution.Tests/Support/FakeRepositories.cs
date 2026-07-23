using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

internal sealed class FakePolicyRepository(MaskingPolicy policy) : IPolicyRepository
{
    public Task<Guid> AddAsync(MaskingPolicy p, CancellationToken cancellationToken = default) => Task.FromResult(p.Id);

    public Task SaveAsync(MaskingPolicy p, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<MaskingPolicy?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(id == policy.Id ? policy : null);

    public Task<MaskingPolicy?> FindActiveAsync(Guid dataSourceId, string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<MaskingPolicy?>(null);
}

internal sealed class FakeSnapshotRepository(SchemaSnapshot snapshot, Guid snapshotId) : ISnapshotRepository
{
    public Task<Guid> SaveAsync(SchemaSnapshot s, CancellationToken cancellationToken = default) => Task.FromResult(snapshotId);

    public Task<SchemaSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(id == snapshotId ? snapshot : null);

    public Task<Guid?> GetLatestIdAsync(Guid dataSourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult<Guid?>(snapshotId);
}

internal sealed class FakeDataSourceRepository(DataSource source) : IDataSourceRepository
{
    public Task AddAsync(DataSource s, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SaveAsync(DataSource s, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<DataSource?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(id == source.Id ? source : null);

    public Task<DataSource?> FindByNameAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<DataSource?>(null);

    public Task<IReadOnlyList<DataSource>> ListAsync(DataSourceStatus? status = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DataSource>>([source]);
}

internal sealed class FakeMaskedTargetRepository(MaskedTarget target) : IMaskedTargetRepository
{
    public Task AddAsync(MaskedTarget t, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SaveAsync(MaskedTarget t, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<MaskedTarget?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(id == target.Id ? target : null);

    public Task<IReadOnlyList<MaskedTarget>> ListAsync(MaskedTargetStatus? status = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MaskedTarget>>([target]);
}
