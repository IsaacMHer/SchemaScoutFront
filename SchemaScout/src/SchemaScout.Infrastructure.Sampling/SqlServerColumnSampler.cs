using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Muestreo de columnas contra SQL Server (docs/inference-engine.md §9.2). Mismo diseño que
/// PostgreSQL (<c>TABLESAMPLE SYSTEM</c> + guardia), con dos particularidades: el conteo de
/// TABLESAMPLE es impreciso (muestrea por extents, se pide 1.5× el objetivo) y la sesión de solo
/// lectura se resuelve vía <c>ApplicationIntent=ReadOnly</c> en la cadena de conexión (no hay
/// sentencia T-SQL equivalente a <c>SET TRANSACTION READ ONLY</c> de sesión) — igual que hace el
/// introspector de la Fase 1.
/// </summary>
public sealed class SqlServerColumnSampler(string connectionString, ColumnSamplerOptions options)
    : ColumnSamplerBase(connectionString, options)
{
    private const double TableSampleOverAsk = 1.5;

    protected override DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    protected override Task ApplyReadOnlySessionAsync(DbConnection connection, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    protected override string QuoteIdentifier(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    protected override async Task<ColumnValueSample> SampleChildAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var rowCount = await EstimateRowCountAsync(connection, request.Column.TableName, cancellationToken).ConfigureAwait(false);
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);
        var cap = Math.Max(1, request.TargetDistinctValues);

        await using var command = connection.CreateCommand();
        command.CommandText = rowCount is null or <= 0 || rowCount <= Options.TableSampleMinRowsGuard
            ? $"SELECT TOP ({cap}) CONVERT(nvarchar(max), {col}) FROM {table} WHERE {col} IS NOT NULL"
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
            $"SELECT DISTINCT TOP ({Options.MaxParentFullReadRows}) CONVERT(nvarchar(max), {col}) FROM {table} WHERE {col} IS NOT NULL";

        return await ExecuteAsync(command, request, SamplingTier.ParentFullRead, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task<ColumnValueSample> SampleParentHashCoordinatedAsync(
        DbConnection connection, SampleRequest request, CancellationToken cancellationToken)
    {
        var table = Qualify(request.Column);
        var col = QuoteIdentifier(request.Column.Column);

        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT DISTINCT TOP ({Options.MaxParentFullReadRows}) CONVERT(nvarchar(max), {col}) FROM {table} " +
            $"WHERE {col} IS NOT NULL AND ABS(CHECKSUM({col})) % {Options.HashSliceModulus} < {Options.HashSliceThreshold}";

        var sample = await ExecuteAsync(command, request, SamplingTier.ParentHashCoordinated, cancellationToken).ConfigureAwait(false);
        var fraction = (double)Options.HashSliceThreshold / Options.HashSliceModulus;
        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction } };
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
            command.CommandText = $"SELECT TOP ({cap}) CONVERT(nvarchar(max), {col}) FROM {table} WHERE {col} IS NOT NULL";
        }

        var sample = await ExecuteAsync(command, request, SamplingTier.ParentDegraded, cancellationToken).ConfigureAwait(false);
        return sample with { Provenance = sample.Provenance with { ParentReadFraction = fraction, LowPower = true } };
    }

    /// <summary>
    /// <c>sys.dm_db_partition_stats</c> exige <c>VIEW DATABASE STATE</c>; si falta, degrada a
    /// lectura directa en vez de fallar (mismo criterio que la introspección, ADR-006).
    /// </summary>
    private async Task<long?> EstimateRowCountAsync(DbConnection connection, QualifiedTableName table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT SUM(ps.row_count) FROM sys.dm_db_partition_stats ps
            JOIN sys.tables t ON t.object_id = ps.object_id
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE ps.index_id IN (0, 1) AND s.name = @schema AND t.name = @table
            """;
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

    private static string BuildTableSampleQuery(string table, string col, double percent, int seed, long cap) =>
        $"SELECT TOP ({cap}) CONVERT(nvarchar(max), {col}) FROM {table} " +
        $"TABLESAMPLE SYSTEM ({percent.ToString(CultureInfo.InvariantCulture)} PERCENT) REPEATABLE ({seed}) " +
        $"WHERE {col} IS NOT NULL";

    private static double PercentFor(long targetRows, long rowCountEstimate) =>
        Math.Clamp(100.0 * targetRows * TableSampleOverAsk / rowCountEstimate, 0.01, 100.0);
}
