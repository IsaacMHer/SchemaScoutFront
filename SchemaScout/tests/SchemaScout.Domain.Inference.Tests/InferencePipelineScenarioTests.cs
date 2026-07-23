using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Pipeline;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Inference.Tests.Support;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.Inference.Tests;

/// <summary>
/// Escenarios de extremo a extremo del motor sobre datasets sintéticos. Cubren los tres casos
/// pedidos (relación obvia, falso positivo por nombres parecidos sin superposición, relación real
/// con nombres completamente distintos) más los tres ejemplos numéricos del diseño (§1.6).
/// </summary>
public sealed class InferencePipelineScenarioTests
{
    private static InferencePipeline PipelineFor(InMemoryColumnSampler sampler) => new(sampler);

    private static RelationshipHypothesis? Find(InferenceRun run, string childColumn, string parentTable, string parentColumn) =>
        run.Hypotheses.FirstOrDefault(h =>
            h.ChildColumn.Column == childColumn &&
            h.ParentColumn.Table == parentTable &&
            h.ParentColumn.Column == parentColumn);

    private static double Llr(RelationshipHypothesis hypothesis, string signal) =>
        hypothesis.Breakdown.Contributions.First(c => c.Signal == signal).WeightedLlr;

    // --- 1. Relación obvia: FK limpia sobre UUID, nombres coincidentes, containment total -------

    [Fact]
    public async Task Obvious_relationship_over_uuid_is_confirmed_by_evidence()
    {
        var (snapshot, sampler) = new SyntheticSchema()
            .Table("cliente", rowCount: 300)
                .Column("cliente_uuid", CanonicalDataType.Uuid, Values.Codes("u", 300), primaryKey: true)
                .Column("nombre", CanonicalDataType.Text, Values.Codes("n", 300))
                .Add()
            .Table("pedido", rowCount: 500)
                .Column("pedido_id", CanonicalDataType.Uuid, Values.Codes("p", 500), primaryKey: true)
                .Column("cliente_uuid", CanonicalDataType.Uuid, Values.Codes("u", 150))
                .Add()
            .Build();

        var run = await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default);

        var hypothesis = Find(run, "cliente_uuid", "cliente", "cliente_uuid");
        Assert.NotNull(hypothesis);
        Assert.Equal(HypothesisClass.Confirmada, hypothesis!.Class);
        Assert.True(hypothesis.VerificationPassed);
        Assert.True(hypothesis.Score.Value >= 0.9, $"score fue {hypothesis.Score.Value}");

        // El desglose explica el POR QUÉ: nombre y containment ambos aportan a favor.
        Assert.True(Llr(hypothesis, ScoreContribution.SignalName) > 0);
        Assert.True(Llr(hypothesis, ScoreContribution.SignalContainment) > 0);
        Assert.Equal(HypothesisState.Proposed, hypothesis.State); // nunca se auto-confirma (ADR-007)
    }

    // --- 2. Falso positivo: nombres muy parecidos pero SIN superposición de valores -------------

    [Fact]
    public async Task Similar_names_without_value_overlap_are_discarded()
    {
        var (snapshot, sampler) = new SyntheticSchema()
            .Table("cliente", rowCount: 300)
                .Column("id", CanonicalDataType.Uuid, Values.Codes("c", 300), primaryKey: true)
                .Add()
            .Table("factura", rowCount: 400)
                .Column("factura_id", CanonicalDataType.Uuid, Values.Codes("f", 400), primaryKey: true)
                // Nombre calcado al de una FK a cliente, pero valores de un universo disjunto.
                .Column("cliente_id", CanonicalDataType.Uuid, Values.Codes("x", 200))
                .Add()
            .Build();

        // Emitimos incluso por debajo del umbral para poder inspeccionar el descarte y su desglose.
        var options = InferenceOptions.Default with { MinCompositeScore = 0.0 };
        var run = await PipelineFor(sampler).InferAsync(snapshot, options);

        var hypothesis = Find(run, "cliente_id", "cliente", "id");
        Assert.NotNull(hypothesis);

        // El nombre empuja fuerte a favor...
        Assert.True(Llr(hypothesis!, ScoreContribution.SignalName) > 0);
        // ...pero la evidencia de valores lo anula: containment concluyente EN CONTRA.
        Assert.True(Llr(hypothesis, ScoreContribution.SignalContainment) < 0);
        Assert.Equal(HypothesisClass.Descartada, hypothesis.Class);
        Assert.True(hypothesis.Score.Value < 0.4, $"score fue {hypothesis.Score.Value}");
    }

    // --- 3. Relación real con nombres COMPLETAMENTE distintos, detectada por los valores ---------

    [Fact]
    public async Task Real_relationship_with_unrelated_names_is_found_via_values()
    {
        var (snapshot, sampler) = new SyntheticSchema()
            .Table("cat_maestro", rowCount: 250)
                .Column("clave", CanonicalDataType.Text, Values.Codes("k", 250), primaryKey: true)
                .Column("descripcion", CanonicalDataType.Text, Values.Codes("d", 250))
                .Add()
            .Table("t_movim", rowCount: 600)
                .Column("row_id", CanonicalDataType.Uuid, Values.Codes("r", 600), primaryKey: true)
                // Nombre opaco sin relación léxica con cat_maestro.clave; los valores sí incluyen.
                .Column("f_ref_07", CanonicalDataType.Text, Values.Codes("k", 120))
                .Add()
            .Build();

        var run = await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default);

        var hypothesis = Find(run, "f_ref_07", "cat_maestro", "clave");
        Assert.NotNull(hypothesis);

        // El nombre NO ayuda (o resta); la propuesta se sostiene solo sobre los valores.
        Assert.True(Llr(hypothesis!, ScoreContribution.SignalName) <= 0);
        Assert.True(Llr(hypothesis, ScoreContribution.SignalContainment) > 0);
        Assert.True((int)hypothesis.Class >= (int)HypothesisClass.Probable);
        Assert.True(hypothesis.Score.Value >= 0.7, $"score fue {hypothesis.Score.Value}");
    }

    // --- Ejemplo 2 del diseño (§1.6): FK real en régimen denso → Probable, no Confirmada ---------

    [Fact]
    public async Task Dense_integer_foreign_key_stays_probable_not_confirmed()
    {
        var (snapshot, sampler) = new SyntheticSchema()
            .Table("clientes", rowCount: 5000)
                .Column("id", CanonicalDataType.Integer, Values.Ints(1, 5000), primaryKey: true)
                .Add()
            .Table("pedidos", rowCount: 8000)
                .Column("pedido_id", CanonicalDataType.Integer, Values.Ints(1, 8000), primaryKey: true, autoIncrement: true)
                .Column("id_cliente", CanonicalDataType.Integer, Values.Ints(1, 4300))
                .Add()
            .Build();

        var run = await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default);

        var hypothesis = Find(run, "id_cliente", "clientes", "id");
        Assert.NotNull(hypothesis);
        Assert.Equal(HypothesisClass.Probable, hypothesis!.Class);

        // El containment es alto pero se deflacta a ~0 por p₀ (ids densos): la certeza la da el humano.
        Assert.True(Llr(hypothesis, ScoreContribution.SignalContainment) < 0.5);
        Assert.True(Llr(hypothesis, ScoreContribution.SignalName) > 0);
        // No llega a Confirmada porque los valores no discriminan entre padres densos del mismo tamaño.
        Assert.True(hypothesis.Score.Value is >= 0.7 and < 0.9);
    }

    // --- Ejemplo 3 del diseño (§1.6): la trampa del status → Descartada --------------------------

    [Fact]
    public async Task Status_trap_is_discarded_despite_full_containment()
    {
        var (snapshot, sampler) = new SyntheticSchema()
            .Table("clientes", rowCount: 5000)
                .Column("id", CanonicalDataType.Integer, Values.Ints(1, 5000), primaryKey: true)
                .Add()
            .Table("venta", rowCount: 10000)
                .Column("venta_id", CanonicalDataType.Integer, Values.Ints(1, 10000), primaryKey: true, autoIncrement: true)
                .Column("status", CanonicalDataType.Integer, Values.Ints(1, 5))
                .Add()
            .Build();

        var options = InferenceOptions.Default with { MinCompositeScore = 0.0 };
        var run = await PipelineFor(sampler).InferAsync(snapshot, options);

        var hypothesis = Find(run, "status", "clientes", "id");
        Assert.NotNull(hypothesis);
        Assert.Equal(HypothesisClass.Descartada, hypothesis!.Class);
        // containment 1.0 pero descuento(p₀)=0 → contribución nula; el par no sube.
        Assert.True(Llr(hypothesis, ScoreContribution.SignalContainment) <= 0.0);
        Assert.True(hypothesis.Score.Value < 0.4);
    }

    // --- Propiedades transversales del motor -----------------------------------------------------

    [Fact]
    public async Task Score_breakdown_is_persisted_per_signal_and_reconstructs_the_total()
    {
        var (snapshot, sampler) = BuildObvious();
        var run = await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default);
        var hypothesis = Find(run, "cliente_uuid", "cliente", "cliente_uuid")!;

        var breakdown = hypothesis.Breakdown;
        var signals = breakdown.Contributions.Select(c => c.Signal).ToHashSet();
        Assert.Contains(ScoreContribution.SignalName, signals);
        Assert.Contains(ScoreContribution.SignalType, signals);
        Assert.Contains(ScoreContribution.SignalCardinality, signals);
        Assert.Contains(ScoreContribution.SignalContainment, signals);
        Assert.Contains(ScoreContribution.SignalCoverage, signals);

        // El total es exactamente β₀ + Σ contribuciones ponderadas (log-odds), y su sigmoide el score.
        var expectedLogOdds = breakdown.BaseLogOdds + breakdown.Contributions.Sum(c => c.WeightedLlr);
        Assert.Equal(expectedLogOdds, breakdown.TotalLogOdds, precision: 9);
        Assert.Equal(ConfidenceScore.FromLogOdds(expectedLogOdds).Value, breakdown.Score.Value, precision: 9);

        // Cada contribución trae su explicación legible (el POR QUÉ).
        Assert.All(breakdown.Contributions, c => Assert.False(string.IsNullOrWhiteSpace(c.Rationale)));
    }

    [Fact]
    public async Task Run_is_deterministic_for_the_same_snapshot_and_options()
    {
        var (snapshot, sampler1) = BuildObvious();
        var (snapshot2, sampler2) = BuildObvious();

        var run1 = await PipelineFor(sampler1).InferAsync(snapshot, InferenceOptions.Default);
        var run2 = await PipelineFor(sampler2).InferAsync(snapshot2, InferenceOptions.Default);

        var scores1 = run1.Hypotheses.Select(h => (h.ChildColumn.ToString(), h.ParentColumn.ToString(), h.Score.Value)).ToArray();
        var scores2 = run2.Hypotheses.Select(h => (h.ChildColumn.ToString(), h.ParentColumn.ToString(), h.Score.Value)).ToArray();

        Assert.Equal(scores1, scores2);
    }

    [Fact]
    public async Task Progress_reports_every_stage()
    {
        var (snapshot, sampler) = BuildObvious();
        var reports = new List<InferenceProgress>();
        var progress = new Progress<InferenceProgress>(reports.Add);

        // Progress<T> despacha al SynchronizationContext; sin él, al thread pool. Esperamos y drenamos.
        await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default, progress);
        await Task.Delay(50);

        var stages = reports.Select(r => r.Stage).ToHashSet();
        Assert.Contains(InferenceProgress.StageCandidateGeneration, stages);
        Assert.Contains(InferenceProgress.StageSampling, stages);
        Assert.Contains(InferenceProgress.StageScoring, stages);
    }

    [Fact]
    public async Task Cancellation_is_observed()
    {
        var (snapshot, sampler) = BuildObvious();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default, null, cts.Token));
    }

    [Fact]
    public async Task Declared_foreign_keys_and_sampling_are_reported_in_stats()
    {
        var (snapshot, sampler) = BuildObvious();
        var run = await PipelineFor(sampler).InferAsync(snapshot, InferenceOptions.Default);

        Assert.True(run.Stats.PairsGenerated > 0);
        Assert.True(run.Stats.ColumnsSampled > 0);
        Assert.True(run.Stats.RowsSampled > 0);
        Assert.Equal(run.Options.Calibration.Version, run.CalibrationVersion);
    }

    private static (SchemaSnapshot Snapshot, InMemoryColumnSampler Sampler) BuildObvious() =>
        new SyntheticSchema()
            .Table("cliente", rowCount: 300)
                .Column("cliente_uuid", CanonicalDataType.Uuid, Values.Codes("u", 300), primaryKey: true)
                .Column("nombre", CanonicalDataType.Text, Values.Codes("n", 300))
                .Add()
            .Table("pedido", rowCount: 500)
                .Column("pedido_id", CanonicalDataType.Uuid, Values.Codes("p", 500), primaryKey: true)
                .Column("cliente_uuid", CanonicalDataType.Uuid, Values.Codes("u", 150))
                .Add()
            .Build();
}
