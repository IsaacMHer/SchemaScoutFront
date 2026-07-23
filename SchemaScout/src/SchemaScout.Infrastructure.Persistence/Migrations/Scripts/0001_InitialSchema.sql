-- ============================================================================
-- SchemaScout — Metadata Store (PostgreSQL)
-- Versión 2 (2026-07-18), post-revisión de diseño.
-- Cambios v1→v2:
--   * object_hash es hash CANÓNICO: excluye el nombre propio del objeto
--     (habilita detección de renombres por match de hash).
--   * native_object_id en tablas y columnas (oid/attnum en PG,
--     object_id/column_id en SQL Server; NULL en MySQL).
--   * snapshot_column: + collation, + type_facets (enum members, array_of,
--     unsigned, fixed_scale...).
--   * Nueva tabla object_rename: ledger de renombres con confirmación humana.
--   * crypto_key unifica claves de masking y de firma (fix de la referencia
--     colgante hmac_key_id de v1).
--   * identity_domain: + scheme_version y canonicalization declarativa.
--   * snapshot_column.normalized_type: CHECK alineado con CanonicalDataType;
--     + mapping_policy y mapping_note (espejo de MappingPolicy).
-- Cambios de la fase de introspección:
--   * snapshot_catalog_gap: huecos de catálogo por snapshot (ADR-012).
--   * snapshot_table: + object_kind (table|view), owner_name, table_comment.
--   * snapshot_index: + is_primary_key, is_clustered.
--   * snapshot_foreign_key: + on_delete, on_update.
--   * snapshot_column: + is_auto_increment, is_computed, column_comment.
-- ============================================================================

-- =========================================================
-- Fuentes de datos
-- =========================================================
CREATE TABLE data_source (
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
-- Snapshots de esquema (inmutables una vez status = 'complete')
-- =========================================================
CREATE TABLE schema_snapshot (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    data_source_id  uuid NOT NULL REFERENCES data_source(id),
    captured_at     timestamptz NOT NULL DEFAULT now(),
    engine_version  text NOT NULL,           -- p.ej. 'MySQL 5.7.44'
    model_version   int  NOT NULL,           -- versión del modelo normalizado (ADR-005)
    content_hash    bytea NOT NULL,          -- hash del snapshot completo
    status          text NOT NULL DEFAULT 'capturing'
                    CHECK (status IN ('capturing','complete','failed'))
);
CREATE INDEX ix_snapshot_source_date ON schema_snapshot (data_source_id, captured_at DESC);

-- Catálogos que la captura no pudo leer (ADR-012). Un snapshot con huecos es válido y
-- consistente, pero menos rico: las fases siguientes deben consultarlos antes de concluir.
CREATE TABLE snapshot_catalog_gap (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    snapshot_id     uuid NOT NULL REFERENCES schema_snapshot(id) ON DELETE CASCADE,
    catalog_name    text NOT NULL,           -- 'indexes', 'foreign_keys', 'row_counts', 'comments'
    impact          text NOT NULL,           -- consecuencia en vocabulario de dominio
    reason          text NOT NULL            -- mensaje del motor, sin credenciales
);
CREATE INDEX ix_catalog_gap_snapshot ON snapshot_catalog_gap (snapshot_id);

CREATE TABLE snapshot_table (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    snapshot_id         uuid NOT NULL REFERENCES schema_snapshot(id) ON DELETE CASCADE,
    schema_name         text NOT NULL,
    table_name          text NOT NULL,
    object_kind         text NOT NULL DEFAULT 'table' CHECK (object_kind IN ('table', 'view')),
    owner_name          text,
    table_comment       text,
    -- hash canónico de la ESTRUCTURA (columnas, tipos, facetas, PK),
    -- EXCLUYENDO el nombre de la tabla: un renombre puro conserva el hash.
    object_hash         bytea NOT NULL,
    -- id estable del motor si existe (pg: oid; sqlserver: object_id; mysql: NULL)
    native_object_id    text,
    row_count_est       bigint,
    UNIQUE (snapshot_id, schema_name, table_name)
);
CREATE INDEX ix_snaptable_hash ON snapshot_table (snapshot_id, object_hash);

CREATE TABLE snapshot_column (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    table_id            uuid NOT NULL REFERENCES snapshot_table(id) ON DELETE CASCADE,
    ordinal             int  NOT NULL,
    column_name         text NOT NULL,
    native_type         text NOT NULL,       -- 'nvarchar(50)', 'tinyint unsigned', 'money', 'int[]'
    -- Espejo de CanonicalDataType (SchemaScout.Domain.TypeSystem). Cambiar este CHECK
    -- exige subir model_version en schema_snapshot (ADR-005).
    normalized_type     text NOT NULL CHECK (normalized_type IN
                        ('integer','decimal','float','boolean','text','binary','uuid',
                         'date','time','datetime','datetimeoffset','interval','json','xml',
                         'enumeration','set','array','composite','spatial','network','range',
                         'bitstring','unsupported')),
    -- Espejo de MappingPolicy: política declarada con la que se normalizó este tipo.
    -- 'requires_explicit_masking_rule' y 'unsupported' impiden el passthrough silencioso.
    mapping_policy      text NOT NULL DEFAULT 'exact' CHECK (mapping_policy IN
                        ('exact','lossy_documented','requires_explicit_masking_rule','unsupported')),
    -- Motivo de la pérdida o de la restricción cuando mapping_policy <> 'exact'.
    mapping_note        text,
    -- facetas estructuradas que la normalización plana perdería:
    --   {"enum_members":["a","b"]} | {"array_of":"integer"} | {"unsigned":true}
    --   | {"fixed_scale":4,"money":true} | {"case_insensitive":true}
    type_facets         jsonb NOT NULL DEFAULT '{}'::jsonb,
    collation_name      text,                -- collation efectiva de la columna, si aplica
    max_length          int,
    numeric_precision   int,
    numeric_scale       int,
    is_nullable         boolean NOT NULL,
    is_primary_key      boolean NOT NULL DEFAULT false,
    -- IDENTITY / AUTO_INCREMENT / nextval(): el destino no debe recibir el valor enmascarado.
    is_auto_increment   boolean NOT NULL DEFAULT false,
    is_computed         boolean NOT NULL DEFAULT false,
    column_comment      text,
    default_expr        text,
    -- hash canónico de la definición (tipo, facetas, nullability, default),
    -- EXCLUYENDO el nombre de la columna.
    object_hash         bytea NOT NULL,
    -- id nativo estable si existe (pg: attnum; sqlserver: column_id; mysql: NULL)
    native_object_id    text,
    -- estadísticas capturadas durante la introspección (para inferencia)
    distinct_count_est  bigint,
    null_fraction       real,
    UNIQUE (table_id, column_name)
);

CREATE TABLE snapshot_foreign_key (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    snapshot_id     uuid NOT NULL REFERENCES schema_snapshot(id) ON DELETE CASCADE,
    constraint_name text NOT NULL,
    child_schema    text NOT NULL,
    child_table     text NOT NULL,
    parent_schema   text NOT NULL,
    parent_table    text NOT NULL,
    on_delete       text,                    -- CASCADE, SET NULL, NO ACTION, ...
    on_update       text
);

CREATE TABLE snapshot_foreign_key_column (   -- soporta FKs compuestas
    foreign_key_id  uuid NOT NULL REFERENCES snapshot_foreign_key(id) ON DELETE CASCADE,
    position        int  NOT NULL,
    child_column    text NOT NULL,
    parent_column   text NOT NULL,
    PRIMARY KEY (foreign_key_id, position)
);

CREATE TABLE snapshot_index (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    table_id        uuid NOT NULL REFERENCES snapshot_table(id) ON DELETE CASCADE,
    index_name      text NOT NULL,
    is_unique       boolean NOT NULL,
    is_primary_key  boolean NOT NULL DEFAULT false,
    -- Clustered en SQL Server y PK de InnoDB en MySQL; siempre false en PostgreSQL.
    is_clustered    boolean NOT NULL DEFAULT false,
    columns         jsonb NOT NULL           -- [{"name":"...", "position":1, "descending":false}, ...]
);

-- =========================================================
-- Claves criptográficas (ADR-008)
-- Material siempre cifrado con la master key, que vive FUERA de esta base.
-- =========================================================
CREATE TABLE crypto_key (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    purpose         text NOT NULL CHECK (purpose IN ('masking','signature')),
    algorithm       text NOT NULL,           -- 'ff1-aes256', 'hmac-sha256'
    encrypted_key   bytea NOT NULL,
    key_check_value bytea NOT NULL,          -- detecta master key incorrecta antes de producir basura
    created_at      timestamptz NOT NULL DEFAULT now(),
    status          text NOT NULL DEFAULT 'active'
                    CHECK (status IN ('active','retired'))
);

-- Firmas MinHash por columna (ADR-004): estiman Jaccard/containment entre
-- columnas sin persistir jamás valores crudos del cliente.
CREATE TABLE column_signature (
    column_id       uuid PRIMARY KEY REFERENCES snapshot_column(id) ON DELETE CASCADE,
    minhash         bytea NOT NULL,          -- k firmas de 8 bytes concatenadas (k=128)
    hmac_key_id     uuid NOT NULL REFERENCES crypto_key(id),
    sample_size     int  NOT NULL,
    sampled_at      timestamptz NOT NULL
);

-- =========================================================
-- Ledger de renombres (ADR-011)
-- Reconstruye la continuidad histórica cuando el cliente renombra objetos.
-- Detección: native_object_id > match de object_hash > declaración manual.
-- Nada se aplica sin confirmación humana.
-- =========================================================
CREATE TABLE object_rename (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    data_source_id      uuid NOT NULL REFERENCES data_source(id),
    object_kind         text NOT NULL CHECK (object_kind IN ('table','column')),
    old_schema          text NOT NULL,
    old_table           text NOT NULL,
    old_column          text,                -- NULL si object_kind = 'table'
    new_schema          text NOT NULL,
    new_table           text NOT NULL,
    new_column          text,
    from_snapshot_id    uuid REFERENCES schema_snapshot(id),
    to_snapshot_id      uuid REFERENCES schema_snapshot(id),
    detection           text NOT NULL CHECK (detection IN ('native_id','hash_match','manual')),
    status              text NOT NULL DEFAULT 'proposed'
                        CHECK (status IN ('proposed','confirmed','rejected')),
    confirmed_by        text,
    confirmed_at        timestamptz,
    CHECK (object_kind = 'table' OR (old_column IS NOT NULL AND new_column IS NOT NULL))
);
CREATE INDEX ix_rename_lookup ON object_rename (data_source_id, status, old_schema, old_table);

-- =========================================================
-- Inferencia de relaciones
-- =========================================================
CREATE TABLE inference_run (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    snapshot_id     uuid NOT NULL REFERENCES schema_snapshot(id),
    started_at      timestamptz NOT NULL DEFAULT now(),
    finished_at     timestamptz,
    options         jsonb NOT NULL,          -- pesos, umbrales, presupuesto, topes de blocking
    status          text NOT NULL DEFAULT 'running'
                    CHECK (status IN ('running','complete','failed','cancelled'))
);

CREATE TABLE relationship_hypothesis (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    run_id              uuid NOT NULL REFERENCES inference_run(id) ON DELETE CASCADE,
    -- identidad lógica, no FKs al snapshot: las hipótesis sobreviven al
    -- archivado de snapshots; el ledger de renombres las mantiene vigentes.
    child_schema        text NOT NULL,
    child_table         text NOT NULL,
    child_columns       text[] NOT NULL,     -- soporta hipótesis compuestas
    parent_schema       text NOT NULL,
    parent_table        text NOT NULL,
    parent_columns      text[] NOT NULL,
    name_similarity     real NOT NULL,
    jaccard_estimate    real,                -- estimación MinHash (error ~1/sqrt(k))
    containment_child   real,                -- |hijo ∩ padre| / |hijo|: señal dominante para FKs
    type_compatibility  real NOT NULL,
    composite_score     real NOT NULL,
    evidence            jsonb NOT NULL,      -- detalle por etapa del pipeline
    status              text NOT NULL DEFAULT 'proposed'
                        CHECK (status IN ('proposed','confirmed','rejected')),
    reviewed_by         text,
    reviewed_at         timestamptz,
    review_note         text
);
CREATE INDEX ix_hypothesis_run_score ON relationship_hypothesis (run_id, composite_score DESC);
CREATE INDEX ix_hypothesis_pending ON relationship_hypothesis (run_id) WHERE status = 'proposed';

-- =========================================================
-- Enmascaramiento
-- =========================================================
CREATE TABLE masking_policy (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    data_source_id  uuid NOT NULL REFERENCES data_source(id),
    name            text NOT NULL,
    version         int  NOT NULL,
    status          text NOT NULL DEFAULT 'draft'
                    CHECK (status IN ('draft','active','superseded')),
    created_at      timestamptz NOT NULL DEFAULT now(),
    UNIQUE (data_source_id, name, version)
);

CREATE TABLE identity_domain (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    policy_id       uuid NOT NULL REFERENCES masking_policy(id) ON DELETE CASCADE,
    name            text NOT NULL,           -- p.ej. 'customer-id'
    method          text NOT NULL CHECK (method IN
                    ('fpe_numeric','fpe_alphanumeric','domain_permutation',
                     'deterministic_token','redact')),
    -- descriptor del dominio de valores: alfabeto/radix y longitudes para FPE,
    -- o conjunto finito para domain_permutation
    format          jsonb NOT NULL,
    -- reglas de canonicalización DECLARATIVAS (trim, case folding, normalización
    -- numérica...): persistidas, no implícitas en el código (riesgo R11)
    canonicalization jsonb NOT NULL DEFAULT '{}'::jsonb,
    -- versión del contrato de determinismo: algoritmo + canonicalización + tweak.
    -- Cambiarla es una decisión explícita que invalida consistencia con runs previos.
    scheme_version  int  NOT NULL DEFAULT 1,
    key_id          uuid NOT NULL REFERENCES crypto_key(id),
    UNIQUE (policy_id, name)
);

CREATE TABLE masking_rule (
    id                  uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    policy_id           uuid NOT NULL REFERENCES masking_policy(id) ON DELETE CASCADE,
    schema_name         text NOT NULL,
    table_name          text NOT NULL,
    column_name         text NOT NULL,
    identity_domain_id  uuid REFERENCES identity_domain(id),  -- NULL => regla standalone
    method              text,                -- obligatorio si standalone; NULL si hereda del dominio
    params              jsonb,
    UNIQUE (policy_id, schema_name, table_name, column_name),
    CHECK (identity_domain_id IS NOT NULL OR method IS NOT NULL)
);

CREATE TABLE masking_run (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    policy_id       uuid NOT NULL REFERENCES masking_policy(id),
    snapshot_id     uuid NOT NULL REFERENCES schema_snapshot(id),
    sink_descriptor jsonb NOT NULL,          -- destino: dump, csv, base destino del usuario
    -- fotografía de los scheme_version efectivos por dominio en este run:
    -- {"customer-id": 1, "order-ref": 2} — auditabilidad del determinismo (R11)
    scheme_versions jsonb NOT NULL,
    started_at      timestamptz NOT NULL DEFAULT now(),
    finished_at     timestamptz,
    rows_processed  bigint NOT NULL DEFAULT 0,
    status          text NOT NULL DEFAULT 'running'
                    CHECK (status IN ('running','complete','failed','cancelled')),
    error_detail    text
);
