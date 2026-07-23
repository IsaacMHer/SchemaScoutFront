using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.MaskingExecution.Tests.Support;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Orchestration;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.MaskingExecution.Tests;

/// <summary>Pipeline completo con fakes en memoria (ADR-014): reader → canonicalizar → enmascarar → sink, con checkpoint y reanudación.</summary>
public sealed class MaskingRunEngineTests
{
    private static readonly MaskingProviderCatalog Providers = new(
    [
        new RedactProvider(),
        new PassthroughProvider(),
        new DeterministicTokenProvider()
    ]);

    private sealed record Harness(
        MaskingRunEngine Engine, FakeMaskingRunStore Store, FakeMaskedDataSink Sink, FakeTableDataReader Reader,
        FakeMaskingRunProgressPublisher Publisher, MaskingRun Run, TestTimeProvider Clock);

    private static Harness BuildHarness(int batchSize = 5_000)
    {
        var table = TestFixtures.Table(
            "public", "customer",
            [
                TestFixtures.Column("id", 1, TestFixtures.IntegerType(nullable: false)),
                TestFixtures.Column("email", 2, TestFixtures.TextType())
            ],
            primaryKey: TestFixtures.PrimaryKey("id"));

        var snapshot = TestFixtures.Snapshot([table]);
        var (policy, domain) = TestFixtures.ActivePolicyWithDomain(
            snapshot.DataSourceId, "public", "customer", "email", MaskingMethod.DeterministicToken,
            new ValueDomainDescriptor { Kind = ValueDomainKind.FreeText });

        var dataSource = DataSource.Register(
            snapshot.DataSourceId, "src", DatabaseEngine.PostgreSql, new ConnectionDescriptor("h", 5432, "db"),
            new SecretReference("secret"), DateTimeOffset.UtcNow);

        var target = MaskedTarget.Register(
            Guid.NewGuid(), "dst", DatabaseEngine.PostgreSql, new ConnectionDescriptor("h2", 5432, "db2"),
            new SecretReference("secret"), DateTimeOffset.UtcNow);

        var reader = new FakeTableDataReader();
        reader.Seed(table.Name,
        [
            new() { ["id"] = 1, ["email"] = "a@example.com" },
            new() { ["id"] = 2, ["email"] = "b@example.com" },
            new() { ["id"] = 3, ["email"] = "c@example.com" },
            new() { ["id"] = 4, ["email"] = "d@example.com" }
        ]);

        var sink = new FakeMaskedDataSink();
        var store = new FakeMaskingRunStore();
        var publisher = new FakeMaskingRunProgressPublisher();
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);

        var run = MaskingRun.Submit(
            Guid.NewGuid(), policy.Id, snapshot.DataSourceId, target.Id, MaskedSinkKind.DirectUpdate,
            new Dictionary<Guid, int> { [domain.Id] = domain.SchemeVersion },
            new Dictionary<Guid, int> { [domain.Id] = domain.KeyReference.KeyVersion },
            new Dictionary<string, string>(), clock.GetUtcNow());
        store.Seed(run);

        var engine = new MaskingRunEngine(
            store,
            new FakePolicyRepository(policy),
            new FakeSnapshotRepository(snapshot, snapshot.DataSourceId),
            new FakeDataSourceRepository(dataSource),
            new FakeMaskedTargetRepository(target),
            new FakeTableDataReaderFactory(reader),
            new FakeMaskedDataSinkFactory(sink),
            new FakeKeyVaultFactory(),
            Providers,
            new CanonicalValueEncoder(),
            publisher,
            new HeuristicFailureClassifier(),
            clock,
            new MaskingRunEngineOptions { BatchSize = batchSize, MaxDegreeOfParallelism = 1 });

        return new Harness(engine, store, sink, reader, publisher, run, clock);
    }

    [Fact]
    public async Task RunAsync_masks_every_row_and_completes_the_run()
    {
        var h = BuildHarness();

        await h.Engine.RunAsync(h.Run.Id);

        var completed = await h.Store.GetAsync(h.Run.Id);
        Assert.Equal(MaskingRunStatus.Completed, completed!.Status);
        Assert.Equal(4, completed.RowsProcessed);
        Assert.True(h.Sink.Completed);

        var written = h.Sink.WrittenRows.Single().Value;
        Assert.Equal(4, written.Count);
        // Determinismo: el mismo email produce siempre el mismo token.
        var maskedEmails = written.Select(r => r.Values[0]).Cast<string>().ToList();
        Assert.Equal(maskedEmails.Count, maskedEmails.Distinct().Count());
        Assert.DoesNotContain(written, r => r.Values[0]!.Equals("a@example.com"));
    }

    [Fact]
    public async Task RunAsync_checkpoints_after_each_batch_commit_and_resumes_from_the_last_key_after_a_crash()
    {
        var h = BuildHarness(batchSize: 2);

        var batchesWritten = 0;
        h.Sink.OnWriteBatch = (_, _) =>
        {
            batchesWritten++;
            if (batchesWritten == 2)
            {
                // Simula que el segundo lote nunca llega a comprometerse (caída de proceso/red
                // durante el WriteBatchAsync): el primer lote ya quedó checkpointeado y no debe perderse.
                throw new InvalidOperationException("simulated failure while writing the second batch");
            }

            return Task.CompletedTask;
        };

        await h.Engine.RunAsync(h.Run.Id);

        var failed = await h.Store.GetAsync(h.Run.Id);
        Assert.Equal(MaskingRunStatus.Failed, failed!.Status);

        var tableState = (await h.Store.ListTableStatesAsync(h.Run.Id)).Single();
        Assert.Equal(2, tableState.RowsProcessed); // el primer lote SÍ quedó comprometido y checkpointeado
        Assert.Equal(2, h.Sink.WrittenRows.Single().Value.Count);

        // Reanudación: un segundo run del motor sobre el mismo run (failed → queued vía Resume()).
        failed.Resume(h.Clock.GetUtcNow());
        await h.Store.SaveAsync(failed);
        h.Sink.OnWriteBatch = null;

        await h.Engine.RunAsync(h.Run.Id);

        var completed = await h.Store.GetAsync(h.Run.Id);
        Assert.Equal(MaskingRunStatus.Completed, completed!.Status);
        // Las 4 filas terminan escritas; las 2 primeras no se reescriben dos veces de más.
        Assert.Equal(4, h.Sink.WrittenRows.Single().Value.Count);
    }

    [Fact]
    public async Task RunAsync_cancels_immediately_when_cancellation_was_already_requested()
    {
        var h = BuildHarness();
        h.Run.RequestCancellation(h.Clock.GetUtcNow());
        await h.Store.SaveAsync(h.Run);

        await h.Engine.RunAsync(h.Run.Id);

        var cancelled = await h.Store.GetAsync(h.Run.Id);
        Assert.Equal(MaskingRunStatus.Cancelled, cancelled!.Status);
        Assert.Empty(h.Sink.WrittenRows);
    }

    [Fact]
    public async Task RunAsync_skips_tables_already_done_when_re_invoked()
    {
        var h = BuildHarness();
        await h.Engine.RunAsync(h.Run.Id);
        var firstRunWriteCount = h.Sink.WriteBatchCallCount;

        // Re-invocar un run ya Completed no debe reprocesar nada (entrega duplicada de la cola).
        await h.Engine.RunAsync(h.Run.Id);

        Assert.Equal(firstRunWriteCount, h.Sink.WriteBatchCallCount);
    }
}
