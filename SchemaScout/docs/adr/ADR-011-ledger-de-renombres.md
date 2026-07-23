# ADR-011 — Ledger de renombres con confirmación humana (linaje diferido)

**Estado:** aceptada (nueva en v2)

## Contexto
Revisión, pregunta 2: el diff v1 por identidad lógica (nombre) convertía todo
renombre de tabla o columna en drop+add, rompiendo la continuidad histórica y
—más grave— huérfanando en silencio las reglas de masking y las hipótesis, que
se vinculan por nombre.

## Decisión
Ledger `object_rename` por data source. Detección en orden de confianza:
1. **Id nativo estable** (`native_object_id`: oid/attnum en PG,
   object_id/column_id en SQL Server) — certeza; MySQL no lo expone → cae al 2.
2. **Match de hash canónico** (posible porque `object_hash` excluye el nombre
   propio, ADR-001): tabla desaparecida + tabla aparecida con el mismo hash se
   proponen como renombre.
3. **Declaración manual** del revisor.

Nada se aplica sin **confirmación humana** (coherente con ADR-007). Al
confirmar: el diff reporta `renamed` en vez de drop+add; las reglas de política
e hipótesis se migran de forma auditada al nombre nuevo mediante un comando
sobre el agregado correspondiente.

## Alternativas descartadas
- **Ids de linaje de primera clase** (`lineage_id` estable por columna a través
  de snapshots): resuelve el problema en el modelo, pero contamina todas las
  tablas y contratos con una identidad sintética cuyo mantenimiento exige
  exactamente la misma detección de renombres que el ledger. **Diferida, no
  rechazada:** el ledger deja ruta de migración si el volumen de renombres la
  justifica.
- **Auto-aplicar renombres detectados por hash:** dos tablas estructuralmente
  idénticas (patrón común en legacy: tablas espejo, staging) producirían
  migraciones de política incorrectas.

## Estado de la implementación
La captura ya persigue `native_object_id`: oid/attnum en PostgreSQL y object_id/column_id en
SQL Server; MySQL lo deja en null y `EngineCapabilities.ExposesStableObjectIds` lo declara,
de modo que la detección cae al match por hash sin sorpresas.

## Consecuencias
Un renombre no confirmado sigue apareciendo como drop+add y
`PolicyCoverageService` lo señala como cobertura perdida — ruido visible que
empuja al revisor a resolver, en vez de corrupción silenciosa. En MySQL la
detección depende del hash: dos renombres simultáneos de tablas gemelas pueden
ambiguarse y requieren resolución manual.
