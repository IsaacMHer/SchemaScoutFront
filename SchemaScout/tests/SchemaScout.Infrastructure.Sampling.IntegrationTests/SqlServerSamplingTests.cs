using System.Data.Common;
using Microsoft.Data.SqlClient;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Testcontainers.MsSql;
using Xunit;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

public sealed class SqlServerSamplingFixture : SamplingFixture
{
    private const string Database = "scout";
    private MsSqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.SqlServer;

    protected override async Task StartContainerAsync()
    {
        _container = new MsSqlBuilder()
            .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();

        await _container.StartAsync();

        await using var master = new SqlConnection(_container.GetConnectionString());
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText = $"CREATE DATABASE {Database}";
        await command.ExecuteNonQueryAsync();
    }

    protected override Task StopContainerAsync() => _container.DisposeAsync().AsTask();

    public override string ConnectionString =>
        new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = Database }.ConnectionString;

    protected override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    protected override IColumnSampler CreateSampler(string connectionString, ColumnSamplerOptions options) =>
        new SqlServerColumnSampler(connectionString, options);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        "CREATE TABLE dbo.customers (id INT PRIMARY KEY)",
        """
        ;WITH nums AS (
            SELECT 1 AS n
            UNION ALL
            SELECT n + 1 FROM nums WHERE n < 2000
        )
        INSERT INTO dbo.customers (id)
        SELECT n FROM nums
        OPTION (MAXRECURSION 0)
        """,
        "CREATE TABLE dbo.orders (id INT IDENTITY(1,1) PRIMARY KEY, customer_id INT)",
        // ~97% referencian un cliente real (NEWID() por fila, sin correlación con el orden físico
        // §2.3); ~3% son huérfanos fuera del rango del padre.
        """
        ;WITH nums AS (
            SELECT 1 AS n
            UNION ALL
            SELECT n + 1 FROM nums WHERE n < 6000
        )
        INSERT INTO dbo.orders (customer_id)
        SELECT CASE WHEN ABS(CHECKSUM(NEWID())) % 100 < 97
                    THEN 1 + ABS(CHECKSUM(NEWID())) % 2000
                    ELSE 100000 + n
               END
        FROM nums
        OPTION (MAXRECURSION 0)
        """
    ];
}

public sealed class SqlServerSamplingTests(SqlServerSamplingFixture fixture) : IClassFixture<SqlServerSamplingFixture>
{
    [SkippableFact]
    public async Task Estimated_containment_matches_real_containment_within_the_predicted_margin()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        await SamplingAccuracyAssertions.RunAsync(
            fixture.Sampler,
            new ColumnRef("dbo", "orders", "customer_id"),
            new ColumnRef("dbo", "customers", "id"),
            connection,
            "dbo.orders", "customer_id", "dbo.customers", "id");
    }

    [SkippableFact]
    public async Task Sampling_a_column_that_no_longer_exists_degrades_gracefully_instead_of_throwing()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var sample = await fixture.Sampler.SampleAsync(new SampleRequest(
            new ColumnRef("dbo", "no_existe", "tampoco_existe"), SamplingTier.ChildSample, 800, 128));

        Assert.Empty(sample.DistinctValues);
        Assert.True(sample.Provenance.LowPower);
    }
}
