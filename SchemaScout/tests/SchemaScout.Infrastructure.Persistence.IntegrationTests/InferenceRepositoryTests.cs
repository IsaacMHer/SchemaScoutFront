using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

public sealed class InferenceRepositoryTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task SaveAsync_and_GetAsync_round_trip_a_run_with_hypotheses()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();
        var hypothesis = BuildHypothesis();

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(10, 5, 20, 3, 3000, 1, 1));

        var runId = await fixture.Inferences.SaveAsync(snapshotId, run);
        var reloaded = await fixture.Inferences.GetAsync(runId);

        Assert.NotNull(reloaded);
        Assert.Equal(dataSourceId, reloaded!.SnapshotDataSourceId);
        var reloadedHypothesis = Assert.Single(reloaded.Hypotheses);
        Assert.Equal(hypothesis.Id, reloadedHypothesis.Id);
        Assert.Equal(HypothesisState.Proposed, reloadedHypothesis.State);
        Assert.Equal(hypothesis.ChildColumn, reloadedHypothesis.ChildColumn);
        Assert.Equal(hypothesis.ParentColumn, reloadedHypothesis.ParentColumn);
        Assert.Equal(hypothesis.Class, reloadedHypothesis.Class);
        Assert.Equal(hypothesis.VerificationPassed, reloadedHypothesis.VerificationPassed);
    }

    [SkippableFact]
    public async Task UpdateHypothesisStatusAsync_persists_the_human_review()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();
        var hypothesis = BuildHypothesis();

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(1, 1, 1, 1, 1, 1, 1));

        var runId = await fixture.Inferences.SaveAsync(snapshotId, run);

        await fixture.Inferences.UpdateHypothesisStatusAsync(
            hypothesis.Id, HypothesisState.Confirmed, "reviewer@example.com", "coincide con el catálogo real");

        var reloaded = await fixture.Inferences.GetAsync(runId);
        var reloadedHypothesis = Assert.Single(reloaded!.Hypotheses);

        Assert.Equal(HypothesisState.Confirmed, reloadedHypothesis.State);
        // La transición Proposed -> Confirmed no tiene retorno (§4.3): confirmarla de nuevo debe lanzar.
        Assert.Throws<InvalidOperationException>(reloadedHypothesis.Confirm);
    }

    private async Task<(Guid DataSourceId, Guid SnapshotId)> CaptureMinimalSnapshotAsync()
    {
        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"infer-src-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));

        var customers = new TableDef
        {
            Name = new QualifiedTableName("public", "customers"),
            Kind = TableKind.Table,
            Columns = [new ColumnDef
            {
                Name = "id",
                Ordinal = 1,
                Type = new TypeDescriptor
                {
                    CanonicalType = CanonicalDataType.Integer,
                    Native = new NativeTypeSpec { TypeName = "int4" },
                    Policy = MappingPolicy.Exact,
                    IsNullable = false
                }
            }]
        };

        var orders = new TableDef
        {
            Name = new QualifiedTableName("public", "orders"),
            Kind = TableKind.Table,
            Columns = [new ColumnDef
            {
                Name = "customer_id",
                Ordinal = 1,
                Type = new TypeDescriptor
                {
                    CanonicalType = CanonicalDataType.Integer,
                    Native = new NativeTypeSpec { TypeName = "int4" },
                    Policy = MappingPolicy.Exact,
                    IsNullable = false
                }
            }]
        };

        var snapshot = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [customers, orders], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);
        return (dataSourceId, snapshotId);
    }

    private static RelationshipHypothesis BuildHypothesis()
    {
        var breakdown = ScoreBreakdown.Build(-2.94, [new ScoreContribution(ScoreContribution.SignalContainment, 4.2, 1.0, "containment alto")]);

        var evidence = new EvidenceSet(
            new NameSimilarityEvidence(0.9, "cliente_id", "id", false, true, 0.8, "match de convención"),
            new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
            new CardinalityEvidence(950, 1000, 950, true, false, false, 1.2, "cardinalidad plausible"),
            new ValueOverlapEvidence(0.97, 0.95, 0.99, 0.6, 128, 0.02, 0.6, 4.2, 0.3, SampleProvenance.FullRead(950, 0.01), "containment alto"),
            null);

        return RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            evidence,
            breakdown,
            new Classification(HypothesisClass.Probable, null),
            verificationPassed: true);
    }
}
