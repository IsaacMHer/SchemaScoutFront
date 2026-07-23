namespace SchemaScout.Domain.Inference.Scoring;

/// <summary>
/// Calibración del modelo de scoring, versionada y persistida (§8.4). Cambiarla cambia los
/// scores de todo run futuro: por eso es un registro explícito con versión, nunca constantes
/// dispersas en el código (mismo razonamiento que <c>scheme_version</c> en masking, riesgo R11).
/// Todos los valores por defecto son los de <c>docs/inference-engine.md</c> §1 y §4.
/// </summary>
public sealed record ScoringCalibration
{
    public required string Version { get; init; }

    /// <summary>β₀ = ln(π/(1−π)) con π = tasa base de FK entre pares que pasan el blocking (§1.1).</summary>
    public double BaseLogOdds { get; init; } = -2.94;

    /// <summary>Cap de la señal de containment: ninguna señal aislada supera odds 400:1 (§1.4).</summary>
    public double ContainmentCap { get; init; } = 6.0;

    /// <summary>p₁ = P(valor contenido | FK real): las FK legacy reales tienen ~3% de huérfanos (§1.4).</summary>
    public double ContainedGivenForeignKey { get; init; } = 0.97;

    /// <summary>Evidencia plena de containment requiere ≥ 12 valores distintos testeados (§1.4).</summary>
    public int FullEvidenceDistinct { get; init; } = 12;

    // Cortes de clasificación (§4). No son puntos arbitrarios: cada corte está donde cambia la
    // combinación mínima de evidencia capaz de alcanzarlo.
    public double DiscardCeiling { get; init; } = 0.4;
    public double SuspectCeiling { get; init; } = 0.7;
    public double ProbableCeiling { get; init; } = 0.9;

    // Requisitos cualitativos adicionales para la clase Confirmada (§4): el régimen denso queda
    // excluido a propósito (p₀ ≤ 0.5) y se exige evidencia realmente discriminante.
    public double ConfirmMinContainmentLow { get; init; } = 0.95;
    public int ConfirmMinDEff { get; init; } = 100;
    public double ConfirmMaxChanceContainment { get; init; } = 0.5;

    /// <summary>Calibración de referencia (§1.6 usa β₀ = −2.94).</summary>
    public static ScoringCalibration V1 { get; } = new() { Version = "scoring-v1" };
}
