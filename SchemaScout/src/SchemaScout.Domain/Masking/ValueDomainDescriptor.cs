namespace SchemaScout.Domain.Masking;

/// <summary>Familia de dominio de valores. Selecciona la aritmética de rank/unrank.</summary>
public enum ValueDomainKind
{
    /// <summary>Cadena numérica de longitud fija (teléfono, clave numérica). Alfabeto 0-9.</summary>
    NumericString,

    /// <summary>Cadena de longitud fija sobre un único alfabeto (homoclave alfanumérica).</summary>
    FixedAlphabet,

    /// <summary>Cadena con alfabeto distinto por posición (CURP: vocal en pos. 2, etc.).</summary>
    PerPositionAlphabet,

    /// <summary>Rango de fechas válidas [Min, Max]. El rank es el ordinal del día.</summary>
    DateRange,

    /// <summary>Catálogo finito enumerado (ENUM, estados, bancos, CP). Va por DomainPermutation.</summary>
    Catalog,

    /// <summary>Decimal con escala fija (montos). Va por BoundedPerturbation.</summary>
    Decimal,

    /// <summary>Identificador compuesto con gramática y verificador (RFC/CURP/CLABE).</summary>
    Composite,

    /// <summary>Texto abierto (nombres, direcciones, observaciones).</summary>
    FreeText
}

/// <summary>
/// Describe el dominio de valores de SALIDA de una regla (§8.3): dominios producto con
/// alfabeto por posición, rangos de fecha y catálogos versionados por hash. El hash del
/// catálogo forma parte del contrato de determinismo (§3.6): un catálogo actualizado es un
/// <c>scheme_version</c> nuevo. Es un VO inmutable, seguro de serializar (no contiene claves).
/// </summary>
public sealed record ValueDomainDescriptor
{
    public required ValueDomainKind Kind { get; init; }

    /// <summary>Longitud fija para NumericString / FixedAlphabet. Ignorado en otras familias.</summary>
    public int Length { get; init; }

    /// <summary>Alfabeto único para FixedAlphabet. Debe estar en forma canónica (sin duplicados).</summary>
    public string? Alphabet { get; init; }

    /// <summary>Alfabeto por posición para PerPositionAlphabet.</summary>
    public IReadOnlyList<string> PositionAlphabets { get; init; } = Array.Empty<string>();

    /// <summary>Cota inferior inclusiva del rango de fechas.</summary>
    public DateOnly? MinDate { get; init; }

    /// <summary>Cota superior inclusiva del rango de fechas.</summary>
    public DateOnly? MaxDate { get; init; }

    /// <summary>Miembros del catálogo, en orden estable (parte del contrato de determinismo).</summary>
    public IReadOnlyList<string> Catalog { get; init; } = Array.Empty<string>();

    /// <summary>Identificador estable del catálogo (para cachear la permutación por run).</summary>
    public string? CatalogId { get; init; }

    /// <summary>Hash del catálogo (SHA-256 hex). Un cambio de catálogo cambia el esquema (§3.6).</summary>
    public string? CatalogHash { get; init; }

    /// <summary>Escala fija para Decimal (MONEY = 4).</summary>
    public int Scale { get; init; }

    /// <summary>El dominio numérico es no negativo (faceta unsigned de MySQL, §8).</summary>
    public bool IsUnsigned { get; init; }

    /// <summary>Familia de identificador compuesto ("RFC", "CURP", "CLABE").</summary>
    public string? CompositeFormatId { get; init; }

    /// <summary>Fábricas de conveniencia para los dominios más comunes.</summary>
    public static ValueDomainDescriptor Numeric(int length) =>
        new() { Kind = ValueDomainKind.NumericString, Length = length };

    public static ValueDomainDescriptor FixedAlphabetDomain(string alphabet, int length) =>
        new() { Kind = ValueDomainKind.FixedAlphabet, Alphabet = alphabet, Length = length };

    public static ValueDomainDescriptor Dates(DateOnly min, DateOnly max) =>
        new() { Kind = ValueDomainKind.DateRange, MinDate = min, MaxDate = max };

    public static ValueDomainDescriptor CatalogDomain(
        IReadOnlyList<string> members, string catalogId, string catalogHash) =>
        new()
        {
            Kind = ValueDomainKind.Catalog,
            Catalog = members,
            CatalogId = catalogId,
            CatalogHash = catalogHash
        };

    public static ValueDomainDescriptor Composite(string formatId) =>
        new() { Kind = ValueDomainKind.Composite, CompositeFormatId = formatId };
}
