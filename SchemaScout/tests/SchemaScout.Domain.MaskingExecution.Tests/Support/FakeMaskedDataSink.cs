using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.MaskingExecution.Tests.Support;

internal sealed class FakeMaskedDataSink : IMaskedDataSink
{
    public MaskedSinkKind Kind => MaskedSinkKind.DirectUpdate;

    public List<PreflightIssue> IssuesToReturn { get; } = [];
    public bool IsViable { get; set; } = true;
    public Dictionary<QualifiedTableName, List<MaskedRow>> WrittenRows { get; } = [];
    public List<QualifiedTableName> OpenedTables { get; } = [];
    public List<QualifiedTableName> ClosedTables { get; } = [];
    public bool Completed { get; private set; }
    public int WriteBatchCallCount { get; private set; }
    public SinkRunContext? LastContext { get; private set; }

    /// <summary>Gancho para simular una caída del proceso justo después de comprometer un lote (antes del checkpoint).</summary>
    public Func<TableWritePlan, IReadOnlyList<MaskedRow>, Task>? OnWriteBatch { get; set; }

    public Task<SinkPreflightReport> PreflightAsync(SinkRunContext context, CancellationToken cancellationToken = default)
    {
        LastContext = context;
        return Task.FromResult(new SinkPreflightReport(IsViable, IssuesToReturn));
    }

    public Task OpenTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default)
    {
        OpenedTables.Add(plan.Table);
        return Task.CompletedTask;
    }

    public async Task WriteBatchAsync(TableWritePlan plan, IReadOnlyList<MaskedRow> rows, CancellationToken cancellationToken = default)
    {
        WriteBatchCallCount++;

        if (OnWriteBatch is not null)
        {
            await OnWriteBatch(plan, rows).ConfigureAwait(false);
        }

        if (!WrittenRows.TryGetValue(plan.Table, out var list))
        {
            list = [];
            WrittenRows[plan.Table] = list;
        }

        list.AddRange(rows);
    }

    public Task<TableWriteResult> CloseTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default)
    {
        ClosedTables.Add(plan.Table);
        return Task.FromResult(new TableWriteResult(WrittenRows.GetValueOrDefault(plan.Table)?.Count ?? 0, Checksum: null));
    }

    public Task CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken = default)
    {
        Completed = true;
        return Task.CompletedTask;
    }
}

internal sealed class FakeTableDataReaderFactory(ITableDataReader reader) : ITableDataReaderFactory
{
    public Task<ITableDataReader> CreateAsync(DataSourceRef source, CancellationToken cancellationToken = default) =>
        Task.FromResult(reader);
}

internal sealed class FakeMaskedDataSinkFactory(IMaskedDataSink sink) : IMaskedDataSinkFactory
{
    public Task<IMaskedDataSink> CreateAsync(
        MaskedSinkKind kind, MaskedTargetRef target, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default) =>
        Task.FromResult(sink);
}
