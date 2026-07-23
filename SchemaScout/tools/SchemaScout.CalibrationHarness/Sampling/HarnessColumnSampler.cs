using Npgsql;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.CalibrationHarness.Sampling;

/// <summary>
/// Muestreador de columnas contra PostgreSQL, con alcance deliberadamente acotado al harness de
/// calibración: siempre hace lectura completa de la columna (sin TABLESAMPLE ni la escalera de
/// muestreo del padre de §2.2 de docs/inference-engine.md). Es correcto porque la base sintética
/// del harness es chica (decenas de miles de filas por tabla como mucho); NO es el adaptador de
/// producción — ese requiere los niveles 2/3 (muestreo coordinado por hash, block-sampling
/// degradado) para no golpear con un full scan una tabla real de millones de filas.
/// </summary>
public sealed class HarnessColumnSampler(string connectionString) : IColumnSampler
{
    // Cota defensiva de memoria: muy por encima de cualquier columna de la base sintética, pero
    // evita un uso accidental de este sampler contra una fuente real y grande.
    private const int MaxDistinctValues = 50_000;

    private readonly string _connectionString = connectionString;

    public async Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken cancellationToken = default)
    {
        var column = request.Column;

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var sql = $"SELECT {Quote(column.Column)}::text AS v FROM {Quote(column.Schema)}.{Quote(column.Table)}";

        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        long observedRows = 0;
        long nullCount = 0;
        var distinct = new HashSet<string>(StringComparer.Ordinal);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            observedRows++;

            if (await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
            {
                nullCount++;
                continue;
            }

            if (distinct.Count < MaxDistinctValues)
            {
                distinct.Add(reader.GetString(0));
            }
        }

        if (distinct.Count == 0)
        {
            return ColumnValueSample.Empty(column, request.Tier);
        }

        var nullFraction = observedRows == 0 ? 0.0 : (double)nullCount / observedRows;
        var provenance = new SampleProvenance(request.Tier, observedRows, nullFraction);

        return new ColumnValueSample(column, distinct.ToArray(), observedRows, nullCount, provenance);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}

/// <summary>Fábrica trivial: todas las columnas del snapshot viven en la misma cadena de conexión.</summary>
public sealed class HarnessColumnSamplerFactory(string connectionString) : IColumnSamplerFactory
{
    private readonly string _connectionString = connectionString;

    public IColumnSampler Create(SchemaSnapshot snapshot) => new HarnessColumnSampler(_connectionString);
}
