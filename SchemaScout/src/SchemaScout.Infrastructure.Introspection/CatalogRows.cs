namespace SchemaScout.Infrastructure.Introspection;

/// <summary>
/// Formas crudas que devuelven las consultas de catálogo, idénticas para los tres motores.
/// Cada dialecto traduce su catálogo a estas filas y la clase base hace el ensamblado.
/// </summary>
public sealed class TableRow
{
    public string SchemaName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsView { get; init; }
    public string? Owner { get; init; }
    public string? Comment { get; init; }
    public string? NativeObjectId { get; init; }
}

public sealed class ColumnRow
{
    public string SchemaName { get; init; } = string.Empty;
    public string TableName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    /// <summary>Posición según el catálogo; puede tener huecos (attnum tras DROP COLUMN).</summary>
    public int NativeOrdinal { get; init; }

    public string NativeTypeName { get; init; } = string.Empty;
    public string? RawDeclaration { get; init; }
    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool IsNullable { get; init; }
    public string? DefaultExpression { get; init; }
    public bool IsAutoIncrement { get; init; }
    public bool IsComputed { get; init; }
    public string? Comment { get; init; }
    public string? Collation { get; init; }
    public string? NativeObjectId { get; init; }
    public IReadOnlyList<string> EnumMembers { get; init; } = Array.Empty<string>();
    public string? ElementTypeName { get; init; }
    public string? UnderlyingTypeName { get; init; }
}

public sealed class IndexRow
{
    public string SchemaName { get; init; } = string.Empty;
    public string TableName { get; init; } = string.Empty;
    public string IndexName { get; init; } = string.Empty;
    public string ColumnName { get; init; } = string.Empty;
    public int Position { get; init; }
    public bool IsDescending { get; init; }
    public bool IsUnique { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsClustered { get; init; }
}

public sealed class ForeignKeyRow
{
    public string ConstraintName { get; init; } = string.Empty;
    public string ChildSchema { get; init; } = string.Empty;
    public string ChildTable { get; init; } = string.Empty;
    public string ChildColumn { get; init; } = string.Empty;
    public string ParentSchema { get; init; } = string.Empty;
    public string ParentTable { get; init; } = string.Empty;
    public string ParentColumn { get; init; } = string.Empty;
    public int Position { get; init; }
    public string? OnDelete { get; init; }
    public string? OnUpdate { get; init; }
}

public sealed class RowCountRow
{
    public string SchemaName { get; init; } = string.Empty;
    public string TableName { get; init; } = string.Empty;
    public long? RowCountEstimate { get; init; }
}
