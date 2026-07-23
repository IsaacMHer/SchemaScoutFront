namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Detalles que la normalización plana perdería y que sí afectan a inferencia o masking
/// (ADR-005). Se persisten como <c>snapshot_column.type_facets</c>.
/// </summary>
public sealed record TypeFacets
{
    public static readonly TypeFacets None = new();

    /// <summary>Entero sin signo (MySQL): el dominio FPE numérico debe respetar el rango.</summary>
    public bool IsUnsigned { get; init; }

    /// <summary>Escala fija impuesta por el tipo (MONEY de SQL Server: 4).</summary>
    public int? FixedScale { get; init; }

    /// <summary>Tipo monetario: el encoder canónico emite decimal sin símbolo ni separadores.</summary>
    public bool IsMonetary { get; init; }

    /// <summary>
    /// Miembros del dominio finito (ENUM/SET). El masking usa DomainPermutation para que
    /// el valor enmascarado siga siendo un miembro válido (ADR-003).
    /// </summary>
    public IReadOnlyList<string> EnumMembers { get; init; } = Array.Empty<string>();

    /// <summary>Tipo canónico del elemento, para arrays.</summary>
    public CanonicalDataType? ArrayElementType { get; init; }

    /// <summary>Tipo nativo del elemento, para arrays.</summary>
    public string? ArrayElementNativeType { get; init; }

    /// <summary>
    /// La comparación de valores ignora mayúsculas en el motor origen (collation CI, citext).
    /// Obliga a case folding en todo el dominio de identidad que incluya la columna (ADR-002).
    /// </summary>
    public bool IsCaseInsensitive { get; init; }

    public string? CollationName { get; init; }

    /// <summary>Longitud declarada como ilimitada (varchar(max), text, longtext).</summary>
    public bool IsUnboundedLength { get; init; }

    /// <summary>Valor generado por el motor (rowversion, serial): no debe enmascararse ni insertarse.</summary>
    public bool IsEngineGenerated { get; init; }

    /// <summary>Tipo nativo subyacente cuando el declarado es un dominio o alias de usuario.</summary>
    public string? UnderlyingNativeType { get; init; }
}
