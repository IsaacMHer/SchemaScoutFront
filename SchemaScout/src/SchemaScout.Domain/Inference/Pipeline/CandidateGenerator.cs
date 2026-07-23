using SchemaScout.Domain.Inference.Naming;
using SchemaScout.Domain.Inference.Signals;
using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Inference.Pipeline;

/// <summary>Par candidato hija → padre superviviente del blocking (§3).</summary>
public sealed record CandidatePair(ColumnEntry Child, ColumnEntry Parent, bool NameMatched);

/// <summary>
/// Genera candidatos por blocking (§3, ADR-007): NUNCA el producto cartesiano. Combina gate de
/// tipos, blocking por nombre (índice invertido token→padres) y un carril comodín para hijas sin
/// match de nombre (el naming caótico es el caso de uso), todo topado por
/// <c>MaxParentCandidatesPerColumn</c> para acotar el peor caso por construcción.
/// </summary>
public sealed class CandidateGenerator(
    NameNormalizer normalizer,
    ITypeCompatibilitySignal typeSignal)
{
    private readonly NameNormalizer _normalizer = normalizer;
    private readonly ITypeCompatibilitySignal _typeSignal = typeSignal;

    public IReadOnlyList<CandidatePair> Generate(
        ColumnCatalog catalog,
        SchemaSnapshot snapshot,
        int maxParentsPerChild)
    {
        var generic = _normalizer.Configuration.GenericTokens;
        var declared = DeclaredSingleColumnPairs(snapshot);

        // Tokens de destino por padre (tabla ∪ columna PK), precomputados una vez.
        var parentTokens = catalog.ParentCandidates.ToDictionary(
            p => p.Ref,
            p => (IReadOnlySet<string>)_normalizer.Normalize(p.Table.Name).Tokens
                .Concat(p.NormalizedName.Tokens)
                .ToHashSet(StringComparer.Ordinal));

        var pairs = new List<CandidatePair>();

        foreach (var child in catalog.ChildCandidates)
        {
            var childTokens = child.NormalizedName.Tokens
                .Where(t => !generic.Contains(t))
                .ToHashSet(StringComparer.Ordinal);

            var scored = new List<(ColumnEntry Parent, bool Matched, int Overlap, long SizeGap)>();

            foreach (var parent in catalog.ParentCandidates)
            {
                if (ReferenceEquals(parent, child) || parent.Ref == child.Ref)
                {
                    continue;
                }

                if (declared.Contains((child.Ref, parent.Ref)))
                {
                    continue;
                }

                // Gate de tipos: los incompatibles no forman par (§1.2).
                var typeEvidence = _typeSignal.Evaluate(new TypeSignalInput(child.Type, parent.Type));
                if (!typeEvidence.Compatible)
                {
                    continue;
                }

                var overlap = childTokens.Count == 0
                    ? 0
                    : childTokens.Count(t => parentTokens[parent.Ref].Contains(t));
                var matched = overlap > 0;
                var sizeGap = Math.Abs(parent.RowCountEstimate - child.RowCountEstimate);

                scored.Add((parent, matched, overlap, sizeGap));
            }

            // Orden determinista: primero match de nombre (mayor solape), luego carril comodín por
            // encaje de tamaño; desempate estable por ColumnRef.
            var selected = scored
                .OrderByDescending(s => s.Matched)
                .ThenByDescending(s => s.Overlap)
                .ThenBy(s => s.SizeGap)
                .ThenBy(s => s.Parent.Ref.ToString(), StringComparer.Ordinal)
                .Take(maxParentsPerChild);

            foreach (var s in selected)
            {
                pairs.Add(new CandidatePair(child, s.Parent, s.Matched));
            }
        }

        return pairs;
    }

    private static HashSet<(ColumnRef, ColumnRef)> DeclaredSingleColumnPairs(SchemaSnapshot snapshot)
    {
        var set = new HashSet<(ColumnRef, ColumnRef)>();
        foreach (var fk in snapshot.ForeignKeys)
        {
            if (fk.Columns.Count != 1)
            {
                continue;
            }

            var pair = fk.Columns[0];
            var child = new ColumnRef(fk.ChildTable.Schema, fk.ChildTable.Name, pair.ChildColumn);
            var parent = new ColumnRef(fk.ParentTable.Schema, fk.ParentTable.Name, pair.ParentColumn);
            set.Add((child, parent));
        }

        return set;
    }
}
