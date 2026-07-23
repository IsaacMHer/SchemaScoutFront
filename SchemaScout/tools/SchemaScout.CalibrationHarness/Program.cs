using System.Diagnostics;
using System.Globalization;
using SchemaScout.CalibrationHarness.GroundTruth;
using SchemaScout.CalibrationHarness.Metrics;
using SchemaScout.CalibrationHarness.Sampling;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Pipeline;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Introspection;
using SchemaScout.Infrastructure.TypeMapping;

// =================================================================================================
// Runner de consola del harness de calibración de SchemaScout.
//
// Corre el motor de inferencia de relaciones (InferencePipeline) contra la base legacy sintética
// sembrada por db/seed-legacy-erp-mx.sql y compara las hipótesis emitidas contra las 60 relaciones
// verdaderas de harness.ground_truth_relaciones, reportando precisión/recall/F1 por umbral de score
// — incluidos los tres cortes de clasificación reales del producto (Sospechosa/Probable/Confirmada).
// =================================================================================================

var connectionString = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
    ?? Environment.GetEnvironmentVariable("SCHEMASCOUT_HARNESS_CONNECTION");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine(
        """
        Uso:
          dotnet run --project tools/SchemaScout.CalibrationHarness -- "<connection string>"

        La cadena de conexión también puede venir de la variable de entorno
        SCHEMASCOUT_HARNESS_CONNECTION.

        Antes de correr el harness, siembra la base con:
          psql -d <tu_base> -f db/seed-legacy-erp-mx.sql

        El rol de conexión debe poder leer los esquemas erp_legacy y harness (basta con ser
        el dueño de la base que corrió el seed: el harness no exige la garantía de solo-lectura
        de producción — ADR-006 — porque el mismo rol necesitó permisos de escritura para sembrar).
        """);
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var cancellationToken = cts.Token;

try
{
    var dataSource = new DataSourceRef(Guid.NewGuid(), DatabaseEngine.PostgreSql);
    var secretStore = new StaticSecretStore().Register(dataSource, connectionString);
    var typeMapper = new PostgreSqlTypeMapper();
    var introspector = new PostgreSqlSchemaIntrospector(secretStore, typeMapper);

    Console.WriteLine("Capturando snapshot de erp_legacy...");
    var introspectionOptions = IntrospectionOptions.Default with
    {
        IncludedSchemas = ["erp_legacy"]
    };

    // Nota: no se llama ProbeAsync. Esa verificación (ADR-006) exige que la credencial carezca de
    // permisos de escritura, pero el rol que sembró la base con db/seed-legacy-erp-mx.sql SIEMPRE
    // los tiene. Es la comprobación correcta para una fuente de cliente real, no para este fixture.
    var snapshot = await introspector.CaptureSnapshotAsync(dataSource, introspectionOptions, cancellationToken: cancellationToken)
        .ConfigureAwait(false);

    Console.WriteLine($"  {snapshot.Tables.Count} tablas, {snapshot.Tables.Sum(t => t.Columns.Count)} columnas.");
    if (snapshot.Gaps.Count > 0)
    {
        Console.WriteLine($"  Huecos de catálogo: {string.Join(", ", snapshot.Gaps.Select(g => g.Catalog))}");
    }

    Console.WriteLine("Cargando ground truth (harness.ground_truth_relaciones)...");
    var groundTruthRows = await GroundTruthRepository.LoadAsync(connectionString, cancellationToken).ConfigureAwait(false);
    Console.WriteLine($"  {groundTruthRows.Count} relaciones verdaderas.");

    if (groundTruthRows.Count != 60)
    {
        Console.WriteLine(
            $"  ADVERTENCIA: se esperaban 60 relaciones y se leyeron {groundTruthRows.Count}. " +
            "¿Corriste una versión distinta del seed?");
    }

    var groundTruthSet = groundTruthRows
        .Select(g => (Child: g.Child, Parent: g.Parent))
        .ToHashSet();

    var calibration = ScoringCalibration.V1;
    var options = InferenceOptions.Default with
    {
        // Sin este piso, el pipeline nunca emite candidatos por debajo de 0.4 (el corte de
        // Sospechosa) y el barrido de umbrales no tendría nada que medir por debajo de ese punto.
        MinCompositeScore = 0.0,
        // Con 40 tablas los topes por defecto (20/5) sí podrían recortar candidatos verdaderos;
        // se suben para que el barrido mida el scoring, no el blocking.
        MaxParentCandidatesPerColumn = 50,
        MaxHypothesesPerChildColumn = 1000,
        Calibration = calibration,
        Budget = SamplingBudget.Default with { MaxConcurrentSourceQueries = 8 }
    };

    var samplerFactory = new HarnessColumnSamplerFactory(connectionString);
    var pipeline = new InferencePipeline(samplerFactory);

    var seenStages = new HashSet<string>();
    var progress = new Progress<InferenceProgress>(p =>
    {
        lock (seenStages)
        {
            if (seenStages.Add(p.Stage))
            {
                Console.WriteLine($"  -> {p.Stage}...");
            }
        }
    });

    Console.WriteLine("Corriendo InferencePipeline...");
    var stopwatch = Stopwatch.StartNew();
    var run = await pipeline.InferAsync(snapshot, options, progress, cancellationToken).ConfigureAwait(false);
    stopwatch.Stop();

    Console.WriteLine($"  Listo en {stopwatch.Elapsed.TotalSeconds:F1}s.");
    Console.WriteLine(
        $"  columnas consideradas={run.Stats.ColumnsConsidered}  " +
        $"candidatos a padre={run.Stats.ParentCandidates}  " +
        $"pares generados={run.Stats.PairsGenerated}  " +
        $"columnas muestreadas={run.Stats.ColumnsSampled}  " +
        $"filas leídas={run.Stats.RowsSampled}  " +
        $"hipótesis emitidas={run.Stats.HypothesesEmitted}  " +
        $"verificadas={run.Stats.VerifiedHypotheses}");

    var scoredPairs = new Dictionary<(ColumnRef Child, ColumnRef Parent), double>();
    var classByPair = new Dictionary<(ColumnRef Child, ColumnRef Parent), HypothesisClass>();

    foreach (var hypothesis in run.Hypotheses)
    {
        var key = (hypothesis.ChildColumn, hypothesis.ParentColumn);
        scoredPairs[key] = hypothesis.Score.Value;
        classByPair[key] = hypothesis.Class;
    }

    // --- Relaciones verdaderas que ni siquiera sobrevivieron el blocking (§3 del diseño): esto
    //     acota el recall por arriba, independientemente de cómo se calibre el score. -----------
    var neverCandidate = groundTruthRows.Where(g => !scoredPairs.ContainsKey((g.Child, g.Parent))).ToList();

    Console.WriteLine();
    Console.WriteLine("=== Techo de recall (candidatos generados) ===");
    Console.WriteLine(
        $"{groundTruthRows.Count - neverCandidate.Count}/{groundTruthRows.Count} relaciones verdaderas " +
        "sobrevivieron el blocking y recibieron score.");
    if (neverCandidate.Count > 0)
    {
        Console.WriteLine("Relaciones que NUNCA se generaron como candidato (recall inalcanzable en cualquier umbral):");
        foreach (var g in neverCandidate)
        {
            Console.WriteLine($"  - {g.TablaHija}.{g.ColumnaHija} -> {g.TablaPadre}.{g.ColumnaPadre}  ({g.TipoRelacion})");
        }
    }

    // --- Barrido de umbrales -----------------------------------------------------------------
    var thresholds = ThresholdSweep.DefaultThresholds(
        calibration.DiscardCeiling, calibration.SuspectCeiling, calibration.ProbableCeiling);
    var sweep = ThresholdSweep.Compute(scoredPairs, groundTruthSet, thresholds);

    Console.WriteLine();
    Console.WriteLine("=== Precisión / recall / F1 por umbral de score ===");
    Console.WriteLine($"{"Umbral",7} {"TP",5} {"FP",6} {"FN",5} {"Precisión",10} {"Recall",8} {"F1",8}   Clase");
    foreach (var m in sweep)
    {
        var label = LabelFor(m.Threshold, calibration);

        Console.WriteLine(
            $"{m.Threshold,7:F2} {m.TruePositives,5} {m.FalsePositives,6} {m.FalseNegatives,5} " +
            $"{FormatPercent(m.Precision),10} {m.Recall,8:P1} {FormatPercent(m.F1),8}   {label}");
    }

    var best = sweep.Where(m => m.F1.HasValue).OrderByDescending(m => m.F1).ThenBy(m => m.Threshold).FirstOrDefault();
    if (best is not null)
    {
        Console.WriteLine();
        Console.WriteLine(
            $"Mejor F1: {best.F1:P1} en umbral {best.Threshold:F2} " +
            $"(TP={best.TruePositives}, FP={best.FalsePositives}, FN={best.FalseNegatives}).");
    }

    // --- Distribución por clase real del clasificador (Descartada/Sospechosa/Probable/Confirmada) ---
    Console.WriteLine();
    Console.WriteLine("=== Distribución por clase (HypothesisClassifier) ===");
    Console.WriteLine($"{"Clase",-12} {"Relaciones verdaderas",22} {"Candidatos falsos",18}");
    foreach (var hypothesisClass in Enum.GetValues<HypothesisClass>())
    {
        var trueCount = groundTruthRows.Count(g =>
            classByPair.TryGetValue((g.Child, g.Parent), out var c) && c == hypothesisClass);
        var falseCount = classByPair.Count(kv => kv.Value == hypothesisClass && !groundTruthSet.Contains(kv.Key));
        Console.WriteLine($"{hypothesisClass,-12} {trueCount,22} {falseCount,18}");
    }

    var neverScoredCount = neverCandidate.Count;
    if (neverScoredCount > 0)
    {
        Console.WriteLine($"{"(sin candidato)",-12} {neverScoredCount,22} {"-",18}");
    }

    // --- Top falsos positivos en el corte de emisión real del producto (Sospechosa, 0.4) --------
    const int topN = 10;
    var falsePositivesAtFloor = scoredPairs
        .Where(kv => kv.Value >= calibration.DiscardCeiling && !groundTruthSet.Contains(kv.Key))
        .OrderByDescending(kv => kv.Value)
        .Take(topN)
        .ToList();

    Console.WriteLine();
    Console.WriteLine($"=== Top {topN} falsos positivos con score >= {calibration.DiscardCeiling:F2} (piso de emisión real) ===");
    if (falsePositivesAtFloor.Count == 0)
    {
        Console.WriteLine("  (ninguno)");
    }
    else
    {
        foreach (var (pair, score) in falsePositivesAtFloor)
        {
            var cls = classByPair.GetValueOrDefault(pair);
            Console.WriteLine($"  {score:F3}  [{cls}]  {pair.Child} -> {pair.Parent}");
        }
    }

    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelado.");
    return 130;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static string FormatPercent(double? value) =>
    value is { } v ? v.ToString("P1", CultureInfo.InvariantCulture) : "—";

static string LabelFor(double threshold, ScoringCalibration calibration)
{
    const double epsilon = 1e-9;
    if (Math.Abs(threshold - calibration.DiscardCeiling) < epsilon)
    {
        return "Sospechosa";
    }

    if (Math.Abs(threshold - calibration.SuspectCeiling) < epsilon)
    {
        return "Probable";
    }

    if (Math.Abs(threshold - calibration.ProbableCeiling) < epsilon)
    {
        return "Confirmada";
    }

    return "";
}
