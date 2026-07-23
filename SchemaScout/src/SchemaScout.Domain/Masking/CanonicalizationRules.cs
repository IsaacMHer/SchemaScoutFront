namespace SchemaScout.Domain.Masking;

/// <summary>
/// Reglas de canonicalización declarativas de un dominio de identidad (§4.4 arquitectura, riesgo
/// R11): cómo normalizar un valor antes de enmascararlo, para que representaciones heterogéneas
/// del mismo valor lógico (INT vs VARCHAR con ceros a la izquierda, mayúsculas bajo una collation
/// case-insensitive) produzcan siempre la misma máscara. Persistidas junto al dominio, nunca
/// implícitas en el código (a diferencia entera del <c>CanonicalValueEncoder</c>, que las aplica
/// pero no vive aquí).
/// </summary>
public sealed record CanonicalizationRules
{
    public bool Trim { get; init; }

    /// <summary>Case folding a mayúsculas. Obligatorio si alguna columna del dominio es case-insensitive (ADR-002).</summary>
    public bool CaseFold { get; init; }

    /// <summary>Normaliza representaciones numéricas equivalentes (ceros a la izquierda, separadores).</summary>
    public bool NumericNormalization { get; init; }

    public static CanonicalizationRules None { get; } = new();
}
