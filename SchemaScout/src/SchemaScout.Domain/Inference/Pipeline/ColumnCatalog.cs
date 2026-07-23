using SchemaScout.Domain.Inference.Naming;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Inference.Pipeline;

/// <summary>
/// Metadatos por columna precomputados desde el snapshot (coste cero contra la fuente). Alimentan
/// las etapas gratuitas de poda (§3, etapas 1-4) y las señales que no necesitan muestra.
/// </summary>
public sealed record ColumnEntry(
    ColumnRef Ref,
    QualifiedTableName Table,
    TypeDescriptor Type,
    long RowCountEstimate,
    bool IsUnique,
    bool IsPrimaryKey,
    bool IsAutoIncrement,
    NormalizedName NormalizedName)
{
    /// <summary>Unicidad estimada: 1.0 si el catálogo la garantiza (PK o índice único).</summary>
    public double UniquenessEstimate => IsUnique ? 1.0 : 0.0;

    /// <summary>
    /// Candidato a PADRE: única (§1.2 gate ≥ 0.95) y de tipo clave-plausible. Una FK real apunta
    /// a algo único.
    /// </summary>
    public bool IsParentCandidate => IsUnique && IsKeyPlausibleType(Type);

    /// <summary>
    /// Candidato a HIJA (§3 etapa 2): fuera autoincrement (genera sus valores), bool, float,
    /// fechas, texto largo, ENUM/SET, arrays; dentro int/decimal(escala 0)/uuid/texto acotado.
    /// </summary>
    public bool IsChildCandidate => !IsAutoIncrement && IsKeyPlausibleType(Type);

    private static bool IsKeyPlausibleType(TypeDescriptor type)
    {
        if (type.CanonicalType == CanonicalDataType.Text && type.Facets.IsUnboundedLength)
        {
            return false;
        }

        return type.CanonicalType switch
        {
            CanonicalDataType.Integer => true,
            CanonicalDataType.Decimal => (type.Scale ?? 0) == 0,
            CanonicalDataType.Uuid => true,
            CanonicalDataType.Text => true,
            _ => false
        };
    }
}

/// <summary>Catálogo de columnas del snapshot con índices auxiliares para el blocking.</summary>
public sealed class ColumnCatalog
{
    private readonly Dictionary<ColumnRef, ColumnEntry> _byRef;

    private ColumnCatalog(IReadOnlyList<ColumnEntry> entries)
    {
        Entries = entries;
        _byRef = entries.ToDictionary(e => e.Ref);
        ParentCandidates = entries.Where(e => e.IsParentCandidate).ToArray();
        ChildCandidates = entries.Where(e => e.IsChildCandidate).ToArray();
    }

    public IReadOnlyList<ColumnEntry> Entries { get; }
    public IReadOnlyList<ColumnEntry> ParentCandidates { get; }
    public IReadOnlyList<ColumnEntry> ChildCandidates { get; }

    public ColumnEntry this[ColumnRef reference] => _byRef[reference];

    public static ColumnCatalog Build(SchemaSnapshot snapshot, NameNormalizer normalizer)
    {
        var entries = new List<ColumnEntry>();

        foreach (var table in snapshot.Tables)
        {
            var uniqueColumns = SingleColumnUniqueNames(table, out var pkColumns);

            foreach (var column in table.Columns)
            {
                var reference = new ColumnRef(table.Name.Schema, table.Name.Name, column.Name);
                var isPk = pkColumns.Contains(column.Name);
                var isUnique = uniqueColumns.Contains(column.Name);
                var autoInc = column.IsAutoIncrement || column.Type.Facets.IsEngineGenerated;

                entries.Add(new ColumnEntry(
                    reference,
                    table.Name,
                    column.Type,
                    table.RowCountEstimate ?? 0,
                    isUnique,
                    isPk,
                    autoInc,
                    normalizer.Normalize(column.Name)));
            }
        }

        return new ColumnCatalog(entries);
    }

    private static HashSet<string> SingleColumnUniqueNames(TableDef table, out HashSet<string> pkColumns)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        pkColumns = new HashSet<string>(StringComparer.Ordinal);

        if (table.PrimaryKey is { Columns.Count: 1 } pk)
        {
            var name = pk.Columns[0].ColumnName;
            unique.Add(name);
            pkColumns.Add(name);
        }

        foreach (var index in table.Indexes)
        {
            if (index is { IsUnique: true, Columns.Count: 1 })
            {
                unique.Add(index.Columns[0].ColumnName);
            }
        }

        return unique;
    }
}
