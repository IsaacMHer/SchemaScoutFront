namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Modelo canónico de tipos: la única moneda del dominio (ADR-005). La normalización
/// pierde información a propósito; lo que sí afecta a inferencia o masking se conserva
/// en <see cref="TypeFacets"/> y el original completo en <see cref="NativeTypeSpec"/>.
/// </summary>
public enum CanonicalDataType
{
    /// <summary>Tipo sin equivalente canónico. Nunca se enmascara por passthrough.</summary>
    Unsupported = 0,

    Integer,
    Decimal,
    Float,
    Boolean,
    Text,
    Binary,
    Uuid,
    Date,
    Time,
    DateTime,

    /// <summary>Instante con offset explícito (datetimeoffset, timestamptz).</summary>
    DateTimeOffset,

    Interval,
    Json,
    Xml,

    /// <summary>Dominio finito de valores (ENUM de MySQL, enum de usuario en PostgreSQL).</summary>
    Enumeration,

    /// <summary>Subconjunto de un dominio finito (SET de MySQL).</summary>
    Set,

    /// <summary>Colección homogénea; el tipo de elemento vive en las facetas.</summary>
    Array,

    /// <summary>Tipo compuesto/registro definido por el usuario.</summary>
    Composite,

    Spatial,

    /// <summary>Direcciones de red (inet, cidr, macaddr).</summary>
    Network,

    /// <summary>Rangos de PostgreSQL (int4range, tstzrange, ...).</summary>
    Range,

    /// <summary>Cadenas de bits (bit, varbit, BIT de MySQL).</summary>
    BitString
}
