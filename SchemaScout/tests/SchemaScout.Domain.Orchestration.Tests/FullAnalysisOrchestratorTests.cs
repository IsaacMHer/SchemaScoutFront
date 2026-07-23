using SchemaScout.Domain.Orchestration.Tests.Support;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.Orchestration.Tests;

public sealed class FullAnalysisOrchestratorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 7, 20, 12, 0, 0, TimeSpan.Zero);

    private sealed record Harness(
        FullAnalysisOrchestrator Orchestrator,
        FakeAnalysisJobRepository Jobs,
        FakeDataSourceRepository DataSources,
        FakeSchemaIntrospector Introspector,
        FakeSnapshotRepository Snapshots,
        FakeRelationshipInferenceEngine InferenceEngine,
        FakeInferenceRepository InferenceRuns,
        FakeAnalysisProgressPublisher Publisher,
        TestTimeProvider Clock,
        Domain.DataSources.DataSource DataSource);

    private static Harness CreateHarness()
    {
        var clock = new TestTimeProvider(T0);
        var dataSource = TestModels.RegisteredDataSource(Guid.NewGuid(), DatabaseEngine.PostgreSql, T0);

        var jobs = new FakeAnalysisJobRepository();
        var dataSources = new FakeDataSourceRepository();
        dataSources.Seed(dataSource);

        var introspector = new FakeSchemaIntrospector(dataSource.Engine);
        var resolver = new FakeSchemaIntrospectorResolver(introspector);
        var snapshots = new FakeSnapshotRepository();
        var inferenceEngine = new FakeRelationshipInferenceEngine();
        var inferenceRuns = new FakeInferenceRepository();
        var publisher = new FakeAnalysisProgressPublisher();
        var classifier = new TestFailureClassifier();

        var orchestrator = new FullAnalysisOrchestrator(
            jobs, dataSources, resolver, snapshots, inferenceEngine, inferenceRuns, publisher, classifier, clock);

        return new Harness(orchestrator, jobs, dataSources, introspector, snapshots, inferenceEngine, inferenceRuns, publisher, clock, dataSource);
    }

    private static AnalysisJob SubmitJob(Harness h, FullAnalysisOptions? options = null)
    {
        var job = AnalysisJob.Submit(Guid.NewGuid(), h.DataSource.Id, options ?? FullAnalysisOptions.Default, T0);
        h.Jobs.Seed(job);
        return job;
    }

    [Fact]
    public async Task Happy_path_captures_snapshot_then_infers_and_completes()
    {
        var h = CreateHarness();
        var job = SubmitJob(h);

        h.Introspector.EnqueueSuccess(TestModels.EmptySnapshot(h.DataSource.Id, T0));
        h.InferenceEngine.EnqueueSuccess(TestModels.EmptyRun(Guid.NewGuid(), h.DataSource.Id, T0, T0));

        await h.Orchestrator.RunAsync(job.Id);

        Assert.Equal(AnalysisJobStatus.Completed, job.Status);
        Assert.NotNull(job.SnapshotId);
        Assert.NotNull(job.InferenceRunId);
        Assert.Equal(1, h.Introspector.CallCount);
        Assert.Equal(1, h.InferenceEngine.CallCount);
        Assert.Equal(1, h.Snapshots.SaveCallCount);
        Assert.Equal(1, h.InferenceRuns.SaveCallCount);
        Assert.Contains(h.Publisher.Updates, u => u.Status == AnalysisJobStatus.Completed);
    }

    [Fact]
    public async Task Transient_failure_during_capture_is_retried_and_still_completes()
    {
        var h = CreateHarness();
        var job = SubmitJob(h, FullAnalysisOptions.Default with { Retry = TestModels.FastRetry() });

        h.Introspector.EnqueueFailure(new TransientTestException("conexión reiniciada por el servidor"));
        h.Introspector.EnqueueSuccess(TestModels.EmptySnapshot(h.DataSource.Id, T0));
        h.InferenceEngine.EnqueueSuccess(TestModels.EmptyRun(Guid.NewGuid(), h.DataSource.Id, T0, T0));

        await h.Orchestrator.RunAsync(job.Id);

        Assert.Equal(AnalysisJobStatus.Completed, job.Status);
        Assert.Equal(2, h.Introspector.CallCount);
        Assert.Contains(h.Publisher.Updates, u => u.Message != null && u.Message.Contains("Reintentando", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Permission_failure_fails_immediately_without_retrying_or_reaching_inference()
    {
        var h = CreateHarness();
        var job = SubmitJob(h, FullAnalysisOptions.Default with { Retry = TestModels.FastRetry() });

        h.Introspector.EnqueueFailure(new PermissionTestException("la credencial no tiene SELECT sobre information_schema"));

        await h.Orchestrator.RunAsync(job.Id);

        Assert.Equal(AnalysisJobStatus.Failed, job.Status);
        Assert.Equal(FailureKind.Permission, job.LastErrorKind);
        Assert.Equal(1, h.Introspector.CallCount); // nunca se reintenta un fallo de permisos
        Assert.Equal(0, h.InferenceEngine.CallCount); // ni siquiera llega a la segunda fase
        Assert.Equal(0, h.Snapshots.SaveCallCount);
    }

    [Fact]
    public async Task Cancellation_mid_capture_marks_the_job_cancelled_not_failed()
    {
        var h = CreateHarness();
        var job = SubmitJob(h);
        using var cts = new CancellationTokenSource();

        h.Introspector.Enqueue(ct =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("inalcanzable");
        });

        await h.Orchestrator.RunAsync(job.Id, cts.Token);

        Assert.Equal(AnalysisJobStatus.Cancelled, job.Status);
        Assert.Equal(0, h.InferenceEngine.CallCount);
        Assert.Contains(h.Publisher.Updates, u => u.Status == AnalysisJobStatus.Cancelled);
    }

    [Fact]
    public async Task Resuming_after_an_interruption_does_not_recapture_an_already_completed_snapshot()
    {
        var h = CreateHarness();

        // Simula un job que ya había terminado la fase de snapshot cuando el proceso murió.
        var job = AnalysisJob.Submit(Guid.NewGuid(), h.DataSource.Id, FullAnalysisOptions.Default, T0);
        job.Start(T0);
        var existingSnapshotId = Guid.NewGuid();
        job.CompleteSnapshotPhase(existingSnapshotId);
        job.RequeueAfterInterruption(T0.AddMinutes(1), "el proceso se reinició");
        h.Jobs.Seed(job);
        h.Snapshots.Seed(existingSnapshotId, TestModels.EmptySnapshot(h.DataSource.Id, T0));

        h.InferenceEngine.EnqueueSuccess(TestModels.EmptyRun(Guid.NewGuid(), h.DataSource.Id, T0, T0));

        await h.Orchestrator.RunAsync(job.Id);

        Assert.Equal(AnalysisJobStatus.Completed, job.Status);
        Assert.Equal(existingSnapshotId, job.SnapshotId);
        Assert.Equal(0, h.Introspector.CallCount); // no se recaptura
        Assert.Equal(0, h.Snapshots.SaveCallCount); // solo se leyó, no se volvió a guardar
        Assert.Equal(1, h.InferenceEngine.CallCount);
    }

    [Fact]
    public async Task A_job_that_was_cancelled_while_still_queued_never_starts_any_work()
    {
        var h = CreateHarness();
        var job = SubmitJob(h);
        job.RequestCancellation(T0);
        h.Jobs.Seed(job);

        await h.Orchestrator.RunAsync(job.Id);

        Assert.Equal(AnalysisJobStatus.Cancelled, job.Status);
        Assert.Equal(0, h.Introspector.CallCount);
        Assert.Equal(0, h.InferenceEngine.CallCount);
    }
}
