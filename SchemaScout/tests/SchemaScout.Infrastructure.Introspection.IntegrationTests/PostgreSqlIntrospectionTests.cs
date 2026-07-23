using System.Data.Common;
using Npgsql;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.TypeMapping;
using Testcontainers.PostgreSql;
using Xunit;

namespace SchemaScout.Infrastructure.Introspection.IntegrationTests;

public sealed class PostgreSqlFixture : IntrospectionFixture
{
    private PostgreSqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.PostgreSql;
    protected override ITypeMapper TypeMapper { get; } = new PostgreSqlTypeMapper();

    protected override async Task StartContainerAsync()
    {
        _container = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithDatabase("scout")
            .WithUsername("postgres")
            .WithPassword("admin-secret")
            .Build();

        await _container.StartAsync();
    }

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    protected override string AdminConnectionString => _container.GetConnectionString();

    protected override string ReadOnlyConnectionString =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Username = "scout_ro",
            Password = "readonly-secret"
        }.ConnectionString;

    protected override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    protected override ISchemaIntrospector CreateIntrospector(ISecretStore secretStore) =>
        new PostgreSqlSchemaIntrospector(secretStore, TypeMapper);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        "CREATE TYPE customer_status AS ENUM ('active', 'suspended', 'closed')",
        """
        CREATE TABLE customers (
            id         serial PRIMARY KEY,
            email      varchar(255) NOT NULL,
            status     customer_status NOT NULL DEFAULT 'active',
            tags       int[] NULL,
            balance    numeric(12,4) NULL,
            legacy_ref text NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        )
        """,
        // Se borra una columna para dejar un hueco en attnum: el snapshot exige ordinales contiguos.
        "ALTER TABLE customers DROP COLUMN legacy_ref",
        "COMMENT ON TABLE customers IS 'Clientes de la tienda'",
        "COMMENT ON COLUMN customers.email IS 'Correo de contacto'",
        "CREATE UNIQUE INDEX ux_customers_email ON customers (email)",
        """
        CREATE TABLE orders (
            id          serial PRIMARY KEY,
            customer_id int NOT NULL,
            total       numeric(10,2) NOT NULL,
            CONSTRAINT fk_orders_customer FOREIGN KEY (customer_id) REFERENCES customers (id) ON DELETE CASCADE
        )
        """,
        "CREATE INDEX ix_orders_customer ON orders (customer_id, id DESC)",
        "CREATE VIEW active_customers AS SELECT id, email FROM customers WHERE status = 'active'",
        "INSERT INTO customers (email) VALUES ('a@example.com'), ('b@example.com'), ('c@example.com')",
        "INSERT INTO orders (customer_id, total) VALUES (1, 10.50), (1, 20.00), (2, 5.25)",
        "ANALYZE",
        "CREATE USER scout_ro PASSWORD 'readonly-secret'",
        "GRANT CONNECT ON DATABASE scout TO scout_ro",
        "GRANT USAGE ON SCHEMA public TO scout_ro",
        "GRANT SELECT ON ALL TABLES IN SCHEMA public TO scout_ro"
    ];
}

public class PostgreSqlIntrospectionTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [SkippableFact]
    public async Task Probe_accepts_a_read_only_credential_and_reports_capabilities()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var capabilities = await fixture.Introspector.ProbeAsync(fixture.ReadOnlySource);

        Assert.Contains("PostgreSQL", capabilities.EngineVersionDescription);
        Assert.Equal(ReadOnlyGuaranteeLevel.SessionEnforced, capabilities.ReadOnlyGuarantee);
        Assert.True(capabilities.CanSampleWithoutFullScan);
        Assert.True(capabilities.ExposesStableObjectIds);
    }

    [SkippableFact]
    public async Task Probe_rejects_a_credential_with_write_privileges()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        await Assert.ThrowsAsync<ReadOnlyGuaranteeViolationException>(
            () => fixture.AdminIntrospector.ProbeAsync(fixture.AdminSource));
    }

    [SkippableFact]
    public async Task Captures_tables_views_owners_and_comments()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();
        var customers = Table(snapshot, "customers");

        Assert.Equal(TableKind.Table, customers.Kind);
        Assert.Equal(TableKind.View, Table(snapshot, "active_customers").Kind);
        Assert.Equal("Clientes de la tienda", customers.Comment);
        Assert.Equal("postgres", customers.Owner);
        Assert.Equal("public", customers.Name.Schema);
    }

    [SkippableFact]
    public async Task Reassigns_contiguous_ordinals_after_a_dropped_column()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        // attnum conserva el hueco de legacy_ref; el snapshot no puede tenerlo.
        Assert.Equal(Enumerable.Range(1, customers.Columns.Count), customers.Columns.Select(c => c.Ordinal));
        Assert.DoesNotContain(customers.Columns, c => c.Name == "legacy_ref");
        Assert.Equal("7", Column(customers, "created_at").NativeObjectId);
    }

    [SkippableFact]
    public async Task Captures_column_metadata_including_identity_defaults_and_comments()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        var id = Column(customers, "id");
        Assert.True(id.IsAutoIncrement);
        Assert.False(id.IsNullable);

        var email = Column(customers, "email");
        Assert.Equal(CanonicalDataType.Text, email.Type.CanonicalType);
        Assert.Equal(255, email.Type.MaxLength);
        Assert.Equal("Correo de contacto", email.Comment);

        var balance = Column(customers, "balance");
        Assert.Equal(CanonicalDataType.Decimal, balance.Type.CanonicalType);
        Assert.Equal(12, balance.Type.Precision);
        Assert.Equal(4, balance.Type.Scale);
        Assert.True(balance.IsNullable);

        Assert.Equal(CanonicalDataType.DateTimeOffset, Column(customers, "created_at").Type.CanonicalType);
    }

    [SkippableFact]
    public async Task User_enums_and_arrays_reach_the_type_facets()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        var status = Column(customers, "status");
        Assert.Equal(CanonicalDataType.Enumeration, status.Type.CanonicalType);
        Assert.Equal(new[] { "active", "suspended", "closed" }, status.Type.Facets.EnumMembers);

        var tags = Column(customers, "tags");
        Assert.Equal(CanonicalDataType.Array, tags.Type.CanonicalType);
        Assert.Equal(CanonicalDataType.Integer, tags.Type.Facets.ArrayElementType);
        Assert.Equal(MappingPolicy.RequiresExplicitMaskingRule, tags.Type.Policy);
    }

    [SkippableFact]
    public async Task Captures_primary_keys_unique_and_descending_indexes()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        var pk = Table(snapshot, "customers").PrimaryKey;
        Assert.NotNull(pk);
        Assert.Equal(new[] { "id" }, pk!.Columns.Select(c => c.ColumnName));
        Assert.False(pk.IsClustered);

        Assert.True(Table(snapshot, "customers").Indexes.Single(i => i.Name == "ux_customers_email").IsUnique);

        var composite = Table(snapshot, "orders").Indexes.Single(i => i.Name == "ix_orders_customer");
        Assert.Equal(new[] { "customer_id", "id" }, composite.Columns.Select(c => c.ColumnName));
        Assert.True(composite.Columns[1].IsDescending);
    }

    [SkippableFact]
    public async Task Reads_declared_foreign_keys()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var fk = (await Capture()).ForeignKeys.Single(f => f.ConstraintName == "fk_orders_customer");

        Assert.Equal("orders", fk.ChildTable.Name);
        Assert.Equal("customers", fk.ParentTable.Name);
        Assert.Equal("customer_id", fk.Columns[0].ChildColumn);
        Assert.Equal("CASCADE", fk.OnDelete);
    }

    [SkippableFact]
    public async Task Estimates_row_counts_from_reltuples_without_counting()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        Assert.Equal(3, Table(snapshot, "customers").RowCountEstimate);
        Assert.True(snapshot.IsComplete, string.Join(", ", snapshot.Gaps.Select(g => g.Catalog)));
    }

    [SkippableFact]
    public async Task Schema_filters_are_honoured()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await fixture.Introspector.CaptureSnapshotAsync(
            fixture.ReadOnlySource,
            IntrospectionOptions.Default with { IncludedSchemas = ["no_such_schema"] });

        Assert.Empty(snapshot.Tables);
    }

    private Task<SchemaSnapshot> Capture() =>
        fixture.Introspector.CaptureSnapshotAsync(fixture.ReadOnlySource, IntrospectionOptions.Default);

    private static TableDef Table(SchemaSnapshot snapshot, string name) =>
        snapshot.Tables.Single(t => t.Name.Name == name);

    private static ColumnDef Column(TableDef table, string name) =>
        table.Columns.Single(c => c.Name == name);
}
