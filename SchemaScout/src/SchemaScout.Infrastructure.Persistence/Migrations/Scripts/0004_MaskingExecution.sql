-- ============================================================================
-- SchemaScout — Pipeline de ejecución de enmascaramiento (ADR-014)
-- Destinos registrados (masked_target), checkpoint por tabla (masking_run_table)
-- y las columnas que masking_run necesitaba para dejar de ser solo un log de
-- auditoría inerte y pasar a ser el estado real de un run ejecutable.
-- ============================================================================

-- =========================================================
-- Destinos de escritura (ADR-014 §A). Tipo DISTINTO de data_source a propósito:
-- cruzar fuente y destino es un error de compilación en el dominio (mitigación #1).
-- =========================================================
CREATE TABLE masked_target (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name            text NOT NULL UNIQUE,
    engine          text NOT NULL CHECK (engine IN ('mysql','sqlserver','postgresql')),
    host            text NOT NULL,
    port            int  NOT NULL,
    database_name   text NOT NULL,
    secret_ref      text NOT NULL,          -- referencia al secret store local, nunca credenciales
    status          text NOT NULL DEFAULT 'registered'
                    CHECK (status IN ('registered','verified','retired')),
    verified_at     timestamptz,
    created_at      timestamptz NOT NULL DEFAULT now()
);

-- =========================================================
-- masking_run gana lo que le faltaba para ser un run ejecutable (antes solo era
-- el log de auditoría de §4.5 arquitectura, sin worker ni agregado que lo escribiera).
-- =========================================================
ALTER TABLE masking_run
    ADD COLUMN target_id uuid REFERENCES masked_target(id),
    ADD COLUMN sink_kind text CHECK (sink_kind IN ('direct_update','sql_script','export')),
    -- mapa dominio → key_version fijado al arrancar el run (masking-engine.md §5.3/§8.4).
    -- Hoy espejo de scheme_versions: no existe todavía rotación de clave independiente del esquema.
    ADD COLUMN key_versions jsonb NOT NULL DEFAULT '{}'::jsonb,
    ADD COLUMN requested_at timestamptz NOT NULL DEFAULT now(),
    -- bandera durable: el registro en proceso (IMaskingRunCancellationSignal) es lo que aborta
    -- el lote en curso; esta columna es lo que sobrevive a un reinicio y lo que ve la UI.
    ADD COLUMN cancellation_requested boolean NOT NULL DEFAULT false,
    ADD COLUMN cancellation_requested_at timestamptz;

-- started_at ya no es "el momento en que se creó la fila": un run nace Queued y arranca después.
ALTER TABLE masking_run ALTER COLUMN started_at DROP NOT NULL;
ALTER TABLE masking_run ALTER COLUMN started_at DROP DEFAULT;

-- Vocabulario de estado alineado con analysis_job (ADR-013): 'queued' nuevo, 'complete' → 'completed'.
UPDATE masking_run SET status = 'completed' WHERE status = 'complete';
ALTER TABLE masking_run DROP CONSTRAINT masking_run_status_check;
ALTER TABLE masking_run ADD CONSTRAINT masking_run_status_check
    CHECK (status IN ('queued','running','completed','failed','cancelled'));
ALTER TABLE masking_run ALTER COLUMN status SET DEFAULT 'queued';

ALTER TABLE masking_run ALTER COLUMN target_id SET NOT NULL;
ALTER TABLE masking_run ALTER COLUMN sink_kind SET NOT NULL;

CREATE INDEX ix_masking_run_status ON masking_run (status);
CREATE INDEX ix_masking_run_policy ON masking_run (policy_id, requested_at DESC);

-- =========================================================
-- Checkpoint por tabla (ADR-014 §E): unidad de reanudación. El checkpoint se
-- escribe DESPUÉS del commit del lote en destino — nunca antes.
-- =========================================================
CREATE TABLE masking_run_table (
    run_id          uuid NOT NULL REFERENCES masking_run(id) ON DELETE CASCADE,
    schema_name     text NOT NULL,
    table_name      text NOT NULL,
    status          text NOT NULL DEFAULT 'pending'
                    CHECK (status IN ('pending','running','done','failed','skipped')),
    ordering_key    jsonb,          -- columnas de la clave de paginación elegida; NULL = pasada única
    last_key        jsonb,          -- checkpoint: última clave COMPROMETIDA en destino
    rows_processed  bigint NOT NULL DEFAULT 0,
    invalid_values  bigint NOT NULL DEFAULT 0,   -- desvíos a token por invalidez (masking-engine.md §4)
    started_at      timestamptz,
    finished_at     timestamptz,
    error_detail    text,
    PRIMARY KEY (run_id, schema_name, table_name)
);
