using System.Data.Common;
using System.Globalization;
using Npgsql;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Muestreo de columnas contra PostgreSQL (docs/inference-engine.md §9.2). Hija:
/// <c>TABLESAMPLE SYSTEM</c> con guardia de tabla pequeña. Padre nivel 1: lectura completa
/// acotada. Nivel 2: predicado hash sobre <c>hashtext</c>. Nivel 3: block-sampling con
/// <c>ParentReadFraction</c> reportado.
/// </summary>
public sealed class PostgreSqlColumnSampler(string connectionString, ColumnSamplerOptions options)
    : ColumnSamplerBase(connectionString, options)
{
    protected override DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    protected override async Task ApplyReadOnlySessionAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SET default_transaction_read_only = on";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override string QuoteIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    protected override async Task<ColumnValueSample> SampleChildAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var rowCount = await EstimateRowCountAsync(connection, request.Column.TableName, cancellationToken).ConfigureAwait(false);
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);
        var cap = Math.Max(1, request.TargetDistinctValues);

        await using var command = connection.CreateCommand();
        command.CommandText = rowCount is null or <= 0 || rowCount <= Options.TableSampleMinRowsGuard
            ? $"SELECT {col}::text FROM {table} WHERE {col} IS NOT NULL LIMIT {cap}"
            : BuildTableSampleQuery(table, col, PercentFor(cap, rowCount.Value), StableSeed(request.Column), cap);

        return await ExecuteAsync(command, request, SamplingTier.ChildSample, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<ColumnValueSample> SampleParentFullReadAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT DISTINCT {col}::text FROM {table} WHERE {col} IS NOT NULL LIMIT {Options.MaxParentFullReadRows}";

        return await ExecuteAsync(command, request, SamplingTier.ParentFullRead, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<ColumnValueSample> SampleParentHashCoordinatedAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT DISTINCT {col}::text FROM {table} WHERE {col} IS NOT NULL " +
            $"AND abs(hashtext({col}::text)) % {Options.HashSliceModulus} < {Options.HashSliceThreshold} " +
            $"LIMIT {Options.MaxParentFullReadRows}";

        var sample = await ExecuteAsync(command, request, SamplingTier.ParentHashCoordinated, cancellationToken).ConfigureAwait(false);
        return WithSliceFraction(sample);
    }

    protected override async Task<ColumnValueSample> SampleParentDegradedAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var rowCount = await EstimateRowCountAsync(connection, request.Column.TableName, cancellationToken).ConfigureAwait(false);
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);
        var cap = Options.MaxParentFullReadRows;

        double fraction = 1.0;
        await using var command = connection.CreateCommand();

        if (rowCount is > 0 && rowCount > cap)
        {
            var percent = PercentFor(cap, rowCount.Value);
            fraction = percent / 100.0;
            command.CommandText = BuildTableSampleQuery(table, col, percent, StableSeed(request.Column), cap);
        }
        else
        {
            command.CommandText = $"SELECT {col}::text FROM {table} WHERE {col} IS NOT NULL LIMIT {cap}";
        }

        var sample = await ExecuteAsync(command, request, SamplingTier.ParentDegraded, cancellationToken).ConfigureAwait(false);
        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction, LowPower = true } };
    }

    /// <summary>
    /// <c>reltuples</c> (último ANALYZE; -1 = nunca analizada, se reporta null). Nunca ejecuta
    /// COUNT(*) — el mismo principio que la introspección (riesgo R4).
    /// </summary>
    private async Task<long?> EstimateRowCountAsync(DbConnection connection, QualifiedTableName table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT reltuples::bigint FROM pg_class WHERE oid = to_regclass(format('%I.%I', @schema, @table))";
        AddParameter(command, "@schema", table.Schema);
        AddParameter(command, "@table", table.Name);

        try
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is null or DBNull)
            {
                return null;
            }

            var estimate = Convert.ToInt64(result, CultureInfo.InvariantCulture);
            return estimate < 0 ? null : estimate;
        }
        catch (DbException)
        {
            return null;
        }
    }

    private static string BuildTableSampleQuery(string table, string col, double percent, int seed, long cap) =>
        $"SELECT {col}::text FROM {table} TABLESAMPLE SYSTEM ({percent.ToString(CultureInfo.InvariantCulture)}) " +
        $"REPEATABLE ({seed}) WHERE {col} IS NOT NULL LIMIT {cap}";

    private static double PercentFor(long targetRows, long rowCountEstimate) =>
        Math.Clamp(100.0 * targetRows / rowCountEstimate, 0.01, 100.0);

    private ColumnValueSample WithSliceFraction(ColumnValueSample sample)
    {
        var fraction = (double)Options.HashSliceThreshold / Options.HashSliceModulus;
        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction } };
    }
}
