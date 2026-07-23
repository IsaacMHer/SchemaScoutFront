-- ============================================================================
-- SchemaScout — Orquestación de análisis completo (ADR-013)
-- Un job encadena captura de snapshot + inferencia como una sola unidad de trabajo
-- de larga duración (~20 min), ejecutada por un BackgroundService en proceso.
-- ============================================================================

CREATE TABLE analysis_job (
    id                          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    data_source_id              uuid NOT NULL REFERENCES data_source(id),
    status                      text NOT NULL DEFAULT 'queued'
                                CHECK (status IN ('queued','running','completed','failed','cancelled')),
    -- fase activa; NULL mientras está en cola. La reanudación tras un reinicio siempre
    -- re-arranca la fase completa (snapshot e inferencia no tienen checkpoints internos:
    -- §6.1/§6.2 arquitectura, un snapshot o un run se produce completo o no se produce).
    phase                       text CHECK (phase IN ('snapshot','inference')),
    -- porcentaje DENTRO de la fase activa (0..100), no una ponderación global del job.
    progress_percent            real NOT NULL DEFAULT 0,
    progress_message            text,
    -- IntrospectionOptions + InferenceOptions + RetryPolicy del job (FullAnalysisOptions serializado).
    options                     jsonb NOT NULL,
    snapshot_id                 uuid REFERENCES schema_snapshot(id),
    inference_run_id            uuid REFERENCES inference_run(id),
    requested_at                timestamptz NOT NULL DEFAULT now(),
    started_at                  timestamptz,
    finished_at                 timestamptz,
    -- bandera durable: el registro en proceso (IAnalysisJobCancellationSignal) es lo que aborta
    -- la consulta en curso; esta columna es lo que sobrevive a un reinicio y lo que ve la UI.
    cancellation_requested      boolean NOT NULL DEFAULT false,
    cancellation_requested_at   timestamptz,
    -- intentos de la fase activa (se resetea a 0 al iniciar una fase nueva).
    attempt                     int NOT NULL DEFAULT 0,
    last_error                  text,
    -- nunca 'permission' llega aquí habiendo reintentado: la clasificación decide antes del reintento.
    last_error_kind             text CHECK (last_error_kind IN ('transient','permission','permanent'))
);
CREATE INDEX ix_analysis_job_status ON analysis_job (status);
CREATE INDEX ix_analysis_job_source ON analysis_job (data_source_id, requested_at DESC);
