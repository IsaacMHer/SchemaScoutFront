using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration.Tests.Support;

internal sealed class FakeSnapshotRepository : ISnapshotRepository
{
    private readonly Dictionary<Guid, SchemaSnapshot> _snapshots = [];

    public int SaveCallCount { get; private set; }

    public void Seed(Guid id, SchemaSnapshot snapshot) => _snapshots[id] = snapshot;

    public Task<Guid> SaveAsync(SchemaSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        SaveCallCount++;
        var id = Guid.NewGuid();
        _snapshots[id] = snapshot;
        return Task.FromResult(id);
    }

    public Task<SchemaSnapshot?> GetAsync(Guid snapshotId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_snapshots.GetValueOrDefault(snapshotId));

    public Task<Guid?> GetLatestIdAsync(Guid dataSourceId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeInferenceRepository : IInferenceRepository
{
    public int SaveCallCount { get; private set; }

    public Task<Guid> SaveAsync(Guid snapshotId, InferenceRun run, CancellationToken cancellationToken = default)
    {
        SaveCallCount++;
        return Task.FromResult(Guid.NewGuid());
    }

    public Task<InferenceRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UpdateHypothesisStatusAsync(
        Guid hypothesisId, HypothesisState newState, string reviewedBy, string? reviewNote = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
