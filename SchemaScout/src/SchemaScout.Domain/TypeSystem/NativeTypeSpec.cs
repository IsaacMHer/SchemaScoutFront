namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Lo que el introspector leyó del catálogo del motor, sin interpretar. Se conserva íntegro
/// dentro del <see cref="TypeDescriptor"/>: el tipo original nunca se pierde (ADR-005), lo
/// que permite re-derivar la normalización sobre snapshots viejos sin volver a la fuente.
/// </summary>
public sealed record NativeTypeSpec
{
    /// <summary>Nombre del tipo tal cual lo reporta el catálogo ('varchar', 'money', '_int4').</summary>
    public required string TypeName { get; init; }

    /// <summary>Declaración completa si el motor la expone ('tinyint(1) unsigned', 'varchar(50)').</summary>
    public string? RawDeclaration { get; init; }

    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool IsNullable { get; init; } = true;
    public bool IsUnsigned { get; init; }
    public string? CollationName { get; init; }

    /// <summary>Miembros declarados de un ENUM/SET, en orden de declaración.</summary>
    public IReadOnlyList<string> EnumMembers { get; init; } = Array.Empty<string>();

    /// <summary>Tipo del elemento cuando el catálogo reporta un array.</summary>
    public string? ElementTypeName { get; init; }

    /// <summary>Tipo base cuando el declarado es un dominio (PostgreSQL) o alias (sysname).</summary>
    public string? UnderlyingTypeName { get; init; }

    /// <summary>Declaración original completa; el nombre del tipo si el motor no expone más.</summary>
    public string Original => RawDeclaration ?? TypeName;
}
