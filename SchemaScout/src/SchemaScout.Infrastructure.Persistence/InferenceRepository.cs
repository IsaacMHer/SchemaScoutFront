using System.Text.Json;
using Dapper;
using Npgsql;
using NpgsqlTypes;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador Dapper + COPY binario de <see cref="IInferenceRepository"/>. Las hipótesis
/// (potencialmente miles por run, §7 riesgo R7) se cargan vía <see cref="NpgsqlBinaryImporter"/>.
/// </summary>
public sealed class InferenceRepository(NpgsqlDataSource dataSource) : IInferenceRepository
{
    private static readonly JsonSerializerOptions OptionsJsonOptions = new();

    public async Task<Guid> SaveAsync(Guid snapshotId, InferenceRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string insertRunSql = """
            INSERT INTO inference_run (id, snapshot_id, started_at, finished_at, options, status)
            VALUES (@Id, @SnapshotId, @StartedAt, @FinishedAt, @Options::jsonb, 'complete')
            """;

        await connection.ExecuteAsync(new CommandDefinition(insertRunSql, new
        {
            run.Id,
            SnapshotId = snapshotId,
            run.StartedAt,
            FinishedAt = run.CompletedAt,
            Options = JsonSerializer.Serialize(run.Options, OptionsJsonOptions)
        }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        await CopyHypothesesAsync(connection, run.Id, run.Hypotheses, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return run.Id;
    }

    public async Task<InferenceRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var header = await connection.QuerySingleOrDefaultAsync<InferenceRunRow>(new CommandDefinition(
            """
            SELECT ir.id AS "Id", ss.data_source_id AS "SnapshotDataSourceId", ir.started_at AS "StartedAt",
                   ir.finished_at AS "FinishedAt", ir.options::text AS "Options"
            FROM inference_run ir
            JOIN schema_snapshot ss ON ss.id = ir.snapshot_id
            WHERE ir.id = @Id
            """,
            new { Id = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (header is null)
        {
            return null;
        }

        var hypothesisRows = (await connection.QueryAsync<HypothesisRow>(new CommandDefinition(
            """
            SELECT id AS "Id", child_schema AS "ChildSchema", child_table AS "ChildTable", child_columns AS "ChildColumns",
                   parent_schema AS "ParentSchema", parent_table AS "ParentTable", parent_columns AS "ParentColumns",
                   evidence::text AS "Evidence", status AS "Status"
            FROM relationship_hypothesis WHERE run_id = @RunId
            """,
            new { RunId = runId }, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var options = JsonSerializer.Deserialize<InferenceOptions>(header.Options, OptionsJsonOptions)
            ?? throw new InvalidOperationException($"inference_run.options ilegible para el run {runId}.");

        var hypotheses = hypothesisRows.Select(BuildHypothesis).ToList();

        // InferenceRunStats y los InferenceGap no tienen columna en inference_run: son el resumen
        // del run recién completado (útil para el reporte inmediato al usuario), no un hecho de
        // negocio que ReviewHypothesis necesite rehidratar (§5 CQRS-lite). Se devuelven vacíos.
        var stats = new InferenceRunStats(
            ColumnsConsidered: 0,
            ParentCandidates: 0,
            PairsGenerated: 0,
            ColumnsSampled: 0,
            RowsSampled: 0,
            HypothesesEmitted: hypotheses.Count,
            VerifiedHypotheses: hypotheses.Count(h => h.VerificationPassed));

        return new InferenceRun(
            header.Id,
            header.SnapshotDataSourceId,
            header.StartedAt,
            header.FinishedAt ?? header.StartedAt,
            options,
            hypotheses,
            [],
            stats);
    }

    public async Task UpdateHypothesisStatusAsync(
        Guid hypothesisId,
        HypothesisState newState,
        string reviewedBy,
        string? reviewNote = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewedBy);

        const string sql = """
            UPDATE relationship_hypothesis
            SET status = @Status, reviewed_by = @ReviewedBy, reviewed_at = now(), review_note = @ReviewNote
            WHERE id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            Id = hypothesisId,
            Status = ToStatusString(newState),
            ReviewedBy = reviewedBy,
            ReviewNote = reviewNote
        }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (rows == 0)
        {
            throw new KeyNotFoundException($"La hipótesis {hypothesisId} no existe.");
        }
    }

    private static async Task CopyHypothesesAsync(
        NpgsqlConnection connection, Guid runId, IReadOnlyList<RelationshipHypothesis> hypotheses, CancellationToken cancellationToken)
    {
        if (hypotheses.Count == 0)
        {
            return;
        }

        const string copySql = """
            COPY relationship_hypothesis (id, run_id, child_schema, child_table, child_columns, parent_schema, parent_table,
                parent_columns, name_similarity, jaccard_estimate, containment_child, type_compatibility, composite_score,
                evidence, status)
            FROM STDIN (FORMAT BINARY)
            """;

        await using var writer = await connection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false);

        foreach (var hypothesis in hypotheses)
        {
            var envelope = new HypothesisEvidenceEnvelope
            {
                Name = hypothesis.Evidence.Name,
                Type = hypothesis.Evidence.Type,
                Cardinality = hypothesis.Evidence.Cardinality,
                Values = hypothesis.Evidence.Values,
                LowPowerReason = hypothesis.Evidence.LowPowerReason,
                Breakdown = hypothesis.Breakdown,
                Class = hypothesis.Class.ToString(),
                ClassCapReason = hypothesis.ClassCapReason,
                VerificationPassed = hypothesis.VerificationPassed
            };

            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(hypothesis.Id, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(runId, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(hypothesis.ChildColumn.Schema, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(hypothesis.ChildColumn.Table, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(new[] { hypothesis.ChildColumn.Column }, NpgsqlDbType.Array | NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(hypothesis.ParentColumn.Schema, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(hypothesis.ParentColumn.Table, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(new[] { hypothesis.ParentColumn.Column }, NpgsqlDbType.Array | NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync((float)hypothesis.Evidence.Name.Similarity, NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
            await WriteNullableFloatAsync(writer, hypothesis.Evidence.Values?.Jaccard, cancellationToken).ConfigureAwait(false);
            await WriteNullableFloatAsync(writer, hypothesis.Evidence.Values?.ContainmentPoint, cancellationToken).ConfigureAwait(false);
            // type_compatibility no tiene un campo 0..1 propio en TypeCompatibilityEvidence: se
            // persiste su Llr (log-odds de la señal), la representación numérica que sí existe.
            await writer.WriteAsync((float)hypothesis.Evidence.Type.Llr, NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync((float)hypothesis.Score.Value, NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(JsonSerializer.Serialize(envelope, HypothesisEvidenceEnvelope.JsonOptions), NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(ToStatusString(hypothesis.State), NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteNullableFloatAsync(NpgsqlBinaryImporter writer, double? value, CancellationToken cancellationToken)
    {
        if (value.HasValue)
        {
            await writer.WriteAsync((float)value.Value, NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static RelationshipHypothesis BuildHypothesis(HypothesisRow row)
    {
        var envelope = JsonSerializer.Deserialize<HypothesisEvidenceEnvelope>(row.Evidence, HypothesisEvidenceEnvelope.JsonOptions)
            ?? throw new InvalidOperationException($"evidence ilegible para la hipótesis {row.Id}.");

        var evidence = new EvidenceSet(envelope.Name, envelope.Type, envelope.Cardinality, envelope.Values, envelope.LowPowerReason);
        var classification = new Classification(Enum.Parse<HypothesisClass>(envelope.Class, ignoreCase: true), envelope.ClassCapReason);

        var childColumn = new ColumnRef(row.ChildSchema, row.ChildTable, row.ChildColumns[0]);
        var parentColumn = new ColumnRef(row.ParentSchema, row.ParentTable, row.ParentColumns[0]);

        var hypothesis = RelationshipHypothesis.Create(
            row.Id, childColumn, parentColumn, evidence, envelope.Breakdown, classification, envelope.VerificationPassed);

        // Create() siempre nace Proposed (§4.3): se reproduce la transición legal para reflejar el
        // estado persistido — Confirm()/Reject() son exactamente eso desde Proposed.
        switch (ToHypothesisState(row.Status))
        {
            case HypothesisState.Confirmed:
                hypothesis.Confirm();
                break;
            case HypothesisState.Rejected:
                hypothesis.Reject();
                break;
        }

        return hypothesis;
    }

    private static string ToStatusString(HypothesisState state) => state switch
    {
        HypothesisState.Proposed => "proposed",
        HypothesisState.Confirmed => "confirmed",
        HypothesisState.Rejected => "rejected",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
    };

    private static HypothesisState ToHypothesisState(string value) => value switch
    {
        "proposed" => HypothesisState.Proposed,
        "confirmed" => HypothesisState.Confirmed,
        "rejected" => HypothesisState.Rejected,
        _ => throw new InvalidOperationException($"status desconocido en relationship_hypothesis: '{value}'.")
    };

    private sealed class InferenceRunRow
    {
        public Guid Id { get; init; }
        public Guid SnapshotDataSourceId { get; init; }
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public string Options { get; init; } = "{}";
    }

    private sealed class HypothesisRow
    {
        public Guid Id { get; init; }
        public string ChildSchema { get; init; } = string.Empty;
        public string ChildTable { get; init; } = string.Empty;
        public string[] ChildColumns { get; init; } = [];
        public string ParentSchema { get; init; } = string.Empty;
        public string ParentTable { get; init; } = string.Empty;
        public string[] ParentColumns { get; init; } = [];
        public string Evidence { get; init; } = "{}";
        public string Status { get; init; } = "proposed";
    }
}
