using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Model;

public enum TableKind
{
    Table,
    View
}

/// <summary>Identidad lógica de una tabla: esquema + nombre (ADR-011).</summary>
public sealed record QualifiedTableName(string Schema, string Name)
{
    public override string ToString() => $"{Schema}.{Name}";
}

/// <summary>Identidad lógica de una columna, estable frente al archivado de snapshots.</summary>
public sealed record ColumnRef(string Schema, string Table, string Column)
{
    public QualifiedTableName TableName => new(Schema, Table);

    public override string ToString() => $"{Schema}.{Table}.{Column}";
}

public sealed record ColumnDef
{
    public required string Name { get; init; }

    /// <summary>Posición contigua (1..n) reasignada por el introspector: los catálogos dejan huecos al borrar columnas.</summary>
    public required int Ordinal { get; init; }

    public required TypeDescriptor Type { get; init; }

    public bool IsNullable => Type.IsNullable;

    public string? DefaultExpression { get; init; }

    /// <summary>IDENTITY, AUTO_INCREMENT o DEFAULT nextval(...): el destino no debe recibir el valor enmascarado.</summary>
    public bool IsAutoIncrement { get; init; }

    public bool IsComputed { get; init; }

    public string? Comment { get; init; }

    /// <summary>attnum en PostgreSQL, column_id en SQL Server; null en MySQL (ADR-011).</summary>
    public string? NativeObjectId { get; init; }
}

public sealed record IndexColumn(string ColumnName, int Position, bool IsDescending);

public sealed record IndexDef
{
    public required string Name { get; init; }
    public required IReadOnlyList<IndexColumn> Columns { get; init; }
    public bool IsUnique { get; init; }
    public bool IsPrimaryKey { get; init; }

    /// <summary>Clustered en SQL Server; en MySQL el índice de la PK de InnoDB; en PostgreSQL siempre false.</summary>
    public bool IsClustered { get; init; }
}

public sealed record ForeignKeyColumnPair(int Position, string ChildColumn, string ParentColumn);

/// <summary>Relación declarada en el catálogo. Se lee, nunca se infiere (§1).</summary>
public sealed record DeclaredForeignKey
{
    public required string ConstraintName { get; init; }
    public required QualifiedTableName ChildTable { get; init; }
    public required QualifiedTableName ParentTable { get; init; }
    public required IReadOnlyList<ForeignKeyColumnPair> Columns { get; init; }
    public string? OnDelete { get; init; }
    public string? OnUpdate { get; init; }
}

public sealed record TableDef
{
    public required QualifiedTableName Name { get; init; }
    public required TableKind Kind { get; init; }
    public required IReadOnlyList<ColumnDef> Columns { get; init; }
    public string? Owner { get; init; }
    public string? Comment { get; init; }

    /// <summary>oid en PostgreSQL, object_id en SQL Server; null en MySQL (ADR-011).</summary>
    public string? NativeObjectId { get; init; }

    /// <summary>Estimación tomada de las estadísticas del motor; null si el catálogo no era legible o nunca se analizó.</summary>
    public long? RowCountEstimate { get; init; }

    public IndexDef? PrimaryKey { get; init; }

    /// <summary>Índices no-PK, incluidos los únicos.</summary>
    public IReadOnlyList<IndexDef> Indexes { get; init; } = Array.Empty<IndexDef>();

    public IEnumerable<IndexDef> UniqueConstraints => Indexes.Where(i => i.IsUnique);
}
