using Xunit;

namespace SchemaScout.Domain.Orchestration.Tests;

public sealed class AnalysisJobStateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Happy_path_goes_through_both_phases_to_completion()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        Assert.Equal(AnalysisJobStatus.Queued, job.Status);
        Assert.Null(job.Phase);

        job.Start(T0.AddSeconds(1));
        Assert.Equal(AnalysisJobStatus.Running, job.Status);
        Assert.Equal(AnalysisJobPhase.Snapshot, job.Phase);

        job.ReportProgress(AnalysisJobPhase.Snapshot, 150, "sobra"); // se recorta a 100
        Assert.Equal(100, job.ProgressPercent);

        var snapshotId = Guid.NewGuid();
        job.CompleteSnapshotPhase(snapshotId);
        Assert.Equal(AnalysisJobPhase.Inference, job.Phase);
        Assert.Equal(snapshotId, job.SnapshotId);
        Assert.Equal(0, job.ProgressPercent);

        var runId = Guid.NewGuid();
        job.Complete(runId, T0.AddMinutes(20));
        Assert.Equal(AnalysisJobStatus.Completed, job.Status);
        Assert.Equal(runId, job.InferenceRunId);
        Assert.Equal(100, job.ProgressPercent);
        Assert.Equal(T0.AddMinutes(20), job.FinishedAt);
        Assert.Null(job.Phase); // terminal: ya no hay fase activa
        Assert.Null(job.ProgressMessage);
    }

    [Fact]
    public void Complete_clears_phase_and_stale_progress_message()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);
        job.CompleteSnapshotPhase(Guid.NewGuid());
        job.ReportProgress(AnalysisJobPhase.Inference, 95, "scoring");

        job.Complete(Guid.NewGuid(), T0.AddMinutes(20));

        // Dejar 'Inference'/'scoring' congelados junto a Completed describía un job a medio
        // correr que en realidad ya terminó.
        Assert.Null(job.Phase);
        Assert.Null(job.ProgressMessage);
        Assert.Equal(100, job.ProgressPercent);
    }

    [Fact]
    public void Fail_clears_the_progress_message_but_keeps_the_phase_it_died_in()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);
        job.ReportProgress(AnalysisJobPhase.Snapshot, 30, "leyendo catálogos");

        job.Fail("boom", FailureKind.Permanent, T0.AddMinutes(2));

        Assert.Equal(AnalysisJobPhase.Snapshot, job.Phase); // diagnóstico: en qué fase murió
        Assert.Null(job.ProgressMessage); // LastError es la fuente del motivo, no un mensaje congelado
        Assert.Equal("boom", job.LastError);
    }

    [Fact]
    public void Cancel_clears_the_progress_message_but_keeps_the_phase()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);
        job.CompleteSnapshotPhase(Guid.NewGuid());
        job.ReportProgress(AnalysisJobPhase.Inference, 40, "muestreando");

        job.Cancel(T0.AddMinutes(3));

        Assert.Equal(AnalysisJobPhase.Inference, job.Phase);
        Assert.Null(job.ProgressMessage);
    }

    [Fact]
    public void Complete_before_snapshot_phase_is_rejected()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);

        Assert.Throws<DomainConflictException>(() => job.Complete(Guid.NewGuid(), T0));
    }

    [Fact]
    public void Start_requires_queued()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);

        Assert.Throws<DomainConflictException>(() => job.Start(T0));
    }

    [Theory]
    [InlineData(AnalysisJobStatus.Completed)]
    [InlineData(AnalysisJobStatus.Failed)]
    [InlineData(AnalysisJobStatus.Cancelled)]
    public void Terminal_states_reject_further_transitions(AnalysisJobStatus terminal)
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);

        switch (terminal)
        {
            case AnalysisJobStatus.Completed:
                job.CompleteSnapshotPhase(Guid.NewGuid());
                job.Complete(Guid.NewGuid(), T0);
                break;
            case AnalysisJobStatus.Failed:
                job.Fail("boom", FailureKind.Permanent, T0);
                break;
            case AnalysisJobStatus.Cancelled:
                job.Cancel(T0);
                break;
        }

        Assert.Equal(terminal, job.Status);
        Assert.Throws<DomainConflictException>(() => job.Cancel(T0));
        Assert.Throws<DomainConflictException>(() => job.Fail("otro", FailureKind.Transient, T0));
        Assert.Throws<DomainConflictException>(() => job.RequestCancellation(T0));
    }

    [Fact]
    public void RequestCancellation_works_while_still_queued()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);

        job.RequestCancellation(T0.AddSeconds(1));

        Assert.True(job.CancellationRequested);
        Assert.Equal(T0.AddSeconds(1), job.CancellationRequestedAt);
        Assert.Equal(AnalysisJobStatus.Queued, job.Status); // la bandera no mueve el estado por sí sola
    }

    [Fact]
    public void RequeueAfterInterruption_preserves_phase_and_snapshot_so_the_next_run_does_not_redo_capture()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);
        var snapshotId = Guid.NewGuid();
        job.CompleteSnapshotPhase(snapshotId);
        job.ReportProgress(AnalysisJobPhase.Inference, 40, "muestreando");

        job.RequeueAfterInterruption(T0.AddMinutes(5), "reinicio del proceso");

        Assert.Equal(AnalysisJobStatus.Queued, job.Status);
        Assert.Equal(AnalysisJobPhase.Inference, job.Phase); // no vuelve a snapshot
        Assert.Equal(snapshotId, job.SnapshotId); // el resultado ya persistido no se pierde
        Assert.Null(job.StartedAt);

        job.Start(T0.AddMinutes(5).AddSeconds(1));
        Assert.Equal(AnalysisJobPhase.Inference, job.Phase); // Start() no la resetea si ya venía fijada
    }

    [Fact]
    public void RecordRetry_advances_attempt_and_sets_the_progress_message()
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), Guid.NewGuid(), FullAnalysisOptions.Default, T0);
        job.Start(T0);

        job.RecordRetry(2, "reintentando tras fallo de red");

        Assert.Equal(2, job.Attempt);
        Assert.Equal("reintentando tras fallo de red", job.ProgressMessage);
    }
}
