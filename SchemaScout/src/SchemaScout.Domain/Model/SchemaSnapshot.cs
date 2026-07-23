namespace SchemaScout.Domain.Model;

/// <summary>
/// Fotografía inmutable de un esquema (ADR-001). Se construye completa y consistente o no se
/// construye: <see cref="Create"/> valida las invariantes y lanza si no se cumplen.
/// </summary>
public sealed class SchemaSnapshot
{
    /// <summary>Versión del modelo normalizado con el que se capturó (ADR-005, riesgo R8).</summary>
    public const int CurrentModelVersion = 1;

    private readonly Dictionary<QualifiedTableName, TableDef> _tablesByName;

    private SchemaSnapshot(
        Guid dataSourceId,
        string engineVersion,
        DateTimeOffset capturedAt,
        IReadOnlyList<TableDef> tables,
        IReadOnlyList<DeclaredForeignKey> foreignKeys,
        IReadOnlyList<CatalogGap> gaps)
    {
        DataSourceId = dataSourceId;
        EngineVersion = engineVersion;
        CapturedAt = capturedAt;
        Tables = tables;
        ForeignKeys = foreignKeys;
        Gaps = gaps;
        _tablesByName = tables.ToDictionary(t => t.Name);
    }

    public Guid DataSourceId { get; }
    public string EngineVersion { get; }
    public DateTimeOffset CapturedAt { get; }
    public int ModelVersion => CurrentModelVersion;

    public IReadOnlyList<TableDef> Tables { get; }
    public IReadOnlyList<DeclaredForeignKey> ForeignKeys { get; }

    /// <summary>Catálogos que no se pudieron leer. Vacío en una captura completa.</summary>
    public IReadOnlyList<CatalogGap> Gaps { get; }

    public bool IsComplete => Gaps.Count == 0;

    public TableDef? FindTable(QualifiedTableName name) =>
        _tablesByName.TryGetValue(name, out var table) ? table : null;

    /// <exception cref="SnapshotConsistencyException">La fotografía no es internamente consistente.</exception>
    public static SchemaSnapshot Create(
        Guid dataSourceId,
        string engineVersion,
        DateTimeOffset capturedAt,
        IReadOnlyList<TableDef> tables,
        IReadOnlyList<DeclaredForeignKey> foreignKeys,
        IReadOnlyList<CatalogGap> gaps)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(foreignKeys);
        ArgumentNullException.ThrowIfNull(gaps);

        var byName = new Dictionary<QualifiedTableName, TableDef>();
        foreach (var table in tables)
        {
            if (!byName.TryAdd(table.Name, table))
            {
                throw new SnapshotConsistencyException($"Tabla duplicada en el snapshot: {table.Name}.");
            }

            ValidateOrdinals(table);
        }

        // Las FKs cuyo destino quedó fuera del filtro de esquemas no invalidan la captura, pero
        // una FK que apunta a una columna inexistente dentro de una tabla capturada sí: sería
        // una lectura incoherente del catálogo.
        foreach (var fk in foreignKeys)
        {
            ValidateForeignKeySide(fk, fk.ChildTable, fk.Columns.Select(c => c.ChildColumn), byName);
            ValidateForeignKeySide(fk, fk.ParentTable, fk.Columns.Select(c => c.ParentColumn), byName);
        }

        return new SchemaSnapshot(dataSourceId, engineVersion, capturedAt, tables, foreignKeys, gaps);
    }

    private static void ValidateOrdinals(TableDef table)
    {
        var expected = 1;
        foreach (var column in table.Columns.OrderBy(c => c.Ordinal))
        {
            if (column.Ordinal != expected)
            {
                throw new SnapshotConsistencyException(
                    $"Ordinales no contiguos en {table.Name}: se esperaba {expected} y se encontró {column.Ordinal} ({column.Name}).");
            }

            expected++;
        }
    }

    private static void ValidateForeignKeySide(
        DeclaredForeignKey fk,
        QualifiedTableName tableName,
        IEnumerable<string> columns,
        IReadOnlyDictionary<QualifiedTableName, TableDef> byName)
    {
        if (!byName.TryGetValue(tableName, out var table))
        {
            return;
        }

        foreach (var column in columns)
        {
            if (!table.Columns.Any(c => string.Equals(c.Name, column, StringComparison.Ordinal)))
            {
                throw new SnapshotConsistencyException(
                    $"La FK '{fk.ConstraintName}' referencia la columna inexistente {tableName}.{column}.");
            }
        }
    }
}

public sealed class SnapshotConsistencyException(string message) : Exception(message);
