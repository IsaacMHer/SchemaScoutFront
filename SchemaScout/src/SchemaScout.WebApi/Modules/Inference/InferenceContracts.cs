using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.WebApi.Modules.Common;

namespace SchemaScout.WebApi.Modules.Inference;

public sealed record InferenceRunSummaryResponse(
    Guid Id, Guid SnapshotId, Guid DataSourceId, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    string Status, long ProposedCount, long ConfirmedCount, long RejectedCount)
{
    public static InferenceRunSummaryResponse From(InferenceRunSummaryRow row) => new(
        row.Id, row.SnapshotId, row.DataSourceId, row.StartedAt.AsUtcOffset(), row.FinishedAt.AsUtcOffset(),
        row.Status, row.ProposedCount, row.ConfirmedCount, row.RejectedCount);
}

public sealed record HypothesisSummaryResponse(
    Guid Id, string ChildSchema, string ChildTable, string[] ChildColumns,
    string ParentSchema, string ParentTable, string[] ParentColumns,
    float NameSimilarity, float? JaccardEstimate, float? ContainmentChild, float TypeCompatibility,
    float CompositeScore, string Status, string? ReviewedBy, DateTimeOffset? ReviewedAt, string? ReviewNote)
{
    public static HypothesisSummaryResponse From(HypothesisSummaryRow row) => new(
        row.Id, row.ChildSchema, row.ChildTable, row.ChildColumns, row.ParentSchema, row.ParentTable, row.ParentColumns,
        row.NameSimilarity, row.JaccardEstimate, row.ContainmentChild, row.TypeCompatibility, row.CompositeScore,
        row.Status, row.ReviewedBy, row.ReviewedAt.AsUtcOffset(), row.ReviewNote);
}

public sealed record GraphNodeResponse(string SchemaName, string TableName, int Depth)
{
    public static GraphNodeResponse From(GraphNode node) => new(node.SchemaName, node.TableName, node.Depth);
}

public sealed record GraphEdgeResponse(
    Guid Id, string ChildSchema, string ChildTable, string[] ChildColumns,
    string ParentSchema, string ParentTable, string[] ParentColumns, float CompositeScore, string Status)
{
    public static GraphEdgeResponse From(GraphEdge edge) => new(
        edge.Id, edge.ChildSchema, edge.ChildTable, edge.ChildColumns, edge.ParentSchema, edge.ParentTable,
        edge.ParentColumns, edge.CompositeScore, edge.Status);
}

public sealed record GraphResponse(IReadOnlyList<GraphNodeResponse> Nodes, IReadOnlyList<GraphEdgeResponse> Edges)
{
    public static GraphResponse From(GraphResult result) => new(
        result.Nodes.Select(GraphNodeResponse.From).ToList(), result.Edges.Select(GraphEdgeResponse.From).ToList());
}

/// <summary>Body opcional de confirm/reject: solo la nota de revisión humana (ADR-007).</summary>
public sealed record ReviewHypothesisRequest(string? Note);

public sealed record NameSimilarityEvidenceResponse(
    double Similarity, string ChildNormalized, string ParentNormalized,
    bool ChildIsGenericOnly, bool ChildHadKeyMarker, double Llr, string Rationale)
{
    public static NameSimilarityEvidenceResponse From(NameSimilarityEvidence e) => new(
        e.Similarity, e.ChildNormalized, e.ParentNormalized, e.ChildIsGenericOnly, e.ChildHadKeyMarker, e.Llr, e.Rationale);
}

public sealed record TypeCompatibilityEvidenceResponse(
    bool Compatible, bool Lossy, string ChildType, string ParentType, double Llr, string Rationale)
{
    public static TypeCompatibilityEvidenceResponse From(TypeCompatibilityEvidence e) => new(
        e.Compatible, e.Lossy, e.ChildType, e.ParentType, e.Llr, e.Rationale);
}

public sealed record CardinalityEvidenceResponse(
    long ChildDistinct, long ParentDistinct, long ChildRows,
    bool SizeFits, bool PossibleOneToOne, bool CardinalityImpossible, double Llr, string Rationale)
{
    public static CardinalityEvidenceResponse From(CardinalityEvidence e) => new(
        e.ChildDistinct, e.ParentDistinct, e.ChildRows, e.SizeFits, e.PossibleOneToOne, e.CardinalityImpossible, e.Llr, e.Rationale);
}

public sealed record SampleProvenanceResponse(string Tier, long RowsRead, double NullFraction, double ParentReadFraction, bool LowPower)
{
    public static SampleProvenanceResponse From(SampleProvenance p) => new(
        p.Tier.ToString(), p.RowsRead, p.NullFraction, p.ParentReadFraction, p.LowPower);
}

public sealed record ValueOverlapEvidenceResponse(
    double ContainmentPoint, double ContainmentLow, double ContainmentUp, double Coverage, int DEff,
    double ChanceContainment, double Jaccard, double ContainmentLlr, double CoverageLlr, double Llr,
    SampleProvenanceResponse Provenance, string Rationale)
{
    public static ValueOverlapEvidenceResponse From(ValueOverlapEvidence e) => new(
        e.ContainmentPoint, e.ContainmentLow, e.ContainmentUp, e.Coverage, e.DEff, e.ChanceContainment, e.Jaccard,
        e.ContainmentLlr, e.CoverageLlr, e.Llr, SampleProvenanceResponse.From(e.Provenance), e.Rationale);
}

public sealed record ScoreContributionResponse(string Signal, double Llr, double Weight, double WeightedLlr, string Rationale)
{
    public static ScoreContributionResponse From(ScoreContribution c) => new(c.Signal, c.Llr, c.Weight, c.WeightedLlr, c.Rationale);
}

public sealed record ScoreBreakdownResponse(
    double BaseLogOdds, IReadOnlyList<ScoreContributionResponse> Contributions,
    double TotalLogOdds, double WeightedSignalSum, double ScoreValue)
{
    public static ScoreBreakdownResponse From(ScoreBreakdown b) => new(
        b.BaseLogOdds, b.Contributions.Select(ScoreContributionResponse.From).ToList(),
        b.TotalLogOdds, b.WeightedSignalSum, b.Score.Value);
}

/// <summary>
/// Desglose completo de evidencia de una hipótesis para el panel lateral del visualizador: cada
/// señal con su score/LLR, peso aplicado y rationale legible, tal como quedó persistido por el
/// pipeline (nunca recalculado).
/// </summary>
public sealed record HypothesisEvidenceResponse(
    Guid Id, string ChildSchema, string ChildTable, string[] ChildColumns,
    string ParentSchema, string ParentTable, string[] ParentColumns,
    float CompositeScore, string Status, string Class, string? ClassCapReason, bool VerificationPassed,
    string? LowPowerReason, NameSimilarityEvidenceResponse Name, TypeCompatibilityEvidenceResponse Type,
    CardinalityEvidenceResponse Cardinality, ValueOverlapEvidenceResponse? Values, ScoreBreakdownResponse Breakdown)
{
    public static HypothesisEvidenceResponse From(HypothesisEvidenceRow row) => new(
        row.Id, row.ChildSchema, row.ChildTable, row.ChildColumns, row.ParentSchema, row.ParentTable, row.ParentColumns,
        row.CompositeScore, row.Status, row.Class, row.ClassCapReason, row.VerificationPassed, row.LowPowerReason,
        NameSimilarityEvidenceResponse.From(row.Name), TypeCompatibilityEvidenceResponse.From(row.Type),
        CardinalityEvidenceResponse.From(row.Cardinality), row.Values is null ? null : ValueOverlapEvidenceResponse.From(row.Values),
        ScoreBreakdownResponse.From(row.Breakdown));
}
