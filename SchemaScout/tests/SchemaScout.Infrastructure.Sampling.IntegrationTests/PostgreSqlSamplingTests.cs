using System.Data.Common;
using Npgsql;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Testcontainers.PostgreSql;
using Xunit;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

public sealed class PostgreSqlSamplingFixture : SamplingFixture
{
    private PostgreSqlContainer _container = null!;

    protected override DatabaseEngine Engine => DatabaseEngine.PostgreSql;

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

    public override string ConnectionString => _container.GetConnectionString();

    protected override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    protected override IColumnSampler CreateSampler(string connectionString, ColumnSamplerOptions options) =>
        new PostgreSqlColumnSampler(connectionString, options);

    protected override IReadOnlyList<string> SeedStatements =>
    [
        "CREATE TABLE customers (id int PRIMARY KEY)",
        "INSERT INTO customers (id) SELECT generate_series(1, 2000)",
        "CREATE TABLE orders (id serial PRIMARY KEY, customer_id int)",
        // ~97% referencian un cliente real (elegido al azar, sin correlación con el orden físico
        // de inserción — el punto exacto que §2.3 advierte que hay que evitar); ~3% son huérfanos
        // fuera del rango del padre. containment/Jaccard reales se miden, no se asumen.
        """
        INSERT INTO orders (customer_id)
        SELECT CASE WHEN random() < 0.97
                    THEN 1 + floor(random() * 2000)::int
                    ELSE 100000 + n
               END
        FROM generate_series(1, 6000) AS n
        """,
        "ANALYZE"
    ];
}

public sealed class PostgreSqlSamplingTests(PostgreSqlSamplingFixture fixture) : IClassFixture<PostgreSqlSamplingFixture>
{
    [SkippableFact]
    public async Task Estimated_containment_matches_real_containment_within_the_predicted_margin()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        await SamplingAccuracyAssertions.RunAsync(
            fixture.Sampler,
            new ColumnRef("public", "orders", "customer_id"),
            new ColumnRef("public", "customers", "id"),
            connection,
            "orders", "customer_id", "customers", "id");
    }

    [SkippableFact]
    public async Task Sampling_a_column_that_no_longer_exists_degrades_gracefully_instead_of_throwing()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);

        // Columna/tabla inexistente: simula una deriva snapshot↔réplica (§9.4) o un tipo no
        // muestreable. El adaptador debe reportar una muestra vacía de baja potencia, nunca
        // lanzar y tumbar el run completo.
        var sample = await fixture.Sampler.SampleAsync(new SampleRequest(
            new ColumnRef("public", "no_existe", "tampoco_existe"), SamplingTier.ChildSample, 800, 128));

        Assert.Empty(sample.DistinctValues);
        Assert.True(sample.Provenance.LowPower);
    }
}
