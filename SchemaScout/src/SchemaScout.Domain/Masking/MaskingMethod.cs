namespace SchemaScout.Domain.Masking;

/// <summary>
/// Método de enmascaramiento (VO). Un <see cref="IMaskingProvider"/> por método. La lista
/// consolida los miembros base de §6.3 de architecture.md con las adiciones de §8 del diseño
/// del subsistema (DictionarySubstitution, BoundedPerturbation, DateShift, CompositeFormat).
/// </summary>
public enum MaskingMethod
{
    /// <summary>FPE (FF1) sobre un dominio numérico cerrado de longitud fija.</summary>
    FpeNumeric,

    /// <summary>FPE (FF1) sobre un alfabeto cerrado de longitud fija.</summary>
    FpeAlphanumeric,

    /// <summary>Permutación con clave de un catálogo finito (&lt; 10⁶): ENUM, estados, bancos, CP.</summary>
    DomainPermutation,

    /// <summary>Tokenización HMAC: inyectiva en la práctica (2⁻¹²⁸), preserva forma, no gramática.</summary>
    DeterministicToken,

    /// <summary>Sustitución consistente por diccionario (nombres): plausible, NO inyectiva (§2.4).</summary>
    DictionarySubstitution,

    /// <summary>Perturbación multiplicativa acotada y determinista (montos, §2.8).</summary>
    BoundedPerturbation,

    /// <summary>Desplazamiento determinista y acotado de fechas (§2.9).</summary>
    DateShift,

    /// <summary>Identificador compuesto: FPE por subcampos + verificador recalculado (RFC/CURP/CLABE, §2.3, §4).</summary>
    CompositeFormat,

    /// <summary>Redacción a valor fijo. Default seguro para texto libre.</summary>
    Redact,

    /// <summary>Sin enmascarar. Solo por decisión explícita y documentada (cuasi-identificador preservado).</summary>
    Passthrough
}
