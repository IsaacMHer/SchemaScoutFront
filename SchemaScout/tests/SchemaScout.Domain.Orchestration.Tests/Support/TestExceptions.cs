namespace SchemaScout.Domain.Orchestration.Tests.Support;

/// <summary>Simula un fallo de red que <see cref="TestFailureClassifier"/> marca como transitorio.</summary>
internal sealed class TransientTestException(string message) : Exception(message);

/// <summary>Simula un fallo de permisos que <see cref="TestFailureClassifier"/> marca como no reintentable.</summary>
internal sealed class PermissionTestException(string message) : Exception(message);

/// <summary>
/// Clasificador determinista para pruebas: no depende de heurísticas del BCL ni de drivers
/// concretos, así los tests de <c>RetryExecutor</c>/<c>FullAnalysisOrchestrator</c> controlan
/// exactamente qué se reintenta sin acoplarse a <see cref="HeuristicFailureClassifier"/>.
/// </summary>
internal sealed class TestFailureClassifier : IFailureClassifier
{
    public FailureKind Classify(Exception exception) => exception switch
    {
        TransientTestException => FailureKind.Transient,
        PermissionTestException => FailureKind.Permission,
        _ => FailureKind.Permanent
    };
}
