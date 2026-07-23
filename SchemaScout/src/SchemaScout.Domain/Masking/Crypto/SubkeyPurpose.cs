namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Propósito de subclave. Cada algoritmo recibe material distinto vía HKDF (info = etiqueta),
/// de modo que el mismo material crudo jamás alimenta dos algoritmos (§5.1). Las etiquetas son
/// parte del contrato de determinismo: cambiarlas cambia todas las máscaras.
/// </summary>
public enum SubkeyPurpose
{
    /// <summary>Clave AES-256 para FF1 (FpeNumeric, FpeAlphanumeric, subcampos de CompositeFormat).</summary>
    Ff1,

    /// <summary>Clave HMAC para tokenización determinista.</summary>
    HmacToken,

    /// <summary>Clave HMAC para sustitución por diccionario.</summary>
    Dictionary,

    /// <summary>Clave HMAC para la perturbación acotada de montos.</summary>
    Perturbation,

    /// <summary>Clave para el stream AES-CTR del Fisher–Yates de DomainPermutation.</summary>
    Permutation,

    /// <summary>Clave HMAC para el desplazamiento de fechas (DateShift).</summary>
    DateShift
}

internal static class SubkeyPurposeLabels
{
    // Etiquetas ESTABLES: forman parte del contrato de determinismo (ADR-002). No tocar sin
    // subir scheme_version. Coinciden con §5.1 del diseño.
    public static ReadOnlySpan<byte> Label(SubkeyPurpose purpose) => purpose switch
    {
        SubkeyPurpose.Ff1 => "ff1"u8,
        SubkeyPurpose.HmacToken => "hmac-token"u8,
        SubkeyPurpose.Dictionary => "dict"u8,
        SubkeyPurpose.Perturbation => "perturb"u8,
        SubkeyPurpose.Permutation => "perm"u8,
        SubkeyPurpose.DateShift => "dateshift"u8,
        _ => throw new ArgumentOutOfRangeException(nameof(purpose))
    };
}
