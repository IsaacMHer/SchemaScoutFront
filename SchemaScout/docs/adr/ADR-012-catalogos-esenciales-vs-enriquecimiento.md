# ADR-012 — Catálogos esenciales frente a catálogos de enriquecimiento

**Estado:** aceptada (nueva en la fase de introspección)

## Contexto
Dos requisitos del diseño se contradicen en apariencia. ADR-001 y §4.2 exigen que un snapshot
sea completo y consistente o no exista ("nunca un snapshot parcial"). ADR-006 exige que la
captura funcione con un usuario de solo lectura y **degrade con gracia** si le faltan permisos
sobre algún catálogo, reportando qué no pudo leer en vez de fallar por completo. Caso real
que fuerza la decisión: en SQL Server, `db_datareader` no incluye `VIEW DATABASE STATE`, así
que `sys.dm_db_partition_stats` —de donde salen las estimaciones de filas— falla para
exactamente el tipo de credencial que el producto recomienda usar.

## Decisión
Los catálogos se clasifican en dos categorías con tratamiento distinto:

- **Esenciales** (tablas y columnas): definen la identidad y la estructura de la fotografía.
  Sin ellos no hay snapshot. Un fallo se propaga como `CatalogUnavailableException`.
- **De enriquecimiento** (índices, FKs declaradas, estimaciones de filas, comentarios): añaden
  señal para fases posteriores, pero su ausencia no hace inconsistente lo capturado. Un fallo
  se registra como `CatalogGap` (catálogo, impacto en vocabulario de dominio, motivo del motor)
  y la captura continúa.

La cancelación del llamante nunca se traga: se propaga siempre, también en los pasos
degradables. `SchemaSnapshot.IsComplete` expresa si hubo huecos, y estos se persisten junto al
snapshot para que las fases siguientes sepan con qué evidencia trabajan.

## Alternativas descartadas
- **Todo o nada:** el producto se volvería inusable con la credencial mínima que él mismo
  recomienda; el usuario acabaría concediendo permisos de más, contradiciendo ADR-006.
- **Todo degradable:** un snapshot sin columnas no es una fotografía incompleta, es otra cosa;
  las fases siguientes no tienen forma de distinguir "vacío" de "no legible".
- **Reintentar con permisos elevados:** SchemaScout no pide más permisos de los concedidos.

## Consecuencias
La consistencia del snapshot sigue garantizada (`SchemaSnapshot.Create` valida invariantes en
ambos casos), pero deja de implicar riqueza: un snapshot válido puede no tener índices ni
estimaciones. Las fases siguientes deben leer `Gaps` antes de sacar conclusiones — en
particular la inferencia, cuya poda por cardinalidad depende de los índices (ADR-007), y el
presupuesto de muestreo, que prioriza por tamaño de tabla (ADR-009). La UI debe mostrar los
huecos en la ficha del snapshot: un hueco silencioso sería peor que el fallo que evita.
