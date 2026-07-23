using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Ports;

/// <summary>
/// Motor de inferencia de relaciones no declaradas. Opera sobre un snapshot ya capturado; el
/// acceso muestreado a valores se resuelve internamente vía la <see cref="IColumnSamplerFactory"/>
/// inyectada en la implementación (el sampler no viaja por este contrato). Produce hipótesis con
/// evidencia desglosada por señal; nunca confirma relaciones: la confirmación es siempre humana
/// (ADR-007). Ver <c>docs/inference-engine.md</c> para el diseño del pipeline.
/// </summary>
public interface IRelationshipInferenceEngine
{
    /// <summary>
    /// Ejecuta el pipeline completo: (1) generación de candidatos por blocking acotada por los
    /// topes de <paramref name="options"/> — nunca el producto cartesiano; (2) poda por
    /// cardinalidad con datos del snapshot (coste cero); (3) estimación de superposición vía
    /// firmas sobre muestras (containment del lado hijo como señal dominante); (4) score
    /// compuesto log-odds según los pesos de <paramref name="options"/>. Devuelve el run con las
    /// hipótesis <see cref="RelationshipHypothesis"/> cuyo score supere <c>MinCompositeScore</c>.
    /// Respeta el <see cref="SamplingBudget"/> contra la fuente (ADR-009).
    /// </summary>
    Task<InferenceRun> InferAsync(
        SchemaSnapshot snapshot,
        InferenceOptions options,
        IProgress<InferenceProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-evalúa una hipótesis con una muestra mayor (cuando el revisor pide más evidencia).
    /// Devuelve una hipótesis nueva con evidencia actualizada; la original no se muta.
    /// </summary>
    Task<RelationshipHypothesis> ReevaluateAsync(
        RelationshipHypothesis hypothesis,
        SchemaSnapshot snapshot,
        SamplingBudget budget,
        CancellationToken cancellationToken = default);
}

/// <summary>Opciones del run. Los topes son obligatorios y con defaults seguros (§6.2 arquitectura).</summary>
public sealed record InferenceOptions
{
    /// <summary>Pesos por señal aplicados sobre cada LLR. Default 1.0 (§1.1).</summary>
    public EvidenceWeights Weights { get; init; } = EvidenceWeights.Default;

    /// <summary>Corte inferior de emisión. Deliberadamente bajo (§4): ante la duda, proponer.</summary>
    public double MinCompositeScore { get; init; } = 0.4;

    public SamplingBudget Budget { get; init; } = SamplingBudget.Default;

    /// <summary>Máx. columnas padre candidatas evaluadas por columna hija (default 20).</summary>
    public int MaxParentCandidatesPerColumn { get; init; } = 20;

    /// <summary>Máx. hipótesis emitidas por columna hija (default 5).</summary>
    public int MaxHypothesesPerChildColumn { get; init; } = 5;

    /// <summary>Score a partir del cual se dispara el pase de verificación con k mayor (§2.4).</summary>
    public double VerificationScoreThreshold { get; init; } = 0.85;

    /// <summary>Calibración versionada del scoring (§8.4: cambiarla cambia los scores, es explícito).</summary>
    public ScoringCalibration Calibration { get; init; } = ScoringCalibration.V1;

    /// <summary>Grado de paralelismo del pool de CPU (tokenización, hashing, scoring).</summary>
    public int MaxCpuParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>Semilla del hashing de valores; fija hace el run reproducible bit a bit (§6 determinismo).</summary>
    public int RandomSeed { get; init; } = 0x5C0FF;

    public static InferenceOptions Default { get; } = new();
}

/// <summary>
/// Pesos por señal. La razón entre los caps de cada señal ES la jerarquía; estos pesos escalan
/// cada LLR sin romper la interpretación log-odds (§1.1). Default 1.0.
/// </summary>
public sealed record EvidenceWeights(
    double Name = 1.0,
    double Containment = 1.0,
    double Coverage = 1.0,
    double Cardinality = 1.0,
    double Type = 1.0)
{
    public static EvidenceWeights Default { get; } = new();
}

/// <summary>Progreso incremental de un run (un análisis puede tardar minutos).</summary>
public sealed record InferenceProgress(string Stage, int Completed, int Total, string? Detail = null)
{
    public const string StageCandidateGeneration = "candidate-generation";
    public const string StageSampling = "sampling";
    public const string StageScoring = "scoring";
    public const string StageVerification = "verification";
}
