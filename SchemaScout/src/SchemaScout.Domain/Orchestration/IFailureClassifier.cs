using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Orchestration;

/// <summary>Cómo tratar un fallo capturado durante una fase del análisis (ADR-013).</summary>
public enum FailureKind
{
    /// <summary>Red/infraestructura: vale la pena reintentar con backoff.</summary>
    Transient,

    /// <summary>La credencial no tiene permiso para la operación: reintentar nunca lo arregla.</summary>
    Permission,

    /// <summary>Cualquier otro fallo (datos inconsistentes, bug): tampoco se reintenta.</summary>
    Permanent
}

/// <summary>
/// Clasifica una excepción para decidir si <see cref="RetryExecutor"/> debe reintentarla. Nunca se
/// reintenta un fallo de permisos (ADR-013). La implementación por defecto
/// (<see cref="HeuristicFailureClassifier"/>) solo conoce tipos del BCL; el adaptador de
/// infraestructura la decora con el conocimiento específico de cada driver de base de datos
/// (Npgsql/SqlClient/MySqlConnector ya exponen su propia bandera de transitoriedad).
/// </summary>
public interface IFailureClassifier
{
    FailureKind Classify(Exception exception);
}

/// <summary>
/// Clasificación por defecto basada solo en tipos del BCL y del dominio: no requiere conocer
/// ningún driver de base de datos concreto, así que vive aquí sin cruzar la frontera hexagonal.
/// </summary>
public sealed class HeuristicFailureClassifier : IFailureClassifier
{
    public FailureKind Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            ReadOnlyGuaranteeViolationException => FailureKind.Permission,
            UnauthorizedAccessException => FailureKind.Permission,
            // CatalogUnavailableException no conserva la excepción original del driver (el
            // introspector la envuelve sin InnerException), así que no se puede diferenciar red de
            // permisos aquí. Se trata conservadoramente como permiso: en la práctica un catálogo
            // esencial ilegible casi siempre es un privilegio faltante, y el costo de reintentar en
            // vano un error de permisos (minutos de espera) es peor que el de no reintentar un caso
            // raro de red genuinamente transitoria en un catálogo.
            CatalogUnavailableException => FailureKind.Permission,
            System.Net.Sockets.SocketException => FailureKind.Transient,
            System.IO.IOException => FailureKind.Transient,
            TimeoutException => FailureKind.Transient,
            _ => FailureKind.Permanent
        };
    }
}
