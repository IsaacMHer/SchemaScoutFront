-- ============================================================================
-- SchemaScout — Usuarios, roles y audit log (capa WebApi)
-- Self-hosted, un solo tenant, pero con usuarios y roles: la autenticación es JWT
-- emitido contra app_user; toda operación sobre datos sensibles (credenciales de
-- fuentes, políticas de masking, revisión de hipótesis, gestión de usuarios) deja
-- una fila en audit_log.
-- ============================================================================

CREATE TABLE app_user (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    username        text NOT NULL UNIQUE,
    -- hash BCrypt; la contraseña en claro nunca cruza esta capa ni se registra en logs.
    password_hash   text NOT NULL,
    role            text NOT NULL CHECK (role IN ('admin','analyst','readonly')),
    is_active       boolean NOT NULL DEFAULT true,
    created_at      timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE audit_log (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    occurred_at     timestamptz NOT NULL DEFAULT now(),
    actor_username  text NOT NULL,
    actor_role      text NOT NULL,
    -- vocabulario de dominio, p.ej. 'data_source.rotate_secret', 'hypothesis.confirm',
    -- 'masking_policy.activate' — nunca la ruta HTTP cruda.
    action          text NOT NULL,
    entity_type     text NOT NULL,
    entity_id       text,
    -- detalle estructurado de la operación; nunca credenciales ni material de clave en claro.
    detail          jsonb,
    outcome         text NOT NULL DEFAULT 'success' CHECK (outcome IN ('success','failure'))
);
CREATE INDEX ix_audit_log_entity ON audit_log (entity_type, entity_id);
CREATE INDEX ix_audit_log_date ON audit_log (occurred_at DESC);
