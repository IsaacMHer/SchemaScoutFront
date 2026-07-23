using System.Collections.Concurrent;
using System.Globalization;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Naming;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Inference.Signals;
using SchemaScout.Domain.Inference.Sketching;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Inference.Pipeline;

/// <summary>
/// Servicio de dominio que implementa <see cref="IRelationshipInferenceEngine"/> según
/// <c>docs/inference-engine.md</c>. Pipeline por etapas: generación de candidatos (blocking) →
/// muestreo acotado por presupuesto (pool de fuente) → scoring paralelo (pool de CPU) →
/// verificación. Dos pools con restricciones opuestas (§6): la presión sobre la base del cliente
/// queda estrictamente acotada por un semáforo de consultas concurrentes y por el presupuesto.
/// </summary>
public sealed class InferencePipeline : IRelationshipInferenceEngine
{
    private readonly IColumnSamplerFactory _samplerFactory;
    private readonly NameNormalizer _normalizer;
    private readonly INameSimilaritySignal _nameSignal;
    private readonly IValueOverlapSignal _valueSignal;
    private readonly ITypeCompatibilitySignal _typeSignal;
    private readonly ICardinalitySignal _cardinalitySignal;
    private readonly HypothesisScorer _scorer;
    private readonly HypothesisClassifier _classifier;
    private readonly TimeProvider _clock;

    public InferencePipeline(
        IColumnSamplerFactory samplerFactory,
        NameNormalizer? normalizer = null,
        INameSimilaritySignal? nameSignal = null,
        IValueOverlapSignal? valueSignal = null,
        ITypeCompatibilitySignal? typeSignal = null,
        ICardinalitySignal? cardinalitySignal = null,
        TimeProvider? clock = null)
    {
        _samplerFactory = samplerFactory ?? throw new ArgumentNullException(nameof(samplerFactory));
        _normalizer = normalizer ?? new NameNormalizer();
        _nameSignal = nameSignal ?? new NameSimilaritySignal(_normalizer);
        _valueSignal = valueSignal ?? new ValueOverlapSignal();
        _typeSignal = typeSignal ?? new TypeCompatibilitySignal();
        _cardinalitySignal = cardinalitySignal ?? new CardinalitySignal();
        _scorer = new HypothesisScorer();
        _classifier = new HypothesisClassifier();
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<InferenceRun> InferAsync(
        SchemaSnapshot snapshot,
        InferenceOptions options,
        IProgress<InferenceProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(options);

        var startedAt = _clock.GetUtcNow();
        var sampler = _samplerFactory.Create(snapshot);

        // Etapa 1-5: generación de candidatos por blocking (etapas gratuitas, coste cero).
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new InferenceProgress(InferenceProgress.StageCandidateGeneration, 0, 1));

        var catalog = ColumnCatalog.Build(snapshot, _normalizer);
        var generator = new CandidateGenerator(_normalizer, _typeSignal);
        var pairs = generator.Generate(catalog, snapshot, options.MaxParentCandidatesPerColumn);

        progress?.Report(new InferenceProgress(
            InferenceProgress.StageCandidateGeneration, 1, 1, $"{pairs.Count} pares candidatos"));

        // Etapa 6: muestreo priorizado y acotado por presupuesto (pool de fuente).
        var budget = new BudgetTracker(options.Budget);
        var (samples, gaps) = await SampleColumnsAsync(
            sampler, catalog, pairs, options, budget, progress, cancellationToken).ConfigureAwait(false);

        // Etapa 7: comparación de firmas + score (pool de CPU, Parallel.ForEachAsync).
        var scored = await ScorePairsAsync(
            pairs, catalog, samples, options, options.Budget.ScreeningSketchSize,
            verificationPassed: false, progress, cancellationToken).ConfigureAwait(false);

        // Emisión: umbral MinCompositeScore + topes por columna hija (orden determinista).
        var emitted = ApplyCaps(scored, options);

        // Etapa 8: pase de verificación (re-muestreo k mayor) para los pares que superan el umbral.
        var verifiedCount = await VerifyAsync(
            emitted, sampler, catalog, samples, options, budget, progress, cancellationToken).ConfigureAwait(false);

        var hypotheses = emitted.Select(e => e.Hypothesis).ToArray();

        var stats = new InferenceRunStats(
            ColumnsConsidered: catalog.Entries.Count,
            ParentCandidates: catalog.ParentCandidates.Count,
            PairsGenerated: pairs.Count,
            ColumnsSampled: samples.Count,
            RowsSampled: budget.RowsSampled,
            HypothesesEmitted: hypotheses.Length,
            VerifiedHypotheses: verifiedCount);

        return new InferenceRun(
            Guid.NewGuid(), snapshot.DataSourceId, startedAt, _clock.GetUtcNow(),
            options, hypotheses, gaps, stats);
    }

    public async Task<RelationshipHypothesis> ReevaluateAsync(
        RelationshipHypothesis hypothesis,
        SchemaSnapshot snapshot,
        SamplingBudget budget,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hypothesis);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(budget);

        var sampler = _samplerFactory.Create(snapshot);
        var catalog = ColumnCatalog.Build(snapshot, _normalizer);
        var options = InferenceOptions.Default with { Budget = budget };

        var childEntry = catalog[hypothesis.ChildColumn];
        var parentEntry = catalog[hypothesis.ParentColumn];
        var pair = new CandidatePair(childEntry, parentEntry, NameMatched: true);

        var tracker = new BudgetTracker(budget);
        var childSample = await SampleOneAsync(
            sampler, childEntry, SamplingTier.ChildSample, budget.VerificationSketchSize,
            options, tracker, cancellationToken).ConfigureAwait(false);
        var parentSample = await SampleOneAsync(
            sampler, parentEntry, ParentTier(parentEntry, budget), budget.VerificationSketchSize,
            options, tracker, cancellationToken).ConfigureAwait(false);

        var samples = new Dictionary<ColumnRef, SampledColumn>();
        if (childSample is not null)
        {
            samples[childEntry.Ref] = childSample;
        }

        if (parentSample is not null)
        {
            samples[parentEntry.Ref] = parentSample;
        }

        var (evidence, breakdown) = Evaluate(pair, samples, options, budget.VerificationSketchSize);
        var verificationPassed = MeetsConfirmationQuality(evidence, options.Calibration);
        var classification = _classifier.Classify(breakdown, evidence, options.Calibration, verificationPassed);

        return RelationshipHypothesis.Create(
            Guid.NewGuid(), childEntry.Ref, parentEntry.Ref, evidence, breakdown, classification, verificationPassed);
    }

    // ---- Muestreo (pool de fuente) --------------------------------------------------------

    private async Task<(IReadOnlyDictionary<ColumnRef, SampledColumn> Samples, IReadOnlyList<InferenceGap> Gaps)>
        SampleColumnsAsync(
            IColumnSampler sampler,
            ColumnCatalog catalog,
            IReadOnlyList<CandidatePair> pairs,
            InferenceOptions options,
            BudgetTracker budget,
            IProgress<InferenceProgress>? progress,
            CancellationToken cancellationToken)
    {
        // Prioridad: primero los padres (compartidos por muchas hijas, desbloquean más pares), luego
        // las hijas. Así, si el presupuesto muere a mitad, maximiza pares con evidencia completa (§6).
        var parentUsage = pairs.GroupBy(p => p.Parent.Ref).ToDictionary(g => g.Key, g => g.Count());
        var childRefs = pairs.Select(p => p.Child.Ref).Distinct();

        var plan = new List<(ColumnEntry Entry, SamplingTier Tier, int Priority)>();
        foreach (var (parentRef, usage) in parentUsage.OrderByDescending(kv => kv.Value))
        {
            plan.Add((catalog[parentRef], ParentTier(catalog[parentRef], options.Budget), usage));
        }

        foreach (var childRef in childRefs)
        {
            plan.Add((catalog[childRef], SamplingTier.ChildSample, 0));
        }

        var samples = new ConcurrentDictionary<ColumnRef, SampledColumn>();
        var gaps = new List<InferenceGap>();
        var toSample = new List<(ColumnEntry Entry, SamplingTier Tier)>();

        // Corte por presupuesto de filas, determinista (según el plan priorizado).
        foreach (var item in plan)
        {
            var estRows = EstimateRows(item.Entry, item.Tier, options.Budget);
            if (budget.TryReserve(estRows))
            {
                toSample.Add((item.Entry, item.Tier));
            }
            else
            {
                gaps.Add(new InferenceGap(item.Entry.Ref, "presupuesto de muestreo agotado"));
            }
        }

        var total = toSample.Count;
        var done = 0;

        // Pool A: Parallel.ForEachAsync acotado por MaxConcurrentSourceQueries (semáforo duro sobre
        // la fuente). El presupuesto protege al cliente igual que filas/bytes (ADR-009).
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.Budget.MaxConcurrentSourceQueries),
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(toSample, parallel, async (item, ct) =>
        {
            var sampled = await SampleOneAsync(
                sampler, item.Entry, item.Tier, options.Budget.ScreeningSketchSize, options, budget, ct)
                .ConfigureAwait(false);

            if (sampled is not null)
            {
                samples[item.Entry.Ref] = sampled;
            }

            var count = Interlocked.Increment(ref done);
            progress?.Report(new InferenceProgress(
                InferenceProgress.StageSampling, count, total, item.Entry.Ref.ToString()));
        }).ConfigureAwait(false);

        return (samples, gaps);
    }

    private async Task<SampledColumn?> SampleOneAsync(
        IColumnSampler sampler,
        ColumnEntry entry,
        SamplingTier tier,
        int sketchSize,
        InferenceOptions options,
        BudgetTracker budget,
        CancellationToken cancellationToken)
    {
        await budget.WaitBeforeQueryAsync(cancellationToken).ConfigureAwait(false);

        var request = new SampleRequest(entry.Ref, tier, options.Budget.TargetSampledRowsPerColumn, sketchSize);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(options.Budget.PerQueryTimeout);

        var sample = await sampler.SampleAsync(request, timeoutCts.Token).ConfigureAwait(false);
        budget.RecordRows(sample.ObservedRows);

        if (sample.DistinctValues.Count == 0)
        {
            return null;
        }

        return SampledColumn.From(sample);
    }

    // ---- Scoring (pool de CPU) ------------------------------------------------------------

    private async Task<IReadOnlyList<ScoredPair>> ScorePairsAsync(
        IReadOnlyList<CandidatePair> pairs,
        ColumnCatalog catalog,
        IReadOnlyDictionary<ColumnRef, SampledColumn> samples,
        InferenceOptions options,
        int sketchSize,
        bool verificationPassed,
        IProgress<InferenceProgress>? progress,
        CancellationToken cancellationToken)
    {
        _ = catalog;
        var results = new ScoredPair?[pairs.Count];
        var done = 0;

        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.MaxCpuParallelism),
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(Enumerable.Range(0, pairs.Count), parallel, (index, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var pair = pairs[index];
            var (evidence, breakdown) = Evaluate(pair, samples, options, sketchSize);

            if (breakdown.Score.Value >= options.MinCompositeScore || evidence.HasEliminatoryFailure)
            {
                var classification = _classifier.Classify(breakdown, evidence, options.Calibration, verificationPassed);

                // No se emiten los descartes por score bajo; sí las hipótesis por encima del umbral.
                if (breakdown.Score.Value >= options.MinCompositeScore)
                {
                    results[index] = new ScoredPair(pair, evidence, breakdown, classification);
                }
            }

            var count = Interlocked.Increment(ref done);
            if (count % 64 == 0 || count == pairs.Count)
            {
                progress?.Report(new InferenceProgress(InferenceProgress.StageScoring, count, pairs.Count));
            }

            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return results.Where(r => r is not null).Select(r => r!).ToArray();
    }

    /// <summary>
    /// Aplica los topes por columna hija de forma determinista (score desc, luego ColumnRef): los
    /// topes NUNCA se aplican por orden de llegada (§6 determinismo bajo paralelismo).
    /// </summary>
    private List<ScoredPair> ApplyCaps(IReadOnlyList<ScoredPair> scored, InferenceOptions options)
    {
        var emitted = new List<ScoredPair>();

        foreach (var group in scored.GroupBy(s => s.Pair.Child.Ref))
        {
            var top = group
                .OrderByDescending(s => s.Breakdown.Score.Value)
                .ThenBy(s => s.Pair.Parent.Ref.ToString(), StringComparer.Ordinal)
                .Take(options.MaxHypothesesPerChildColumn);
            emitted.AddRange(top);
        }

        var ordered = emitted
            .OrderByDescending(s => s.Breakdown.Score.Value)
            .ThenBy(s => s.Pair.Child.Ref.ToString(), StringComparer.Ordinal)
            .ThenBy(s => s.Pair.Parent.Ref.ToString(), StringComparer.Ordinal)
            .Select(s => s.WithHypothesis(RelationshipHypothesis.Create(
                Guid.NewGuid(), s.Pair.Child.Ref, s.Pair.Parent.Ref,
                s.Evidence, s.Breakdown, s.Classification, verificationPassed: false)))
            .ToList();

        return ordered;
    }

    private async Task<int> VerifyAsync(
        List<ScoredPair> emitted,
        IColumnSampler sampler,
        ColumnCatalog catalog,
        IReadOnlyDictionary<ColumnRef, SampledColumn> screeningSamples,
        InferenceOptions options,
        BudgetTracker budget,
        IProgress<InferenceProgress>? progress,
        CancellationToken cancellationToken)
    {
        var toVerify = emitted
            .Where(e => e.Breakdown.Score.Value >= options.VerificationScoreThreshold)
            .ToList();

        if (toVerify.Count == 0)
        {
            return 0;
        }

        progress?.Report(new InferenceProgress(InferenceProgress.StageVerification, 0, toVerify.Count));

        // Re-muestreo con k mayor solo de las columnas implicadas en pares a verificar.
        var columnsToResample = toVerify
            .SelectMany(e => new[] { e.Pair.Child, e.Pair.Parent })
            .Distinct()
            .ToList();

        var verificationSamples = new Dictionary<ColumnRef, SampledColumn>(screeningSamples);
        foreach (var entry in columnsToResample)
        {
            var isParent = toVerify.Any(e => e.Pair.Parent.Ref == entry.Ref);
            var tier = isParent ? ParentTier(entry, options.Budget) : SamplingTier.ChildSample;
            var resample = await SampleOneAsync(
                sampler, entry, tier, options.Budget.VerificationSketchSize, options, budget, cancellationToken)
                .ConfigureAwait(false);

            if (resample is not null)
            {
                verificationSamples[entry.Ref] = resample;
            }
        }

        var verified = 0;
        var index = 0;
        foreach (var scored in toVerify)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (evidence, breakdown) = Evaluate(
                scored.Pair, verificationSamples, options, options.Budget.VerificationSketchSize);
            var passes = MeetsConfirmationQuality(evidence, options.Calibration);
            var classification = _classifier.Classify(breakdown, evidence, options.Calibration, passes);

            var refreshed = RelationshipHypothesis.Create(
                Guid.NewGuid(), scored.Pair.Child.Ref, scored.Pair.Parent.Ref,
                evidence, breakdown, classification, passes);

            // Sustituye la hipótesis de screening por la verificada, conservando el orden.
            var position = emitted.FindIndex(e =>
                e.Pair.Child.Ref == scored.Pair.Child.Ref && e.Pair.Parent.Ref == scored.Pair.Parent.Ref);
            if (position >= 0)
            {
                emitted[position] = emitted[position].WithHypothesis(refreshed);
            }

            if (classification.Class == HypothesisClass.Confirmada)
            {
                verified++;
            }

            progress?.Report(new InferenceProgress(
                InferenceProgress.StageVerification, ++index, toVerify.Count));
        }

        return verified;
    }

    // ---- Evaluación de un par (puro, determinista) ----------------------------------------

    private (EvidenceSet Evidence, ScoreBreakdown Breakdown) Evaluate(
        CandidatePair pair,
        IReadOnlyDictionary<ColumnRef, SampledColumn> samples,
        InferenceOptions options,
        int sketchSize)
    {
        var child = pair.Child;
        var parent = pair.Parent;

        var nameEvidence = _nameSignal.Evaluate(
            new NameSignalInput(child.Ref.Column, parent.Table.Name, parent.Ref.Column),
            options.Calibration);

        var typeEvidence = _typeSignal.Evaluate(new TypeSignalInput(child.Type, parent.Type));

        samples.TryGetValue(child.Ref, out var childSample);
        samples.TryGetValue(parent.Ref, out var parentSample);

        var childDistinct = childSample?.DistinctSampled ?? 0;
        var parentDistinct = parent.IsUnique && parent.RowCountEstimate > 0
            ? parent.RowCountEstimate
            : parentSample?.DistinctSampled ?? 0;
        var childRows = child.RowCountEstimate > 0 ? child.RowCountEstimate : childDistinct;
        var parentRows = parent.RowCountEstimate > 0 ? parent.RowCountEstimate : parentDistinct;

        var cardinalityEvidence = _cardinalitySignal.Evaluate(new CardinalitySignalInput(
            childDistinct, parentDistinct, childRows, parentRows, ChildIsUnique: child.IsUnique));

        ValueOverlapEvidence? valueEvidence = null;
        string? lowPowerReason = null;

        if (childSample is not null && parentSample is not null && childSample.DistinctSampled > 0)
        {
            var chance = new ChanceContainmentInputs(
                child.Type.CanonicalType,
                childSample.Min, childSample.Max,
                parentSample.Min, parentSample.Max,
                Math.Max(parentDistinct, parentSample.DistinctSampled));

            valueEvidence = _valueSignal.Evaluate(new ValueSignalInput(
                childSample.Hashes, parentSample.Hashes,
                childSample.DistinctSampled, parentSample.DistinctSampled,
                parentDistinct, sketchSize, chance,
                childSample.Provenance), options.Calibration);
        }
        else
        {
            lowPowerReason = childSample is null
                ? "columna hija sin muestrear (presupuesto)"
                : "columna padre sin muestrear (presupuesto)";
        }

        var evidence = new EvidenceSet(nameEvidence, typeEvidence, cardinalityEvidence, valueEvidence, lowPowerReason);
        var breakdown = _scorer.Score(evidence, options.Weights, options.Calibration);
        return (evidence, breakdown);
    }

    private static bool MeetsConfirmationQuality(EvidenceSet evidence, ScoringCalibration calibration) =>
        evidence.Values is { } v
        && v.ContainmentLow >= calibration.ConfirmMinContainmentLow
        && v.DEff >= calibration.ConfirmMinDEff
        && v.ChanceContainment <= calibration.ConfirmMaxChanceContainment;

    private static SamplingTier ParentTier(ColumnEntry parent, SamplingBudget budget) =>
        parent.RowCountEstimate <= budget.ParentFullReadRowLimit
            ? SamplingTier.ParentFullRead
            : SamplingTier.ParentDegraded;

    private static long EstimateRows(ColumnEntry entry, SamplingTier tier, SamplingBudget budget) =>
        tier == SamplingTier.ParentFullRead
            ? Math.Min(Math.Max(entry.RowCountEstimate, 1), budget.ParentFullReadRowLimit)
            : Math.Min(
                budget.TargetSampledRowsPerColumn,
                entry.RowCountEstimate > 0 ? entry.RowCountEstimate : budget.TargetSampledRowsPerColumn);
}

/// <summary>Columna ya muestreada y hasheada (firmas en memoria, ADR-004).</summary>
internal sealed record SampledColumn(
    ColumnRef Ref,
    IReadOnlySet<ulong> Hashes,
    int DistinctSampled,
    long ObservedRows,
    long? Min,
    long? Max,
    SampleProvenance Provenance)
{
    private static readonly ValueHasher SharedHasher = new(unchecked((int)0x5C0FFEE));

    public static SampledColumn From(ColumnValueSample sample)
    {
        var hashes = SharedHasher.HashDistinct(sample.DistinctValues);
        long? min = null;
        long? max = null;
        var allNumeric = true;

        foreach (var value in sample.DistinctValues)
        {
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                min = min is null ? n : Math.Min(min.Value, n);
                max = max is null ? n : Math.Max(max.Value, n);
            }
            else
            {
                allNumeric = false;
                break;
            }
        }

        if (!allNumeric)
        {
            min = null;
            max = null;
        }

        return new SampledColumn(
            sample.Column, hashes, sample.DistinctValues.Count, sample.ObservedRows, min, max, sample.Provenance);
    }
}

/// <summary>Par ya evaluado en el screening, con su hipótesis (mutable durante la verificación).</summary>
internal sealed record ScoredPair(
    CandidatePair Pair,
    EvidenceSet Evidence,
    ScoreBreakdown Breakdown,
    Classification Classification)
{
    public RelationshipHypothesis Hypothesis { get; private init; } = null!;

    public ScoredPair WithHypothesis(RelationshipHypothesis hypothesis) => this with { Hypothesis = hypothesis };
}

/// <summary>
/// Contabiliza el presupuesto de la fuente: filas reservadas/leídas y el retardo mínimo entre
/// consultas (QoS). El semáforo de concurrencia lo impone <see cref="ParallelOptions"/> en el pool.
/// </summary>
internal sealed class BudgetTracker(SamplingBudget budget)
{
    private readonly SamplingBudget _budget = budget;
    private readonly object _gate = new();
    private long _reserved;
    private long _rowsSampled;
    private DateTimeOffset _lastQuery = DateTimeOffset.MinValue;

    public long RowsSampled => Interlocked.Read(ref _rowsSampled);

    public bool TryReserve(long rows)
    {
        lock (_gate)
        {
            if (_reserved + rows > _budget.MaxTotalSampledRows)
            {
                return false;
            }

            _reserved += rows;
            return true;
        }
    }

    public void RecordRows(long rows) => Interlocked.Add(ref _rowsSampled, rows);

    public async Task WaitBeforeQueryAsync(CancellationToken cancellationToken)
    {
        if (_budget.MinDelayBetweenQueries <= TimeSpan.Zero)
        {
            return;
        }

        TimeSpan wait;
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastQuery;
            wait = _budget.MinDelayBetweenQueries - elapsed;
            _lastQuery = wait > TimeSpan.Zero ? now + wait : now;
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }
}
