using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

public sealed class MaskingRunStateTests
{
    private static MaskingRun NewRun(DateTimeOffset now) => MaskingRun.Submit(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MaskedSinkKind.DirectUpdate,
        new Dictionary<Guid, int>(), new Dictionary<Guid, int>(), new Dictionary<string, string>(), now);

    [Fact]
    public void Submit_starts_in_queued_with_no_rows_processed()
    {
        var run = NewRun(DateTimeOffset.UtcNow);

        Assert.Equal(MaskingRunStatus.Queued, run.Status);
        Assert.Equal(0, run.RowsProcessed);
        Assert.Null(run.StartedAt);
    }

    [Fact]
    public void Start_transitions_queued_to_running_and_fixes_started_at()
    {
        var now = DateTimeOffset.UtcNow;
        var run = NewRun(now);

        run.Start(now);

        Assert.Equal(MaskingRunStatus.Running, run.Status);
        Assert.Equal(now, run.StartedAt);
    }

    [Fact]
    public void Start_throws_when_the_run_is_not_queued()
    {
        var run = NewRun(DateTimeOffset.UtcNow);
        run.Start(DateTimeOffset.UtcNow);

        Assert.Throws<DomainConflictException>(() => run.Start(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Cancel_is_terminal_and_resume_does_not_apply_to_it()
    {
        var run = NewRun(DateTimeOffset.UtcNow);
        run.Start(DateTimeOffset.UtcNow);

        run.Cancel(DateTimeOffset.UtcNow);

        Assert.Equal(MaskingRunStatus.Cancelled, run.Status);
        Assert.Throws<DomainConflictException>(() => run.Resume(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Resume_moves_a_failed_run_back_to_queued_and_clears_the_error()
    {
        var run = NewRun(DateTimeOffset.UtcNow);
        run.Start(DateTimeOffset.UtcNow);
        run.Fail("boom", DateTimeOffset.UtcNow);

        run.Resume(DateTimeOffset.UtcNow);

        Assert.Equal(MaskingRunStatus.Queued, run.Status);
        Assert.Null(run.ErrorDetail);
        Assert.Null(run.FinishedAt);
    }

    [Fact]
    public void Resume_throws_when_the_run_is_not_failed()
    {
        var run = NewRun(DateTimeOffset.UtcNow);

        Assert.Throws<DomainConflictException>(() => run.Resume(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TableState_checkpoint_accumulates_rows_and_invalid_values_across_batches()
    {
        var state = MaskingRunTableState.CreatePending(Guid.NewGuid(), new QualifiedTableName("public", "customer"), ["id"]);
        state.Start(DateTimeOffset.UtcNow);

        state.Checkpoint(new RowKey([100]), rowsInBatch: 50, invalidInBatch: 2);
        state.Checkpoint(new RowKey([200]), rowsInBatch: 30, invalidInBatch: 1);

        Assert.Equal(80, state.RowsProcessed);
        Assert.Equal(3, state.InvalidValues);
        // RowKey.Values es IReadOnlyList<object?>: List<T> no tiene igualdad estructural, así que se
        // compara por contenido en vez de con Assert.Equal(RowKey, RowKey).
        Assert.Equal([200], state.LastKey!.Values);
        Assert.Equal(MaskingRunTableStatus.Running, state.Status);
    }

    [Fact]
    public void TableState_cannot_checkpoint_before_starting()
    {
        var state = MaskingRunTableState.CreatePending(Guid.NewGuid(), new QualifiedTableName("public", "customer"), ["id"]);

        Assert.Throws<DomainConflictException>(() => state.Checkpoint(new RowKey([1]), 1, 0));
    }

    [Fact]
    public void TableState_complete_marks_done_and_a_second_start_throws()
    {
        var state = MaskingRunTableState.CreatePending(Guid.NewGuid(), new QualifiedTableName("public", "customer"), ["id"]);
        state.Start(DateTimeOffset.UtcNow);
        state.Complete(DateTimeOffset.UtcNow);

        Assert.Equal(MaskingRunTableStatus.Done, state.Status);
        Assert.Throws<DomainConflictException>(() => state.Start(DateTimeOffset.UtcNow));
    }
}
