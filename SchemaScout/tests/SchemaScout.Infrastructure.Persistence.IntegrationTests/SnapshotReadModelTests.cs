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
/// Cubre <see cref="SnapshotReadModel.GetSchemaGraphAsync"/>: el grafo del visualizador debe unir
/// FKs declaradas (siempre) con hipótesis inferidas (del run indicado o el último 'complete'), sin
/// que unas contaminen los campos de las otras.
/// </summary>
public sealed class SnapshotReadModelTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    /// <summary>
    /// Regresión del bug de materialización de Dapper en <see cref="SnapshotSummaryRow"/>: con
    /// constructor posicional, Dapper exige match EXACTO columna a columna contra el result set —
    /// <c>COUNT(*)</c> llega como bigint (long) y <c>captured_at</c> (timestamptz) como DateTime
    /// UTC, y con los tipos mal declarados el listado explotaba con "A parameterless default
    /// constructor or one matching signature ... is required". Solo un reader real de Npgsql
    /// reproduce esto: un mock nunca pasa por GenerateDeserializerFromMap.
    /// </summary>
    [SkippableFact]
    public async Task ListByDataSourceAsync_materializes_summary_rows_with_table_count()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync("list-summary");
        var capturedAt = new DateTimeOffset(2026, 7, 22, 12, 0, 0, TimeSpan.Zero);

        var customers = SimpleTable("customers", columnCount: 2);
        var orders = SimpleTable("orders", columnCount: 1);
        var snapshot = SchemaSnapshot.Create(dataSourceId, "MySQL 5.7.44", capturedAt, [customers, orders], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var rows = await fixture.SnapshotReads.ListByDataSourceAsync(dataSourceId);

        var row = Assert.Single(rows);
        Assert.Equal(snapshotId, row.Id);
        Assert.Equal(dataSourceId, row.DataSourceId);
        Assert.Equal("MySQL 5.7.44", row.EngineVersion);
        Assert.Equal(SchemaSnapshot.CurrentModelVersion, row.ModelVersion);
        Assert.Equal("complete", row.Status);
        Assert.Equal(2, row.TableCount);
        // timestamptz vuelve como DateTime UTC: mismo instante, Kind correcto.
        Assert.Equal(capturedAt.UtcDateTime, row.CapturedAt);
        Assert.Equal(DateTimeKind.Utc, row.CapturedAt.Kind);
    }

    [SkippableFact]
    public async Task GetSummaryAsync_materializes_the_summary_and_returns_null_when_missing()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync("get-summary");
        var snapshot = SchemaSnapshot.Create(
            dataSourceId, "SQL Server 2019", DateTimeOffset.UtcNow, [SimpleTable("invoices", columnCount: 3)], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var summary = await fixture.SnapshotReads.GetSummaryAsync(snapshotId);

        Assert.NotNull(summary);
        Assert.Equal(snapshotId, summary!.Id);
        Assert.Equal(1, summary.TableCount);
        Assert.Equal("SQL Server 2019", summary.EngineVersion);
        Assert.Equal("complete", summary.Status);

        Assert.Null(await fixture.SnapshotReads.GetSummaryAsync(Guid.NewGuid()));
    }

    /// <summary>
    /// <see cref="TableSummaryRow"/> tenía el mismo bug latente: <c>ColumnCount</c> y
    /// <c>COUNT(*) OVER()</c> también son bigint en el result set.
    /// </summary>
    [SkippableFact]
    public async Task ListTablesAsync_materializes_column_and_total_counts()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync("list-tables");
        var snapshot = SchemaSnapshot.Create(
            dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow,
            [SimpleTable("customers", columnCount: 2), SimpleTable("orders", columnCount: 1)], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var (items, totalCount) = await fixture.SnapshotReads.ListTablesAsync(
            snapshotId, schema: null, search: null, page: 1, pageSize: 10);

        Assert.Equal(2, totalCount);
        Assert.Equal(2, items.Count);
        var customersRow = Assert.Single(items, t => t.TableName == "customers");
        Assert.Equal(2, customersRow.ColumnCount);
        var ordersRow = Assert.Single(items, t => t.TableName == "orders");
        Assert.Equal(1, ordersRow.ColumnCount);
    }

    private async Task<Guid> RegisterDataSourceAsync(string prefix)
    {
        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"{prefix}-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));
        return dataSourceId;
    }

    private static TableDef SimpleTable(string name, int columnCount) => new()
    {
        Name = new QualifiedTableName("public", name),
        Kind = TableKind.Table,
        Columns = [.. Enumerable.Range(1, columnCount).Select(i => IntColumn($"col_{i}", i))]
    };

    [SkippableFact]
    public async Task GetSchemaGraphAsync_combines_declared_and_inferred_edges()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"graph-src-{dataSourceId:N}", DatabaseEngine.PostgreSql,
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
            Columns = [IntColumn("id", 1), IntColumn("customer_id", 2), IntColumn("shipped_by_employee_ref", 3)]
        };

        var employees = new TableDef
        {
            Name = new QualifiedTableName("public", "employees"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1)]
        };

        var declaredFk = new DeclaredForeignKey
        {
            ConstraintName = "fk_orders_customer",
            ChildTable = orders.Name,
            ParentTable = customers.Name,
            OnDelete = "CASCADE",
            Columns = [new ForeignKeyColumnPair(1, "customer_id", "id")]
        };

        var snapshot = SchemaSnapshot.Create(
            dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [customers, orders, employees], [declaredFk], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var hypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "orders", "shipped_by_employee_ref"),
            new ColumnRef("public", "employees", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.4, "shipped_by_employee_ref", "id", false, false, 0.1, "similitud baja"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
                new CardinalityEvidence(40, 50, 40, true, false, false, 1.0, "cardinalidad plausible"),
                new ValueOverlapEvidence(0.9, 0.8, 0.95, 0.5, 40, 0.05, 0.5, 3.0, 0.2, SampleProvenance.FullRead(40, 0.0), "containment alto"),
                null),
            ScoreBreakdown.Build(-2.0, [new ScoreContribution(ScoreContribution.SignalContainment, 3.0, 1.0, "containment alto")]),
            new Classification(HypothesisClass.Probable, null),
            verificationPassed: true);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [hypothesis], [], new InferenceRunStats(3, 1, 3, 1, 100, 1, 1));
        var runId = await fixture.Inferences.SaveAsync(snapshotId, run);

        var graph = await fixture.SnapshotReads.GetSchemaGraphAsync(snapshotId, runId: null, status: null, minScore: null);

        Assert.Equal(3, graph.Nodes.Count);
        Assert.Equal(runId, graph.InferenceRunId);
        Assert.Equal(2, graph.Edges.Count);

        var declaredEdge = Assert.Single(graph.Edges, e => e.Origin == "declared");
        Assert.Equal("fk_orders_customer", declaredEdge.ConstraintName);
        Assert.Equal("CASCADE", declaredEdge.OnDelete);
        Assert.Equal(["customer_id"], declaredEdge.ChildColumns);
        Assert.Equal(["id"], declaredEdge.ParentColumns);
        Assert.Null(declaredEdge.CompositeScore);
        Assert.Null(declaredEdge.Status);

        var inferredEdge = Assert.Single(graph.Edges, e => e.Origin == "inferred");
        Assert.Equal(hypothesis.Id, inferredEdge.Id);
        Assert.Equal("orders", inferredEdge.ChildTable);
        Assert.Equal("employees", inferredEdge.ParentTable);
        Assert.Null(inferredEdge.ConstraintName);
        Assert.NotNull(inferredEdge.CompositeScore);
        Assert.Equal("proposed", inferredEdge.Status);
    }

    /// <summary>
    /// Regresión del bug de materialización de Dapper en <see cref="SchemaGraphEdgeRow"/>: con
    /// constructor posicional, <c>ChildColumns</c>/<c>ParentColumns</c> (<c>text[]</c> de Postgres,
    /// para soportar FKs compuestas) llegan con <c>GetFieldType</c> reportado como
    /// <see cref="Array"/>, no <c>string[]</c> — Dapper exige match EXACTO y explota con "A
    /// parameterless default constructor or one matching signature ... is required". Una FK de una
    /// sola columna ya dispara el mismo fallo (el problema es el tipo de columna reportado, no la
    /// cardinalidad), pero aquí se usa una FK compuesta de dos columnas a propósito para además
    /// verificar que el orden por posición sobrevive el <c>ARRAY_AGG</c>. Solo un reader real de
    /// Npgsql reproduce esto: un mock nunca pasa por GenerateDeserializerFromMap.
    /// </summary>
    [SkippableFact]
    public async Task GetSchemaGraphAsync_materializes_composite_declared_foreign_key_columns()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"graph-composite-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));

        var inventory = new TableDef
        {
            Name = new QualifiedTableName("public", "inventory"),
            Kind = TableKind.Table,
            Columns = [IntColumn("warehouse_id", 1), IntColumn("sku", 2)]
        };

        var shipmentItems = new TableDef
        {
            Name = new QualifiedTableName("public", "shipment_items"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1), IntColumn("warehouse_id", 2), IntColumn("sku", 3)]
        };

        var compositeFk = new DeclaredForeignKey
        {
            ConstraintName = "fk_shipment_items_inventory",
            ChildTable = shipmentItems.Name,
            ParentTable = inventory.Name,
            Columns =
            [
                new ForeignKeyColumnPair(1, "warehouse_id", "warehouse_id"),
                new ForeignKeyColumnPair(2, "sku", "sku")
            ]
        };

        var snapshot = SchemaSnapshot.Create(
            dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [inventory, shipmentItems], [compositeFk], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var graph = await fixture.SnapshotReads.GetSchemaGraphAsync(snapshotId, runId: null, status: null, minScore: null);

        var edge = Assert.Single(graph.Edges);
        Assert.Equal("declared", edge.Origin);
        Assert.Equal("fk_shipment_items_inventory", edge.ConstraintName);
        Assert.Equal(["warehouse_id", "sku"], edge.ChildColumns);
        Assert.Equal(["warehouse_id", "sku"], edge.ParentColumns);
    }

    [SkippableFact]
    public async Task GetSchemaGraphAsync_minScore_filters_out_low_confidence_hypotheses()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"graph-filter-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));

        var child = new TableDef
        {
            Name = new QualifiedTableName("public", "child"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1), IntColumn("parent_ref", 2)]
        };
        var parent = new TableDef
        {
            Name = new QualifiedTableName("public", "parent"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1)]
        };

        var snapshot = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [child, parent], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var weakHypothesis = RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("public", "child", "parent_ref"),
            new ColumnRef("public", "parent", "id"),
            new EvidenceSet(
                new NameSimilarityEvidence(0.2, "parent_ref", "id", true, false, -1.0, "sin parecido"),
                new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.0, "tipos exactos"),
                new CardinalityEvidence(5, 5, 5, false, false, false, 0.0, "sin datos"),
                null,
                "presupuesto de muestreo agotado"),
            ScoreBreakdown.Build(-3.0, []),
            new Classification(HypothesisClass.Descartada, "sin evidencia de valores"),
            verificationPassed: false);

        var run = new InferenceRun(
            Guid.NewGuid(), dataSourceId, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow,
            InferenceOptions.Default, [weakHypothesis], [], new InferenceRunStats(2, 1, 1, 0, 0, 1, 0));
        await fixture.Inferences.SaveAsync(snapshotId, run);

        var graph = await fixture.SnapshotReads.GetSchemaGraphAsync(snapshotId, runId: null, status: null, minScore: 0.5);

        Assert.Empty(graph.Edges);
    }

    [SkippableFact]
    public async Task GetSchemaGraphAsync_without_any_inference_run_returns_only_declared_edges()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        await fixture.DataSources.AddAsync(DataSource.Register(
            dataSourceId, $"graph-nofk-{dataSourceId:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow));

        var table = new TableDef
        {
            Name = new QualifiedTableName("public", "solo"),
            Kind = TableKind.Table,
            Columns = [IntColumn("id", 1)]
        };

        var snapshot = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [table], [], []);
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);

        var graph = await fixture.SnapshotReads.GetSchemaGraphAsync(snapshotId, runId: null, status: null, minScore: null);

        Assert.Single(graph.Nodes);
        Assert.Empty(graph.Edges);
        Assert.Null(graph.InferenceRunId);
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
