using System.Data.Common;
using MySqlConnector;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Testcontainers.MySql;
using Xunit;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

public sealed class MySqlSamplingFixture : SamplingFixture
{
    private MySqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.MySql;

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

    public override string ConnectionString => _container.GetConnectionString();

    protected override DbConnection CreateConnection(string connectionString) => new MySqlConnection(connectionString);

    protected override IColumnSampler CreateSampler(string connectionString, ColumnSamplerOptions options) =>
        new MySqlColumnSampler(connectionString, options);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        // Default de MySQL 8 es 1000: no alcanza para la CTE recursiva de 6000 filas de más abajo.
        "SET SESSION cte_max_recursion_depth = 10000",
        "CREATE TABLE customers (id INT PRIMARY KEY)",
        """
        INSERT INTO customers (id)
        WITH RECURSIVE nums AS (
            SELECT 1 AS n
            UNION ALL
            SELECT n + 1 FROM nums WHERE n < 2000
        )
        SELECT n FROM nums
        """,
        "CREATE TABLE orders (id INT AUTO_INCREMENT PRIMARY KEY, customer_id INT)",
        // ~97% referencian un cliente real (RAND() por fila, sin correlación con el orden físico
        // §2.3); ~3% son huérfanos fuera del rango del padre.
        """
        INSERT INTO orders (customer_id)
        WITH RECURSIVE nums AS (
            SELECT 1 AS n
            UNION ALL
            SELECT n + 1 FROM nums WHERE n < 6000
        )
        SELECT CASE WHEN RAND() < 0.97
                    THEN 1 + FLOOR(RAND() * 2000)
                    ELSE 100000 + n
               END
        FROM nums
        """
    ];
}

public sealed class MySqlSamplingTests(MySqlSamplingFixture fixture) : IClassFixture<MySqlSamplingFixture>
{
    [SkippableFact]
    public async Task Estimated_containment_matches_real_containment_within_the_predicted_margin()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        await using var connection = new MySqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        await SamplingAccuracyAssertions.RunAsync(
            fixture.Sampler,
            new ColumnRef("scout", "orders", "customer_id"),
            new ColumnRef("scout", "customers", "id"),
            connection,
            "orders", "customer_id", "customers", "id");
    }

    [SkippableFact]
    public async Task Sampling_a_column_that_no_longer_exists_degrades_gracefully_instead_of_throwing()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        var sample = await fixture.Sampler.SampleAsync(new SampleRequest(
            new ColumnRef("scout", "no_existe", "tampoco_existe"), SamplingTier.ChildSample, 800, 128));

        Assert.Empty(sample.DistinctValues);
        Assert.True(sample.Provenance.LowPower);
    }
}
