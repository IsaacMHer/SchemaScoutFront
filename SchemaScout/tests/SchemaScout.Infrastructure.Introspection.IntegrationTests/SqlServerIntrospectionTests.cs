using System.Data.Common;
using Microsoft.Data.SqlClient;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.TypeMapping;
using Testcontainers.MsSql;
using Xunit;

namespace SchemaScout.Infrastructure.Introspection.IntegrationTests;

public sealed class SqlServerFixture : IntrospectionFixture
{
    private const string Database = "scout";
    private MsSqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.SqlServer;
    protected override ITypeMapper TypeMapper { get; } = new SqlServerTypeMapper();

    protected override async Task StartContainerAsync()
    {
        _container = new MsSqlBuilder()
            .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();

        await _container.StartAsync();

        // La base y el login se crean antes del seed, que ya corre contra 'scout'.
        await using var master = new SqlConnection(_container.GetConnectionString());
        await master.OpenAsync();

        foreach (var statement in new[]
                 {
                     $"CREATE DATABASE {Database}",
                     "CREATE LOGIN scout_ro WITH PASSWORD = 'ReadOnly-secret1', CHECK_POLICY = OFF"
                 })
        {
            await using var command = master.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    protected override string AdminConnectionString =>
        new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = Database }.ConnectionString;

    protected override string ReadOnlyConnectionString =>
        new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = Database,
            UserID = "scout_ro",
            Password = "ReadOnly-secret1"
        }.ConnectionString;

    protected override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    protected override ISchemaIntrospector CreateIntrospector(ISecretStore secretStore) =>
        new SqlServerSchemaIntrospector(secretStore, TypeMapper);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        """
        CREATE TABLE dbo.customers (
            id         INT IDENTITY(1,1) CONSTRAINT pk_customers PRIMARY KEY CLUSTERED,
            email      NVARCHAR(255) NOT NULL,
            status     VARCHAR(20) NOT NULL CONSTRAINT df_customers_status DEFAULT 'active',
            balance    MONEY NULL,
            notes      NVARCHAR(MAX) NULL,
            created_at DATETIME2 NOT NULL CONSTRAINT df_customers_created DEFAULT SYSUTCDATETIME()
        )
        """,
        "EXEC sp_addextendedproperty @name = N'MS_Description', @value = N'Clientes de la tienda', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'TABLE', @level1name = N'customers'",
        "EXEC sp_addextendedproperty @name = N'MS_Description', @value = N'Correo de contacto', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'TABLE', @level1name = N'customers', @level2type = N'COLUMN', @level2name = N'email'",
        "CREATE UNIQUE INDEX ux_customers_email ON dbo.customers (email)",
        """
        CREATE TABLE dbo.orders (
            id          INT IDENTITY(1,1) CONSTRAINT pk_orders PRIMARY KEY,
            customer_id INT NOT NULL,
            total       DECIMAL(10,2) NOT NULL,
            CONSTRAINT fk_orders_customer FOREIGN KEY (customer_id) REFERENCES dbo.customers (id) ON DELETE CASCADE
        )
        """,
        "CREATE INDEX ix_orders_customer ON dbo.orders (customer_id, id DESC)",
        "CREATE VIEW dbo.active_customers AS SELECT id, email FROM dbo.customers WHERE status = 'active'",
        "INSERT INTO dbo.customers (email) VALUES ('a@example.com'), ('b@example.com'), ('c@example.com')",
        "INSERT INTO dbo.orders (customer_id, total) VALUES (1, 10.50), (1, 20.00), (2, 5.25)",
        "CREATE USER scout_ro FOR LOGIN scout_ro",
        "ALTER ROLE db_datareader ADD MEMBER scout_ro"
    ];
}

public class SqlServerIntrospectionTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [SkippableFact]
    public async Task Probe_accepts_a_read_only_credential_and_reports_capabilities()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var capabilities = await fixture.Introspector.ProbeAsync(fixture.ReadOnlySource);

        Assert.Contains("SQL Server", capabilities.EngineVersionDescription);
        // SQL Server no permite fijar la sesión como de solo lectura desde T-SQL (ADR-006).
        Assert.Equal(ReadOnlyGuaranteeLevel.PrivilegeVerified, capabilities.ReadOnlyGuarantee);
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
    public async Task Captures_tables_views_object_ids_and_extended_property_comments()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();
        var customers = Table(snapshot, "customers");

        Assert.Equal(TableKind.Table, customers.Kind);
        Assert.Equal(TableKind.View, Table(snapshot, "active_customers").Kind);
        Assert.Equal("dbo", customers.Name.Schema);
        Assert.False(string.IsNullOrWhiteSpace(customers.NativeObjectId));
        Assert.Equal("Clientes de la tienda", customers.Comment);
        Assert.Equal("Correo de contacto", Column(customers, "email").Comment);
    }

    [SkippableFact]
    public async Task Captures_column_metadata_including_identity_and_unicode_lengths()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        Assert.Equal(Enumerable.Range(1, customers.Columns.Count), customers.Columns.Select(c => c.Ordinal));

        var id = Column(customers, "id");
        Assert.True(id.IsAutoIncrement);

        // max_length viene en bytes: nvarchar(255) son 510 y debe reportarse como 255.
        var email = Column(customers, "email");
        Assert.Equal(255, email.Type.MaxLength);
        Assert.False(email.IsNullable);

        Assert.NotNull(Column(customers, "created_at").DefaultExpression);
    }

    [SkippableFact]
    public async Task Money_and_max_length_facets_survive_the_capture()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var customers = Table(await Capture(), "customers");

        var balance = Column(customers, "balance");
        Assert.Equal(CanonicalDataType.Decimal, balance.Type.CanonicalType);
        Assert.True(balance.Type.Facets.IsMonetary);
        Assert.Equal(4, balance.Type.Facets.FixedScale);

        var notes = Column(customers, "notes");
        Assert.True(notes.Type.Facets.IsUnboundedLength);
        Assert.Null(notes.Type.MaxLength);
    }

    [SkippableFact]
    public async Task Captures_clustered_flag_unique_and_descending_indexes()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        var pk = Table(snapshot, "customers").PrimaryKey;
        Assert.NotNull(pk);
        Assert.True(pk!.IsPrimaryKey);
        Assert.True(pk.IsClustered);

        Assert.True(Table(snapshot, "customers").Indexes.Single(i => i.Name == "ux_customers_email").IsUnique);

        var composite = Table(snapshot, "orders").Indexes.Single(i => i.Name == "ix_orders_customer");
        Assert.Equal(new[] { "customer_id", "id" }, composite.Columns.Select(c => c.ColumnName));
        Assert.True(composite.Columns[1].IsDescending);
    }

    [SkippableFact]
    public async Task Reads_declared_foreign_keys_with_referential_actions()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var fk = (await Capture()).ForeignKeys.Single(f => f.ConstraintName == "fk_orders_customer");

        Assert.Equal("orders", fk.ChildTable.Name);
        Assert.Equal("customers", fk.ParentTable.Name);
        Assert.Equal("customer_id", fk.Columns[0].ChildColumn);
        Assert.Equal("CASCADE", fk.OnDelete);
    }

    /// <summary>
    /// db_datareader no incluye VIEW DATABASE STATE, así que sys.dm_db_partition_stats falla:
    /// es exactamente el caso de degradación con gracia que exige ADR-006. La captura debe
    /// completarse y declarar el hueco en vez de abortar.
    /// </summary>
    [SkippableFact]
    public async Task Missing_permission_on_the_statistics_catalog_degrades_instead_of_failing()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await Capture();

        Assert.NotEmpty(snapshot.Tables);
        var gap = Assert.Single(snapshot.Gaps, g => g.Catalog == "row_counts");
        Assert.False(string.IsNullOrWhiteSpace(gap.Impact));
        Assert.Null(Table(snapshot, "customers").RowCountEstimate);
    }

    [SkippableFact]
    public async Task An_administrative_credential_reads_the_statistics_catalog()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var snapshot = await fixture.AdminIntrospector.CaptureSnapshotAsync(fixture.AdminSource, IntrospectionOptions.Default);

        Assert.Equal(3, Table(snapshot, "customers").RowCountEstimate);
        Assert.True(snapshot.IsComplete, string.Join(", ", snapshot.Gaps.Select(g => g.Catalog)));
    }

    private Task<SchemaSnapshot> Capture() =>
        fixture.Introspector.CaptureSnapshotAsync(fixture.ReadOnlySource, IntrospectionOptions.Default);

    private static TableDef Table(SchemaSnapshot snapshot, string name) =>
        snapshot.Tables.Single(t => t.Name.Name == name);

    private static ColumnDef Column(TableDef table, string name) =>
        table.Columns.Single(c => c.Name == name);
}
