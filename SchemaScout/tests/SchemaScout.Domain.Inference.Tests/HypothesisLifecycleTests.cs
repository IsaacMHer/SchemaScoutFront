using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using Xunit;

namespace SchemaScout.Domain.Inference.Tests;

public sealed class HypothesisLifecycleTests
{
    [Fact]
    public void Confirm_and_reject_are_terminal_from_proposed()
    {
        var confirmed = Build();
        confirmed.Confirm();
        Assert.Equal(HypothesisState.Confirmed, confirmed.State);
        Assert.Throws<DomainConflictException>(() => confirmed.Reject());

        var rejected = Build();
        rejected.Reject();
        Assert.Equal(HypothesisState.Rejected, rejected.State);
        Assert.Throws<DomainConflictException>(() => rejected.Confirm());
    }

    [Fact]
    public void Score_is_the_sigmoid_of_the_accumulated_log_odds()
    {
        var breakdown = ScoreBreakdown.Build(-2.94, new[]
        {
            new ScoreContribution(ScoreContribution.SignalName, 2.5, 1.0, "n"),
            new ScoreContribution(ScoreContribution.SignalContainment, 6.0, 1.0, "c")
        });

        Assert.Equal(-2.94 + 2.5 + 6.0, breakdown.TotalLogOdds, precision: 9);
        Assert.Equal(1.0 / (1.0 + Math.Exp(-(breakdown.TotalLogOdds))), breakdown.Score.Value, precision: 9);
    }

    private static RelationshipHypothesis Build()
    {
        var name = new NameSimilarityEvidence(1.0, "cliente", "cliente.id", false, true, 2.5, "match");
        var type = new TypeCompatibilityEvidence(true, false, "Uuid", "Uuid", 0, "ok");
        var card = new CardinalityEvidence(150, 300, 500, true, false, false, 1.5, "ok");
        var evidence = new EvidenceSet(name, type, card, null, null);
        var breakdown = new HypothesisScorer().Score(evidence, EvidenceWeights.Default, ScoringCalibration.V1);
        var classification = new Classification(HypothesisClass.Sospechosa, "sin valores");

        return RelationshipHypothesis.Create(
            Guid.NewGuid(),
            new ColumnRef("dbo", "pedido", "cliente_uuid"),
            new ColumnRef("dbo", "cliente", "cliente_uuid"),
            evidence, breakdown, classification, verificationPassed: false);
    }
}
