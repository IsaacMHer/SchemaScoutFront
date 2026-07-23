namespace SchemaScout.Domain.TypeSystem;

/// <summary>
/// Política declarada para cada fila de la tabla de mapeo. Todo tipo nativo tiene
/// exactamente una: el mapeo nunca falla en silencio ni lanza por un tipo desconocido.
/// </summary>
public enum MappingPolicy
{
    /// <summary>Equivalencia canónica sin pérdida relevante para inferencia ni masking.</summary>
    Exact,

    /// <summary>Se mapea perdiendo semántica; la pérdida se documenta en la nota del descriptor.</summary>
    LossyDocumented,

    /// <summary>
    /// Se mapea estructuralmente, pero el valor no admite enmascarado genérico: la política
    /// debe declarar una regla explícita (Redact, DeterministicToken o por elemento).
    /// Nunca passthrough silencioso.
    /// </summary>
    RequiresExplicitMaskingRule,

    /// <summary>Sin equivalente canónico. Canonical = Unsupported; el original se conserva.</summary>
    Unsupported
}
