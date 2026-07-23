using System.Text.Json;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>
/// Sin Docker: valida que el envoltorio jsonb de <c>relationship_hypothesis.evidence</c>
/// serializa y reconstruye <see cref="ScoreBreakdown"/> con fidelidad — el punto delicado es
/// <see cref="ConfidenceScore"/>, que tiene constructor privado y necesita el converter dedicado.
/// </summary>
public sealed class HypothesisEvidenceEnvelopeTests
{
    [Fact]
    public void Round_trips_the_score_breakdown_including_the_confidence_score()
    {
        var breakdown = ScoreBreakdown.Build(-2.94, new[]
        {
            new ScoreContribution(ScoreContribution.SignalContainment, 4.2, 1.0, "containment alto"),
            new ScoreContribution(ScoreContribution.SignalName, 0.8, 1.0, "convención cve_ / id_")
        });

        var envelope = new HypothesisEvidenceEnvelope
        {
            Name = new NameSimilarityEvidence(0.9, "cliente_id", "id", false, true, 0.8, "match de convención"),
            Type = new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.5, "tipos exactos"),
            Cardinality = new CardinalityEvidence(950, 1000, 950, true, false, false, 1.2, "cardinalidad plausible"),
            Values = new ValueOverlapEvidence(
                0.97, 0.95, 0.99, 0.6, 128, 0.02, 0.6, 4.2, 0.3,
                SampleProvenance.FullRead(950, 0.01), "containment alto"),
            LowPowerReason = null,
            Breakdown = breakdown,
            Class = HypothesisClass.Confirmada.ToString(),
            ClassCapReason = null,
            VerificationPassed = true
        };

        var json = JsonSerializer.Serialize(envelope, HypothesisEvidenceEnvelope.JsonOptions);
        var rebuilt = JsonSerializer.Deserialize<HypothesisEvidenceEnvelope>(json, HypothesisEvidenceEnvelope.JsonOptions);

        Assert.NotNull(rebuilt);
        Assert.Equal(envelope.Name, rebuilt!.Name);
        Assert.Equal(envelope.Type, rebuilt.Type);
        Assert.Equal(envelope.Cardinality, rebuilt.Cardinality);
        Assert.Equal(envelope.Values, rebuilt.Values);
        Assert.Equal(envelope.Class, rebuilt.Class);
        Assert.Equal(envelope.VerificationPassed, rebuilt.VerificationPassed);
        Assert.Equal(envelope.Breakdown.BaseLogOdds, rebuilt.Breakdown.BaseLogOdds);
        Assert.Equal(envelope.Breakdown.Contributions.Count, rebuilt.Breakdown.Contributions.Count);
        Assert.Equal(envelope.Breakdown.Score.LogOdds, rebuilt.Breakdown.Score.LogOdds, precision: 10);
        Assert.Equal(envelope.Breakdown.Score.Value, rebuilt.Breakdown.Score.Value, precision: 10);
    }

    [Fact]
    public void Round_trips_when_value_overlap_evidence_is_absent()
    {
        var breakdown = ScoreBreakdown.Build(-2.94, []);

        var envelope = new HypothesisEvidenceEnvelope
        {
            Name = new NameSimilarityEvidence(0.2, "monto", "id", true, false, -1.0, "sin parecido"),
            Type = new TypeCompatibilityEvidence(true, false, "integer", "integer", 0.0, "tipos exactos"),
            Cardinality = new CardinalityEvidence(0, 0, 0, false, false, false, 0.0, "sin datos"),
            Values = null,
            LowPowerReason = "presupuesto de muestreo agotado",
            Breakdown = breakdown,
            Class = HypothesisClass.Sospechosa.ToString(),
            ClassCapReason = "sin evidencia de valores",
            VerificationPassed = false
        };

        var json = JsonSerializer.Serialize(envelope, HypothesisEvidenceEnvelope.JsonOptions);
        var rebuilt = JsonSerializer.Deserialize<HypothesisEvidenceEnvelope>(json, HypothesisEvidenceEnvelope.JsonOptions);

        Assert.NotNull(rebuilt);
        Assert.Null(rebuilt!.Values);
        Assert.Equal(envelope.LowPowerReason, rebuilt.LowPowerReason);
        Assert.Equal(envelope.ClassCapReason, rebuilt.ClassCapReason);
    }
}
