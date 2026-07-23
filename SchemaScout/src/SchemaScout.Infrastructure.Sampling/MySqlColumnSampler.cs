using System.Data.Common;
using System.Globalization;
using MySqlConnector;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Muestreo de columnas contra MySQL (docs/inference-engine.md §9.2). MySQL no tiene
/// TABLESAMPLE: hija y padre degradado usan N sondas por rango sobre la PK entera
/// (<c>ORDER BY RAND()</c> queda prohibido — full scan + filesort, ADR-009). Sin PK entera de una
/// sola columna, cae a lectura directa acotada. El padre nivel 1 y el nivel 2 (predicado hash) sí
/// son una única consulta, igual que en los otros dos dialectos.
/// </summary>
public sealed class MySqlColumnSampler(string connectionString, ColumnSamplerOptions options)
    : ColumnSamplerBase(connectionString, options)
{
    private static readonly string[] IntegerPrimaryKeyTypes =
        ["tinyint", "smallint", "mediumint", "int", "integer", "bigint"];

    protected override DbConnection CreateConnection(string connectionString) => new MySqlConnection(connectionString);

    protected override async Task ApplyReadOnlySessionAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SET SESSION TRANSACTION READ ONLY";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override string QuoteIdentifier(string identifier) => "`" + identifier.Replace("`", "``") + "`";

    protected override Task<ColumnValueSample> SampleChildAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken) =>
        SampleByPkRangesOrFullAsync(connection, request, SamplingTier.ChildSample, Math.Max(1, request.TargetDistinctValues), cancellationToken);

    protected override async Task<ColumnValueSample> SampleParentFullReadAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT DISTINCT CAST({col} AS CHAR) FROM {table} WHERE {col} IS NOT NULL LIMIT {Options.MaxParentFullReadRows}";

        return await ExecuteAsync(command, request, SamplingTier.ParentFullRead, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<ColumnValueSample> SampleParentHashCoordinatedAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT DISTINCT CAST({col} AS CHAR) FROM {table} WHERE {col} IS NOT NULL " +
            $"AND MOD(CRC32({col}), {Options.HashSliceModulus}) < {Options.HashSliceThreshold} " +
            $"LIMIT {Options.MaxParentFullReadRows}";

        var sample = await ExecuteAsync(command, request, SamplingTier.ParentHashCoordinated, cancellationToken).ConfigureAwait(false);
        var fraction = (double)Options.HashSliceThreshold / Options.HashSliceModulus;
        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction } };
    }

    protected override async Task<ColumnValueSample> SampleParentDegradedAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var sample = await SampleByPkRangesOrFullAsync(
            connection, request, SamplingTier.ParentDegraded, Options.MaxParentFullReadRows, cancellationToken).ConfigureAwait(false);

        var rowCount = await EstimateRowCountAsync(connection, request.Column.TableName, cancellationToken).ConfigureAwait(false);
        var fraction = rowCount is > 0 ? Math.Min(1.0, (double)sample.ObservedRows / rowCount.Value) : 1.0;

        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction, LowPower = true } };
    }

    /// <summary>Fallback argumentado de §9.2: N sondas por rango de PK; sin PK entera, lectura directa acotada.</summary>
    private async Task<ColumnValueSample> SampleByPkRangesOrFullAsync(
        DbConnection connection, SampleRequest request, SamplingTier tier, long rowCap, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        var pk = await FindIntegerPrimaryKeyAsync(connection, request.Column.TableName, cancellationToken).ConfigureAwait(false);
        if (pk is null)
        {
            await using var direct = connection.CreateCommand();
            direct.CommandText = $"SELECT CAST({col} AS CHAR) FROM {table} WHERE {col} IS NOT NULL LIMIT {rowCap}";
            return await ExecuteAsync(direct, request, tier, cancellationToken).ConfigureAwait(false);
        }

        var pkCol = QuoteIdentifier(pk);
        var (min, max) = await GetPkRangeAsync(connection, table, pkCol, cancellationToken).ConfigureAwait(false);
        if (min is null || max is null || max <= min)
        {
            await using var direct = connection.CreateCommand();
            direct.CommandText = $"SELECT CAST({col} AS CHAR) FROM {table} WHERE {col} IS NOT NULL LIMIT {rowCap}";
            return await ExecuteAsync(direct, request, tier, cancellationToken).ConfigureAwait(false);
        }

        return await ProbeRangesAsync(connection, request, tier, table, col, pkCol, min.Value, max.Value, rowCap, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ColumnValueSample> ProbeRangesAsync(
        DbConnection connection, SampleRequest request, SamplingTier tier,
        string table, string col, string pkCol, long min, long max, long rowCap, CancellationToken cancellationToken)
    {
        var probes = Options.MySqlPkProbeCount;
        var perProbe = Math.Max(1, (int)Math.Ceiling(rowCap / (double)probes));
        var random = new Random(StableSeed(request.Column));
        var span = max - min;

        var distinct = new HashSet<string>(StringComparer.Ordinal);
        long observedRows = 0;
        long nullCount = 0;
        long bytes = 0;

        for (var i = 0; i < probes && bytes < Options.MaxBytesPerColumnSample; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = min + (long)(random.NextDouble() * span);

            await using var probe = connection.CreateCommand();
            probe.CommandTimeout = (int)Options.QueryTimeout.TotalSeconds;
            probe.CommandText = $"SELECT CAST({col} AS CHAR) FROM {table} WHERE {pkCol} >= @start ORDER BY {pkCol} LIMIT {perProbe}";
            AddParameter(probe, "@start", start);

            await using var reader = await probe.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                observedRows++;

                if (await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
                {
                    nullCount++;
                    continue;
                }

                var canonical = ValueCanonicalizer.Canonicalize(reader.GetValue(0));
                if (distinct.Add(canonical))
                {
                    bytes += canonical.Length;
                }
            }
        }

        if (distinct.Count == 0)
        {
            return ColumnValueSample.Empty(request.Column, tier);
        }

        var nullFraction = observedRows == 0 ? 0.0 : (double)nullCount / observedRows;
        return new ColumnValueSample(request.Column, distinct.ToArray(), observedRows, nullCount, new SampleProvenance(tier, observedRows, nullFraction));
    }

    private static async Task<string?> FindIntegerPrimaryKeyAsync(DbConnection connection, QualifiedTableName table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.COLUMN_NAME, c.DATA_TYPE FROM information_schema.STATISTICS s
            JOIN information_schema.COLUMNS c
              ON c.TABLE_SCHEMA = s.TABLE_SCHEMA AND c.TABLE_NAME = s.TABLE_NAME AND c.COLUMN_NAME = s.COLUMN_NAME
            WHERE s.TABLE_SCHEMA = @schema AND s.TABLE_NAME = @table AND s.INDEX_NAME = 'PRIMARY'
            ORDER BY s.SEQ_IN_INDEX
            """;
        AddParameter(command, "@schema", table.Schema);
        AddParameter(command, "@table", table.Name);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        string? column = null;
        string? dataType = null;
        var count = 0;

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            count++;
            column = reader.GetString(0);
            dataType = reader.GetString(1);
        }

        // Una PK compuesta (count > 1) no es ordenable por un solo rango: se descarta a propósito
        // (§9.2 "PK no ordenable"), no se intenta partir por el primer componente.
        return count == 1 && column is not null && IntegerPrimaryKeyTypes.Contains(dataType) ? column : null;
    }

    /// <summary>MIN/MAX sobre la PK indexada es O(1) (usa el índice), no un scan.</summary>
    private static async Task<(long? Min, long? Max)> GetPkRangeAsync(
        DbConnection connection, string table, string pkCol, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT MIN({pkCol}), MAX({pkCol}) FROM {table}";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            || await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return (null, null);
        }

        var min = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
        var max = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
        return (min, max);
    }

    /// <summary>TABLE_ROWS es la estimación del motor de almacenamiento (exacta solo en MyISAM). Nunca COUNT(*).</summary>
    private static async Task<long?> EstimateRowCountAsync(DbConnection connection, QualifiedTableName table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TABLE_ROWS FROM information_schema.TABLES WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table";
        AddParameter(command, "@schema", table.Schema);
        AddParameter(command, "@table", table.Name);

        try
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is null or DBNull ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }
        catch (DbException)
        {
            return null;
        }
    }
}
