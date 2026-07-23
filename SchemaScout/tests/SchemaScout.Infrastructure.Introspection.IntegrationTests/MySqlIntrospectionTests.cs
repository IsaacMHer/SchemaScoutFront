using System.Data.Common;
using MySqlConnector;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.TypeMapping;
using Testcontainers.MySql;
using Xunit;

namespace SchemaScout.Infrastructure.Introspection.IntegrationTests;

public sealed class MySqlFixture : IntrospectionFixture
{
    private MySqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.MySql;
    protected override ITypeMapper TypeMapper { get; } = new MySqlTypeMapper();

    protected override async Task StartContainerAsync()
    {
        _container = new MySqlBuilder()
            .WithImage("mysql:8.0")
            .WithDatabase("scout")
            .WithUsername("root")
            .WithPassword("root-secret")
            .Build();

        await _container.StartAsync();
    }

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    protected override string AdminConnectionString => _container.GetConnectionString();

    protected override string ReadOnlyConnectionString =>
        new MySqlConnectionStringBuilder(_container.GetConnectionString())
        {
            UserID = "scout_ro",
            Password = "readonly-secret"
        }.ConnectionString;

    protected override DbConnection CreateConnection(string connectionString) => new MySqlConnection(connectionString);

    protected override ISchemaIntrospector CreateIntrospector(ISecretStore secretStore) =>
        new MySqlSchemaIntrospector(secretStore, TypeMapper);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        """
        CREATE TABLE customers (
            id         INT AUTO_INCREMENT PRIMARY KEY,
            email      VARCHAR(255) NOT NULL COMMENT 'Correo de contacto',
            status     ENUM('active','suspended','closed') NOT NULL DEFAULT 'active',
            balance    DECIMAL(12,4) NULL,
            visits     INT UNSIGNED NOT NULL DEFAULT 0,
            created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
        ) COMMENT 'Clientes de la tienda'
        """,
        "CREATE UNIQUE INDEX ux_customers_email ON customers (email)",
        """
        CREATE TABLE orders (
            id          INT AUTO_INCREMENT PRIMARY KEY,
            customer_id INT NOT NULL,
            total       DECIMAL(10,2) NOT NULL,
            CONSTRAINT fk_orders_customer FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE CASCADE
        )
        """,
        "CREATE INDEX ix_orders_customer ON orders (customer_id, id)",
        "CREATE VIEW active_customers AS SELECT id, email FROM customers WHERE status = 'active'",
        "INSERT INTO customers (email) VALUES ('a@example.com'), ('b@example.com'), ('c@example.com')",
        "INSERT INTO orders (customer_id, total) VALUES (1, 10.50), (1, 20.00), (2, 5.25)",
        "ANALYZE TABLE customers, orders",
        "CREATE USER 'scout_ro'@'%' IDENTIFIED BY 'readonly-secret'",
        "GRANT SELECT ON scout.* TO 'scout_ro'@'%'",
        "FLUSH PRIVILEGES"
    ];
}

public class MySqlIntrospectionTests(MySqlFixture fixture) : IClassFixture<MySqlFixture>
{
    [SkippableFact]
    public async Task Probe_accepts_a_read_only_credential_and_reports_capabilities()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var capabilities = await fixture.Introspector.ProbeAsync(fixture.ReadOnlySource);

        Assert.Contains("MySQL", capabilities.EngineVersionDescription);
        Assert.Equal(ReadOnlyGuaranteeLevel.SessionEnforced, capabilities.ReadOnlyGuarantee);
        Assert.True(capabilities.ExposesCatalogCardinality);
        Assert.False(capabilities.CanSampleWithoutFullScan);
        Assert.False(capabilities.ExposesStableObjectIds);
    }

    [SkippableFact]
    public async Task Probe_rejects_a_credential_with_write_privileges()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        await Assert.ThrowsAsync<ReadOnlyGuaranteeViolationException>(
            () => fixture.AdminIntrospector.ProbeAsync(fixture.AdminSource));
    }

    [SkippableFact]
    public async Task Captures_tables_and_views_with_a_distinguishing_flag()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        Assert.Equal(TableKind.Table, Table(snapshot, "customers").Kind);
        Assert.Equal(TableKind.View, Table(snapshot, "active_customers").Kind);
        Assert.Equal("Clientes de la tienda", Table(snapshot, "customers").Comment);
    }

    [SkippableFact]
    public async Task Views_can_be_excluded()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await fixture.Introspector.CaptureSnapshotAsync(
            fixture.ReadOnlySource,
            IntrospectionOptions.Default with { IncludeViews = false });

        Assert.DoesNotContain(snapshot.Tables, t => t.Kind == TableKind.View);
    }

    [SkippableFact]
    public async Task Captures_columns_with_ordinals_defaults_identity_and_comments()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        Assert.Equal(Enumerable.Range(1, customers.Columns.Count), customers.Columns.Select(c => c.Ordinal));

        var id = Column(customers, "id");
        Assert.True(id.IsAutoIncrement);
        Assert.False(id.IsNullable);

        var email = Column(customers, "email");
        Assert.Equal(CanonicalDataType.Text, email.Type.CanonicalType);
        Assert.Equal(255, email.Type.MaxLength);
        Assert.Equal("Correo de contacto", email.Comment);

        Assert.True(Column(customers, "balance").IsNullable);
        Assert.NotNull(Column(customers, "created_at").DefaultExpression);
    }

    [SkippableFact]
    public async Task Enum_members_and_unsigned_flags_survive_into_the_type_facets()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        var status = Column(customers, "status");
        Assert.Equal(CanonicalDataType.Enumeration, status.Type.CanonicalType);
        Assert.Equal(new[] { "active", "suspended", "closed" }, status.Type.Facets.EnumMembers);

        Assert.True(Column(customers, "visits").Type.Facets.IsUnsigned);
    }

    [SkippableFact]
    public async Task Captures_primary_keys_unique_indexes_and_composite_indexes()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        var pk = Table(snapshot, "customers").PrimaryKey;
        Assert.NotNull(pk);
        Assert.Equal(new[] { "id" }, pk!.Columns.Select(c => c.ColumnName));
        Assert.True(pk.IsUnique);
        Assert.True(pk.IsClustered);

        var unique = Table(snapshot, "customers").Indexes.Single(i => i.Name == "ux_customers_email");
        Assert.True(unique.IsUnique);

        var composite = Table(snapshot, "orders").Indexes.Single(i => i.Name == "ix_orders_customer");
        Assert.Equal(new[] { "customer_id", "id" }, composite.Columns.Select(c => c.ColumnName));
        Assert.False(composite.IsUnique);
    }

    [SkippableFact]
    public async Task Reads_declared_foreign_keys()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var fk = (await Capture()).ForeignKeys.Single(f => f.ConstraintName == "fk_orders_customer");

        Assert.Equal("orders", fk.ChildTable.Name);
        Assert.Equal("customers", fk.ParentTable.Name);
        Assert.Equal("customer_id", fk.Columns[0].ChildColumn);
        Assert.Equal("id", fk.Columns[0].ParentColumn);
        Assert.Equal("CASCADE", fk.OnDelete);
    }

    [SkippableFact]
    public async Task Estimates_row_counts_from_engine_statistics()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        Assert.NotNull(Table(snapshot, "customers").RowCountEstimate);
        Assert.True(snapshot.IsComplete, string.Join(", ", snapshot.Gaps.Select(g => g.Catalog)));
    }

    [SkippableFact]
    public async Task Cancellation_is_propagated()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Introspector.CaptureSnapshotAsync(fixture.ReadOnlySource, IntrospectionOptions.Default, cancellationToken: cts.Token));
    }

    private Task<SchemaSnapshot> Capture() =>
        fixture.Introspector.CaptureSnapshotAsync(fixture.ReadOnlySource, IntrospectionOptions.Default);

    private static TableDef Table(SchemaSnapshot snapshot, string name) =>
        snapshot.Tables.Single(t => t.Name.Name == name);

    private static ColumnDef Column(TableDef table, string name) =>
        table.Columns.Single(c => c.Name == name);
}
