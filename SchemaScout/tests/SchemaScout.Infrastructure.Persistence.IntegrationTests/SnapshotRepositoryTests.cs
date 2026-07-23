using System.Diagnostics;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

public sealed class SnapshotRepositoryTests(PersistenceFixture fixture) : IClassFixture<PersistenceFixture>
{
    [SkippableFact]
    public async Task SaveAsync_and_GetAsync_round_trip_a_rich_snapshot()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();

        var customersPk = new IndexDef
        {
            Name = "pk_customers",
            IsPrimaryKey = true,
            IsUnique = true,
            Columns = [new IndexColumn("id", 1, false)]
        };

        var customers = new TableDef
        {
            Name = new QualifiedTableName("public", "customers"),
            Kind = TableKind.Table,
            Owner = "postgres",
            Comment = "Clientes",
            NativeObjectId = "16401",
            RowCountEstimate = 3,
            PrimaryKey = customersPk,
            Indexes = [new IndexDef
            {
                Name = "ux_customers_email",
                IsUnique = true,
                Columns = [new IndexColumn("email", 1, false)]
            }],
            Columns =
            [
                new ColumnDef
                {
                    Name = "id",
                    Ordinal = 1,
                    IsAutoIncrement = true,
                    Type = new TypeDescriptor
                    {
                        CanonicalType = CanonicalDataType.Integer,
                        Native = new NativeTypeSpec { TypeName = "int4" },
                        Policy = MappingPolicy.Exact,
                        IsNullable = false
                    }
                },
                new ColumnDef
                {
                    Name = "status",
                    Ordinal = 2,
                    Type = new TypeDescriptor
                    {
                        CanonicalType = CanonicalDataType.Enumeration,
                        Native = new NativeTypeSpec { TypeName = "customer_status", EnumMembers = ["active", "suspended"] },
                        Policy = MappingPolicy.Exact,
                        IsNullable = false,
                        Facets = new TypeFacets { EnumMembers = ["active", "suspended"] }
                    }
                },
                new ColumnDef
                {
                    Name = "email",
                    Ordinal = 3,
                    Comment = "Correo de contacto",
                    Type = new TypeDescriptor
                    {
                        CanonicalType = CanonicalDataType.Text,
                        Native = new NativeTypeSpec { TypeName = "varchar", MaxLength = 255 },
                        Policy = MappingPolicy.Exact,
                        MaxLength = 255,
                        IsNullable = false
                    }
                },
                new ColumnDef
                {
                    Name = "tags",
                    Ordinal = 4,
                    Type = new TypeDescriptor
                    {
                        CanonicalType = CanonicalDataType.Array,
                        Native = new NativeTypeSpec { TypeName = "_int4", ElementTypeName = "int4" },
                        Policy = MappingPolicy.RequiresExplicitMaskingRule,
                        IsNullable = true,
                        Facets = new TypeFacets { ArrayElementType = CanonicalDataType.Integer, ArrayElementNativeType = "int4" }
                    }
                }
            ]
        };

        var orders = new TableDef
        {
            Name = new QualifiedTableName("public", "orders"),
            Kind = TableKind.Table,
            Columns =
            [
                new ColumnDef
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
                },
                new ColumnDef
                {
                    Name = "customer_id",
                    Ordinal = 2,
                    Type = new TypeDescriptor
                    {
                        CanonicalType = CanonicalDataType.Integer,
                        Native = new NativeTypeSpec { TypeName = "int4" },
                        Policy = MappingPolicy.Exact,
                        IsNullable = false
                    }
                }
            ]
        };

        var foreignKey = new DeclaredForeignKey
        {
            ConstraintName = "fk_orders_customer",
            ChildTable = orders.Name,
            ParentTable = customers.Name,
            OnDelete = "CASCADE",
            Columns = [new ForeignKeyColumnPair(1, "customer_id", "id")]
        };

        var gap = new CatalogGap("row_counts", "sin estimaciones de filas", "permiso denegado sobre pg_class");

        var snapshot = SchemaSnapshot.Create(
            dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [customers, orders], [foreignKey], [gap]);

        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);
        var reloaded = await fixture.Snapshots.GetAsync(snapshotId);

        Assert.NotNull(reloaded);
        Assert.Equal(dataSourceId, reloaded!.DataSourceId);
        Assert.Equal(2, reloaded.Tables.Count);
        Assert.Single(reloaded.Gaps);
        Assert.Equal("row_counts", reloaded.Gaps[0].Catalog);

        var reloadedCustomers = reloaded.FindTable(customers.Name);
        Assert.NotNull(reloadedCustomers);
        Assert.Equal("Clientes", reloadedCustomers!.Comment);
        Assert.Equal(3, reloadedCustomers.RowCountEstimate);
        Assert.NotNull(reloadedCustomers.PrimaryKey);
        Assert.Equal(["id"], reloadedCustomers.PrimaryKey!.Columns.Select(c => c.ColumnName));
        Assert.Single(reloadedCustomers.Indexes);
        Assert.True(reloadedCustomers.Indexes[0].IsUnique);

        var status = reloadedCustomers.Columns.Single(c => c.Name == "status");
        Assert.Equal(CanonicalDataType.Enumeration, status.Type.CanonicalType);
        Assert.Equal(["active", "suspended"], status.Type.Facets.EnumMembers);

        var tags = reloadedCustomers.Columns.Single(c => c.Name == "tags");
        Assert.Equal(CanonicalDataType.Integer, tags.Type.Facets.ArrayElementType);
        Assert.Equal(MappingPolicy.RequiresExplicitMaskingRule, tags.Type.Policy);

        var reloadedFk = Assert.Single(reloaded.ForeignKeys);
        Assert.Equal("fk_orders_customer", reloadedFk.ConstraintName);
        Assert.Equal("CASCADE", reloadedFk.OnDelete);
        Assert.Equal("customer_id", reloadedFk.Columns[0].ChildColumn);
    }

    [SkippableFact]
    public async Task SaveAsync_bulk_loads_many_columns_via_binary_copy()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();

        const int tableCount = 40;
        const int columnsPerTable = 25;

        var tables = Enumerable.Range(0, tableCount)
            .Select(t => new TableDef
            {
                Name = new QualifiedTableName("public", $"bulk_table_{t}"),
                Kind = TableKind.Table,
                Columns = Enumerable.Range(0, columnsPerTable)
                    .Select(c => new ColumnDef
                    {
                        Name = $"col_{c}",
                        Ordinal = c + 1,
                        Type = new TypeDescriptor
                        {
                            CanonicalType = CanonicalDataType.Text,
                            Native = new NativeTypeSpec { TypeName = "text" },
                            Policy = MappingPolicy.Exact,
                            IsNullable = true
                        }
                    })
                    .ToList()
            })
            .ToList();

        var snapshot = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, tables, [], []);

        var stopwatch = Stopwatch.StartNew();
        var snapshotId = await fixture.Snapshots.SaveAsync(snapshot);
        stopwatch.Stop();

        var reloaded = await fixture.Snapshots.GetAsync(snapshotId);

        Assert.NotNull(reloaded);
        Assert.Equal(tableCount, reloaded!.Tables.Count);
        Assert.Equal(tableCount * columnsPerTable, reloaded.Tables.Sum(t => t.Columns.Count));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15),
            $"La carga de {tableCount * columnsPerTable} columnas tardó {stopwatch.Elapsed} — revisar que siga usando COPY binario.");
    }

    [SkippableFact]
    public async Task GetLatestIdAsync_returns_the_most_recently_captured_snapshot()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var dataSourceId = await RegisterDataSourceAsync();
        var table = new TableDef
        {
            Name = new QualifiedTableName("public", "t"),
            Kind = TableKind.Table,
            Columns =
            [
                new ColumnDef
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
                }
            ]
        };

        var first = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow.AddMinutes(-10), [table], [], []);
        var second = SchemaSnapshot.Create(dataSourceId, "PostgreSQL 16.4", DateTimeOffset.UtcNow, [table], [], []);

        await fixture.Snapshots.SaveAsync(first);
        var secondId = await fixture.Snapshots.SaveAsync(second);

        Assert.Equal(secondId, await fixture.Snapshots.GetLatestIdAsync(dataSourceId));
    }

    private async Task<Guid> RegisterDataSourceAsync()
    {
        var id = Guid.NewGuid();
        var secret = new SecretReference(fixture.SecretStore.Protect(new DataSourceCredential("scout_ro", "s3cr3t")));
        var source = DataSource.Register(
            id, $"snap-src-{id:N}", DatabaseEngine.PostgreSql,
            new ConnectionDescriptor("legacy-erp.internal", 5432, "erp"), secret, DateTimeOffset.UtcNow);

        await fixture.DataSources.AddAsync(source);
        return id;
    }
}
