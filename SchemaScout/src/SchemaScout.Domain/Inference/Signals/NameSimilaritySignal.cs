using System.Globalization;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Naming;
using SchemaScout.Domain.Inference.Scoring;

namespace SchemaScout.Domain.Inference.Signals;

/// <summary>
/// Implementación de la señal de nombres (§1.4-1.5). La hija se compara contra
/// <c>tokens(tabla_padre) ∪ tokens(col_PK_padre)</c>; la similitud es el promedio de las mejores
/// alineaciones por token (Jaro-Winkler), con bonus si la hija contiene el token de la tabla padre.
/// </summary>
public sealed class NameSimilaritySignal(NameNormalizer normalizer) : INameSimilaritySignal
{
    private readonly NameNormalizer _normalizer = normalizer;

    public NameSimilaritySignal() : this(new NameNormalizer())
    {
    }

    public NameSimilarityEvidence Evaluate(NameSignalInput input, ScoringCalibration calibration)
    {
        var child = _normalizer.Normalize(input.ChildColumnName);
        var parentTable = _normalizer.Normalize(input.ParentTableName);
        var parentColumn = _normalizer.Normalize(input.ParentColumnName);

        var generic = _normalizer.Configuration.GenericTokens;
        var childGenericOnly = child.IsGenericOnly(generic);

        var targets = parentTable.Tokens
            .Concat(parentColumn.Tokens)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var similarity = Similarity(child.Tokens, parentTable.Tokens, targets);
        var llr = MapToLlr(similarity, childGenericOnly);

        var similarityText = similarity.ToString("F2", CultureInfo.InvariantCulture);
        var llrText = llr.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
        var rationale =
            $"nombre '{child.Display}' vs padre '{parentTable.Display}/{parentColumn.Display}': S={similarityText}"
            + (childGenericOnly ? " (solo tokens genéricos → sin crédito positivo)" : string.Empty)
            + (child.HadKeyMarker ? "; la hija tenía marcador de clave" : string.Empty)
            + $" → LLR {llrText}";

        return new NameSimilarityEvidence(
            similarity, child.Display, $"{parentTable.Display}.{parentColumn.Display}",
            childGenericOnly, child.HadKeyMarker, llr, rationale);
    }

    private static double Similarity(
        IReadOnlyList<string> childTokens,
        IReadOnlyList<string> parentTableTokens,
        IReadOnlyList<string> targets)
    {
        if (childTokens.Count == 0 || targets.Count == 0)
        {
            return 0.0;
        }

        double sumOfBest = 0;
        foreach (var t in childTokens)
        {
            double best = 0;
            foreach (var u in targets)
            {
                best = Math.Max(best, StringSimilarity.JaroWinkler(t, u));
            }

            sumOfBest += best;
        }

        var baseSim = sumOfBest / childTokens.Count;

        // Bonus si la hija contiene, entero, el token de la tabla padre (idClienteFact ⊃ cliente).
        var containsParentTable = parentTableTokens.Count > 0
            && parentTableTokens.Any(pt => childTokens.Contains(pt, StringComparer.Ordinal));

        return Math.Min(1.0, baseSim + (containsParentTable ? 0.15 : 0.0));
    }

    /// <summary>Mapea S ∈ [0,1] a LLR (§1.4). La asimetría es deliberada: ausencia de parecido pesa poco.</summary>
    private static double MapToLlr(double similarity, bool childGenericOnly)
    {
        var llr = similarity switch
        {
            >= 0.95 => 2.5,
            >= 0.80 => 1.5,
            >= 0.60 => 0.7,
            >= 0.40 => 0.0,
            _ => -0.5
        };

        // Una hija solo-genérica nunca recibe crédito positivo de nombre (§1.5.6).
        return childGenericOnly ? Math.Min(llr, 0.0) : llr;
    }
}
