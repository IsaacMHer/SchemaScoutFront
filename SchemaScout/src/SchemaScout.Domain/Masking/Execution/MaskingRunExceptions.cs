using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>El run no pasó <see cref="ReferentialIntegrityPreflight"/>: al menos un issue es <see cref="PreflightSeverity.Blocking"/>.</summary>
public sealed class MaskingRunPreflightFailedException(IReadOnlyList<PreflightIssue> issues)
    : Exception(BuildMessage(issues))
{
    public IReadOnlyList<PreflightIssue> Issues { get; } = issues;

    private static string BuildMessage(IReadOnlyList<PreflightIssue> issues) =>
        "El run no pasó el preflight de integridad referencial: " +
        string.Join(" | ", issues.Where(i => i.Severity == PreflightSeverity.Blocking).Select(i => i.Detail));
}

/// <summary>
/// El preflight solo devolvió issues <see cref="PreflightSeverity.Warning"/> (p. ej. tabla grande sin
/// clave de paginación, ADR-014 §B) y el llamador no los reconoció explícitamente
/// (<c>MaskingRunSubmission.AcknowledgeWarnings</c>). El run no se somete hasta que se reconozcan.
/// </summary>
public sealed class MaskingRunPreflightWarningsException(IReadOnlyList<PreflightIssue> warnings)
    : Exception(BuildMessage(warnings))
{
    public IReadOnlyList<PreflightIssue> Warnings { get; } = warnings;

    private static string BuildMessage(IReadOnlyList<PreflightIssue> warnings) =>
        "El preflight tiene advertencias sin reconocer: " + string.Join(" | ", warnings.Select(i => i.Detail));
}
