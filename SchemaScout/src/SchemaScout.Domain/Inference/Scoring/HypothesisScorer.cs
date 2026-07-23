using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Inference.Scoring;

/// <summary>
/// Combina la evidencia en un <see cref="ScoreBreakdown"/> bajo el modelo log-odds calibrado
/// (§1.1): <c>score = σ(β₀ + Σ wᵢ·LLRᵢ)</c>. Puro y determinista: el orden de llegada de las
/// señales no afecta al resultado (invariante del agregado <c>InferenceRun</c>, §6).
/// </summary>
public sealed class HypothesisScorer
{
    public ScoreBreakdown Score(EvidenceSet evidence, EvidenceWeights weights, ScoringCalibration calibration)
    {
        var contributions = new List<ScoreContribution>(5)
        {
            new(ScoreContribution.SignalName, evidence.Name.Llr, weights.Name, evidence.Name.Rationale),
            new(ScoreContribution.SignalType, evidence.Type.Llr, weights.Type, evidence.Type.Rationale),
            new(ScoreContribution.SignalCardinality, evidence.Cardinality.Llr, weights.Cardinality, evidence.Cardinality.Rationale)
        };

        if (evidence.Values is { } values)
        {
            contributions.Add(new ScoreContribution(
                ScoreContribution.SignalContainment, values.ContainmentLlr, weights.Containment, values.Rationale));
            contributions.Add(new ScoreContribution(
                ScoreContribution.SignalCoverage, values.CoverageLlr, weights.Coverage,
                $"cobertura del padre r={values.Coverage:F3}"));
        }

        return ScoreBreakdown.Build(calibration.BaseLogOdds, contributions);
    }
}
