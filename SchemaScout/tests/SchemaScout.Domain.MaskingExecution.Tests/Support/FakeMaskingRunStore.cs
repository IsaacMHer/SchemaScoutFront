using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

internal sealed class FakeMaskingRunStore : IMaskingRunStore
{
    private readonly Dictionary<Guid, MaskingRun> _runs = [];
    private readonly Dictionary<(Guid RunId, string Schema, string Table), MaskingRunTableState> _tableStates = [];

    public List<MaskingRunTableStatus> TableCheckpointHistory { get; } = [];

    public Task SaveAsync(MaskingRun run, CancellationToken cancellationToken = default)
    {
        _runs[run.Id] = run;
        return Task.CompletedTask;
    }

    public Task<MaskingRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_runs.GetValueOrDefault(runId));

    public Task<IReadOnlyList<MaskingRun>> ListInterruptedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MaskingRun>>(_runs.Values.Where(r => r.Status == MaskingRunStatus.Running).ToList());

    public Task SaveTableStateAsync(MaskingRunTableState state, CancellationToken cancellationToken = default)
    {
        _tableStates[(state.RunId, state.Table.Schema, state.Table.Name)] = state;
        TableCheckpointHistory.Add(state.Status);
        return Task.CompletedTask;
    }

    public Task<MaskingRunTableState?> GetTableStateAsync(Guid runId, QualifiedTableName table, CancellationToken cancellationToken = default) =>
        Task.FromResult(_tableStates.GetValueOrDefault((runId, table.Schema, table.Name)));

    public Task<IReadOnlyList<MaskingRunTableState>> ListTableStatesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MaskingRunTableState>>(_tableStates.Values.Where(s => s.RunId == runId).ToList());

    public void Seed(MaskingRun run) => _runs[run.Id] = run;

    public void SeedTableState(MaskingRunTableState state) => _tableStates[(state.RunId, state.Table.Schema, state.Table.Name)] = state;
}
