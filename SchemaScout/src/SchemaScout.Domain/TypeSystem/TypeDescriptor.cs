namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Value object resultado de la normalización: tipo canónico + precisión/escala/longitud +
/// nullability + facetas + la especificación nativa original íntegra + la política aplicada.
/// </summary>
public sealed record TypeDescriptor
{
    public required CanonicalDataType CanonicalType { get; init; }

    /// <summary>La lectura original del catálogo, sin interpretar. Nunca se descarta.</summary>
    public required NativeTypeSpec Native { get; init; }

    public required MappingPolicy Policy { get; init; }

    /// <summary>Explica la pérdida o la restricción cuando la política no es <see cref="MappingPolicy.Exact"/>.</summary>
    public string? PolicyNote { get; init; }

    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool IsNullable { get; init; }
    public TypeFacets Facets { get; init; } = TypeFacets.None;

    /// <summary>Declaración nativa original, atajo de <see cref="NativeTypeSpec.Original"/>.</summary>
    public string NativeType => Native.Original;

    /// <summary>El valor admite enmascarado sin una regla declarada explícitamente por el usuario.</summary>
    public bool IsMaskableByDefault =>
        Policy is MappingPolicy.Exact or MappingPolicy.LossyDocumented;

    public static TypeDescriptor Unsupported(NativeTypeSpec native, string reason) => new()
    {
        CanonicalType = CanonicalDataType.Unsupported,
        Native = native,
        Policy = MappingPolicy.Unsupported,
        PolicyNote = reason,
        IsNullable = native.IsNullable,
        MaxLength = native.MaxLength,
        Precision = native.Precision,
        Scale = native.Scale,
        Facets = new TypeFacets { CollationName = native.CollationName }
    };
}
