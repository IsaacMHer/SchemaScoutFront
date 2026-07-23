namespace SchemaScout.Domain.Orchestration;

/// <summary>
/// Registro en proceso de los <see cref="CancellationTokenSource"/> de los jobs en ejecución
/// (ADR-013). Es lo que hace que cancelar desde la UI aborte de verdad la consulta en curso: el
/// token registrado aquí es el mismo que <see cref="FullAnalysisOrchestrator"/> pasa a
/// <c>ISchemaIntrospector</c>/<c>IRelationshipInferenceEngine</c>, y esos puertos ya lo respetan
/// hasta el driver ADO.NET (que traduce la cancelación en un cancel real contra el servidor, no en
/// dejar de leer resultados en el próximo checkpoint). Solo tiene efecto sobre un job que se está
/// ejecutando EN ESTE proceso; la bandera durable <see cref="AnalysisJob.CancellationRequested"/> es
/// la que ven otras réplicas o la UI tras un reinicio.
/// </summary>
public interface IAnalysisJobCancellationSignal
{
    /// <summary>Registra el job como en ejecución en este proceso y devuelve una fuente vinculada al token del host.</summary>
    CancellationTokenSource Register(Guid jobId, CancellationToken linkedTo);

    void Unregister(Guid jobId);

    /// <summary>
    /// Cancela el token del job si está registrado en este proceso. Devuelve <c>false</c> si el job
    /// no se está ejecutando aquí (sigue en cola, o corre en otra réplica) — en ese caso la bandera
    /// durable sigue siendo la única señal disponible.
    /// </summary>
    bool RequestCancellation(Guid jobId);
}
