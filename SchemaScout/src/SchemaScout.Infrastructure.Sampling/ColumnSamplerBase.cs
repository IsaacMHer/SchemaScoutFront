using System.Data.Common;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Mecánica común a los tres dialectos (docs/inference-engine.md §9): apertura de la conexión de
/// solo lectura por llamada (cada <see cref="SampleAsync"/> puede correr en paralelo hasta
/// <c>MaxConcurrentSourceQueries</c>, así que NO se comparte una conexión entre llamadas), dispatch
/// por <see cref="SamplingTier"/>, drenado del resultado acotado por bytes, y degradación con
/// gracia. Solo los cuatro métodos de muestreo por tier son responsabilidad del dialecto concreto
/// (SQL de §9.2); esta clase no sabe de SQL.
/// </summary>
public abstract class ColumnSamplerBase(string connectionString, ColumnSamplerOptions options) : IColumnSampler
{
    protected ColumnSamplerOptions Options { get; } = options;

    protected abstract DbConnection CreateConnection(string connectionString);

    protected abstract Task ApplyReadOnlySessionAsync(DbConnection connection, CancellationToken cancellationToken);

    protected abstract string QuoteIdentifier(string identifier);

    protected abstract Task<ColumnValueSample> SampleChildAsync(DbConnection connection, SampleRequest request, CancellationToken cancellationToken);

    protected abstract Task<ColumnValueSample> SampleParentFullReadAsync(DbConnection connection, SampleRequest request, CancellationToken cancellationToken);

    protected abstract Task<ColumnValueSample> SampleParentHashCoordinatedAsync(DbConnection connection, SampleRequest request, CancellationToken cancellationToken);

    protected abstract Task<ColumnValueSample> SampleParentDegradedAsync(DbConnection connection, SampleRequest request, CancellationToken cancellationToken);

    public async Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Abrir la conexión y fijar la sesión de solo lectura queda FUERA de la degradación: un
        // fallo aquí (credencial inválida, host inalcanzable, red caída) es un problema del run
        // entero, no de esta columna — debe propagar para que IFailureClassifier lo clasifique
        // (transitorio → reintento; permisos → fallo definitivo), igual que hace la introspección
        // de la Fase 1. Solo el muestreo de LA COLUMNA (dentro del try) se degrada con gracia.
        await using var connection = CreateConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ApplyReadOnlySessionAsync(connection, cancellationToken).ConfigureAwait(false);

        try
        {
            return request.Tier switch
            {
                SamplingTier.ChildSample => await SampleChildAsync(connection, request, cancellationToken).ConfigureAwait(false),
                SamplingTier.ParentFullRead => await SampleParentFullReadAsync(connection, request, cancellationToken).ConfigureAwait(false),
                SamplingTier.ParentHashCoordinated => await SampleParentHashCoordinatedAsync(connection, request, cancellationToken).ConfigureAwait(false),
                SamplingTier.ParentDegraded => await SampleParentDegradedAsync(connection, request, cancellationToken).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Tier, "Nivel de muestreo desconocido.")
            };
        }
        catch (OperationCanceledException)
        {
            // Cancelación real (timeout del run o del job): debe propagar, nunca degradarse.
            throw;
        }
        catch (Exception ex) when (IsDegradable(ex))
        {
            // Degradación con gracia (permisos insuficientes sobre ESTA columna, tipo no
            // muestreable, columna/tabla desaparecida de la fuente entre el snapshot y el
            // muestreo, catálogo de estadísticas no accesible): se reporta como muestra vacía de
            // baja potencia y el run continúa. El motor ya trata esto como hipótesis sin evidencia
            // de valores (InferencePipeline.Evaluate), nunca como fallo del run completo.
            return ColumnValueSample.Empty(request.Column, request.Tier);
        }
    }

    private static bool IsDegradable(Exception ex) =>
        ex is DbException or InvalidOperationException or NotSupportedException or FormatException;

    protected string Qualify(ColumnRef column) => $"{QuoteIdentifier(column.Schema)}.{QuoteIdentifier(column.Table)}";

    /// <summary>Semilla determinista por columna para REPEATABLE/PRNG (§9.2): mismo run, mismo slice.</summary>
    protected static int StableSeed(ColumnRef column)
    {
        unchecked
        {
            var hash = 17;
            foreach (var ch in column.ToString())
            {
                hash = hash * 31 + ch;
            }

            return hash;
        }
    }

    protected static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    /// <summary>Ejecuta el comando y drena valores distintos canónicos, acotado por <see cref="ColumnSamplerOptions.MaxBytesPerColumnSample"/>.</summary>
    protected async Task<ColumnValueSample> ExecuteAsync(
        DbCommand command, SampleRequest request, SamplingTier tier, CancellationToken cancellationToken)
    {
        command.CommandTimeout = (int)Options.QueryTimeout.TotalSeconds;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var distinct = new HashSet<string>(StringComparer.Ordinal);
        long observedRows = 0;
        long nullCount = 0;
        long bytes = 0;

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

            if (bytes >= Options.MaxBytesPerColumnSample)
            {
                break;
            }
        }

        if (distinct.Count == 0)
        {
            return ColumnValueSample.Empty(request.Column, tier);
        }

        var nullFraction = observedRows == 0 ? 0.0 : (double)nullCount / observedRows;
        var provenance = new SampleProvenance(tier, observedRows, nullFraction);

        return new ColumnValueSample(request.Column, distinct.ToArray(), observedRows, nullCount, provenance);
    }
}
