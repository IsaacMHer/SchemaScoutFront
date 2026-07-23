using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>
/// Cubre <see cref="InferenceReadModel.GetEvidenceAsync"/>: el panel de revisión del visualizador
/// necesita el desglose completo por señal (LLR, peso, rationale) tal como el pipeline lo persistió
/// en <c>relationship_hypothesis.evidence</c> — esta proyección solo deserializa, nunca recalcula.
/// </summary>
public sealed class InferenceReadModelTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task GetEvidenceAsync_returns_the_full_per_signal_breakdown()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();

        var breakdown = ScoreBreakdown.Build(-2.94, [
            new ScoreContribution(ScoreContribution.SignalContainment, 4.2, 1.0, "containment alto"),
            new ScoreContribution(ScoreContribution.SignalName, 0.8, 1.0, "convención cve_ / id_")
        ]);

        var values = new ValueOverlapEvidence(
            0.97, 0.95, 0.99, 0.6, 128, 0.02, 0.6, 4.2, 0.3, SampleProvenance.FullRead(950, 0.01), "containment alto");

        var hypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.9, "cliente_id", "id", false, true, 0.8, "match de convención"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
                new CardinalityEvidence(950, 1000, 950, true, false, false, 1.2, "cardinalidad plausible"),
                values,
                null),
            breakdown,
            new Classification(HypothesisClass.Confirmada, null),
            verificationPassed: true);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(2, 1, 2, 1, 950, 1, 1));
        await fixture.Inferences.SaveAsync(snapshotId, run);

        var evidence = await fixture.InferenceReads.GetEvidenceAsync(hypothesis.Id);

        Assert.NotNull(evidence);
        Assert.Equal("orders", evidence!.ChildTable);
        Assert.Equal("customers", evidence.ParentTable);
        Assert.Equal("proposed", evidence.Status);
        Assert.Equal(HypothesisClass.Confirmada.ToString(), evidence.Class);
        Assert.True(evidence.VerificationPassed);
        Assert.Null(evidence.ClassCapReason);

        Assert.Equal(0.9, evidence.Name.Similarity);
        Assert.Equal("match de convención", evidence.Name.Rationale);
        Assert.True(evidence.Type.Compatible);
        Assert.Equal(950, evidence.Cardinality.ChildDistinct);
        // Regresión del bug de materialización de Dapper en RawHypothesisEvidenceRow: ChildColumns/
        // ParentColumns son text[] en relationship_hypothesis, y Npgsql reporta su GetFieldType como
        // Array en vez de string[] — el mismo fallo de SchemaGraphEdgeRow, en un tipo distinto.
        Assert.Equal(["customer_id"], evidence.ChildColumns);
        Assert.Equal(["id"], evidence.ParentColumns);

        Assert.NotNull(evidence.Values);
        Assert.Equal(values.ContainmentPoint, evidence.Values!.ContainmentPoint);
        Assert.Equal(values.Jaccard, evidence.Values.Jaccard);

        Assert.Equal(-2.94, evidence.Breakdown.BaseLogOdds);
        Assert.Equal(2, evidence.Breakdown.Contributions.Count);
        var containmentContribution = Assert.Single(
            evidence.Breakdown.Contributions, c => c.Signal == ScoreContribution.SignalContainment);
        Assert.Equal(4.2, containmentContribution.Llr);
        Assert.Equal(1.0, containmentContribution.Weight);
        Assert.Equal(4.2, containmentContribution.WeightedLlr);
    }

    [SkippableFact]
    public async Task GetEvidenceAsync_returns_null_when_the_hypothesis_does_not_exist()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var evidence = await fixture.InferenceReads.GetEvidenceAsync(Guid.NewGuid());

        Assert.Null(evidence);
    }

    [SkippableFact]
    public async Task GetEvidenceAsync_round_trips_a_hypothesis_without_value_overlap_evidence()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();

        var hypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.2, "monto", "id", true, false, -1.0, "sin parecido"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.0, "tipos exactos"),
                new CardinalityEvidence(0, 0, 0, false, false, false, 0.0, "sin datos"),
                null,
                "presupuesto de muestreo agotado"),
            ScoreBreakdown.Build(-2.94, []),
            new Classification(HypothesisClass.Sospechosa, "sin evidencia de valores"),
            verificationPassed: false);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(2, 1, 1, 0, 0, 1, 0));
        await fixture.Inferences.SaveAsync(snapshotId, run);

        var evidence = await fixture.InferenceReads.GetEvidenceAsync(hypothesis.Id);

        Assert.NotNull(evidence);
        Assert.Null(evidence!.Values);
        Assert.Equal("presupuesto de muestreo agotado", evidence.LowPowerReason);
        Assert.Equal("sin evidencia de valores", evidence.ClassCapReason);
        Assert.False(evidence.VerificationPassed);
    }

    /// <summary>
    /// Regresión del mismo bug de materialización de Dapper en <see cref="HypothesisSummaryRow"/>
    /// (usado por <see cref="InferenceReadModel.ListHypothesesAsync"/>): mismo <c>text[]</c>, mismo
    /// <c>GetFieldType</c> reportado como <see cref="Array"/>.
    /// </summary>
    [SkippableFact]
    public async Task ListHypothesesAsync_materializes_child_and_parent_columns()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();

        var hypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.9, "cliente_id", "id", false, true, 0.8, "match de convención"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
                new CardinalityEvidence(950, 1000, 950, true, false, false, 1.2, "cardinalidad plausible"),
                null,
                "presupuesto de muestreo agotado"),
            ScoreBreakdown.Build(-2.94, []),
            new Classification(HypothesisClass.Sospechosa, null),
            verificationPassed: false);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(2, 1, 1, 0, 0, 1, 0));
        var runId = await fixture.Inferences.SaveAsync(snapshotId, run);

        var (items, totalCount) = await fixture.InferenceReads.ListHypothesesAsync(
            runId, status: null, minScore: null, table: null, page: 1, pageSize: 10);

        Assert.Equal(1, totalCount);
        var item = Assert.Single(items);
        Assert.Equal(["customer_id"], item.ChildColumns);
        Assert.Equal(["id"], item.ParentColumns);
    }

    /// <summary>
    /// Regresión del mismo bug de materialización de Dapper en <see cref="GraphEdge"/> (usado por
    /// <see cref="InferenceReadModel.GetNeighborhoodAsync"/>): mismo <c>text[]</c>, mismo
    /// <c>GetFieldType</c> reportado como <see cref="Array"/>.
    /// </summary>
    [SkippableFact]
    public async Task GetNeighborhoodAsync_materializes_child_and_parent_columns()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var (dataSourceId, snapshotId) = await CaptureMinimalSnapshotAsync();

        var hypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.9, "cliente_id", "id", false, true, 0.8, "match de convención"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
                new CardinalityEvidence(950, 1000, 950, true, false, false, 1.2, "cardinalidad plausible"),
                null,
                "presupuesto de muestreo agotado"),
            ScoreBreakdown.Build(-2.94, []),
            new Classification(HypothesisClass.Sospechosa, null),
            verificationPassed: false);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(2, 1, 1, 0, 0, 1, 0));
        var runId = await fixture.Inferences.SaveAsync(snapshotId, run);

        var graph = await fixture.InferenceReads.GetNeighborhoodAsync(
            runId, "public", "orders", depth: 1, status: null, minScore: null);

        var edge = Assert.Single(graph.Edges);
        Assert.Equal(["customer_id"], edge.ChildColumns);
        Assert.Equal(["id"], edge.ParentColumns);
    }

    private async Task<(Guid DataSourceId, Guid SnapshotId)> CaptureMinimalSnapshotAsync()
    {
        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"evidence-src-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));

        var customers = new TableDef
        {
            Name = new QualifiedTableName("public", "customers"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1)]
        };

        var orders = new TableDef
        {
            Name = new QualifiedTableName("public", "orders"),
            Kind = TableKind.Table,
            Columns = [IntColumn("customer_id", 1)]
        };

        var snapshot = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [customers, orders], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);
        return (dataSourceId, snapshotId);
    }

    private static ColumnDef IntColumn(string name, int ordinal) => new()
    {
        Name = name,
        Ordinal = ordinal,
        Type = new TypeDescriptor
        {
            CanonicalType = CanonicalDataType.Integer,
            Native = new NativeTypeSpec { TypeName = "int4" },
            Policy = MappingPolicy.Exact,
            IsNullable = false
        }
    };
}
