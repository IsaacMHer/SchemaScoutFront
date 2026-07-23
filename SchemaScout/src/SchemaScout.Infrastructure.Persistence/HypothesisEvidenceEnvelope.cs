using System.Text.Json;
using System.Text.Json.Serialization;
using SchemaScout.Domain.Inference;
using SchemaScout.Domain.Inference.Evidence;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Forma persistida de <c>relationship_hypothesis.evidence</c> (jsonb). La tabla no tiene
/// columnas propias para <see cref="RelationshipHypothesis.Class"/>,
/// <see cref="RelationshipHypothesis.ClassCapReason"/>, <see cref="RelationshipHypothesis.VerificationPassed"/>
/// ni el desglose por señal de <see cref="ScoreBreakdown"/> — solo los escalares planos
/// (<c>name_similarity</c>, <c>containment_child</c>, ...) para el índice
/// <c>ix_hypothesis_run_score</c>. Este envoltorio guarda todo lo demás en el único campo
/// jsonb que sí existe, en vez de perderlo.
/// </summary>
internal sealed class HypothesisEvidenceEnvelope
{
    public required NameSimilarityEvidence Name { get; init; }
    public required TypeCompatibilityEvidence Type { get; init; }
    public required CardinalityEvidence Cardinality { get; init; }
    public ValueOverlapEvidence? Values { get; init; }
    public string? LowPowerReason { get; init; }
    public required ScoreBreakdown Breakdown { get; init; }
    public required string Class { get; init; }
    public string? ClassCapReason { get; init; }
    public required bool VerificationPassed { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new ConfidenceScoreJsonConverter());
        return options;
    }

    /// <summary>
    /// <see cref="ConfidenceScore"/> tiene constructor privado (solo se construye vía
    /// <see cref="ConfidenceScore.FromLogOdds"/>): System.Text.Json no puede instanciarlo por
    /// reflexión. Basta con persistir <c>LogOdds</c> — <c>Value</c> es una función pura de este.
    /// </summary>
    private sealed class ConfidenceScoreJsonConverter : JsonConverter<ConfidenceScore>
    {
        public override ConfidenceScore Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var logOdds = document.RootElement.GetProperty("logOdds").GetDouble();
            return ConfidenceScore.FromLogOdds(logOdds);
        }

        public override void Write(Utf8JsonWriter writer, ConfidenceScore value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("logOdds", value.LogOdds);
            writer.WriteNumber("value", value.Value);
            writer.WriteEndObject();
        }
    }
}
