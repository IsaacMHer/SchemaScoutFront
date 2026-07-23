# ADR-004 — Firmas MinHash en vez de persistir valores muestreados

**Estado:** aceptada

## Contexto
El índice de Jaccard requiere comparar valores reales del cliente,
potencialmente PII. Persistir muestras crudas convertiría el metadata store en
un objetivo de exfiltración.

## Decisión
Durante el muestreo se calcula en memoria una firma MinHash (k=128) sobre el
HMAC de cada valor, y solo la firma se persiste (`column_signature`). El Jaccard
y el containment entre columnas se estiman comparando firmas, sin re-leer la
fuente. Las claves HMAC de firma viven en `crypto_key` con `purpose='signature'`.

## Alternativas descartadas
- **Persistir valores crudos:** inaceptable por privacidad.
- **No persistir nada y recomputar contra la réplica:** cada re-evaluación o
  comparación nueva costaría lecturas a infraestructura del cliente.

## Consecuencias
El Jaccard es una estimación (error estándar ≈ 1/√k ≈ 9% con k=128) —
suficiente para rankear hipótesis, no para afirmaciones exactas; la UI lo
presenta como estimación. Comparar columnas de snapshots distintos requiere la
misma clave HMAC de firma. Comparar N columnas ya muestreadas es O(N²) sobre
firmas en memoria, no contra la fuente (clave para el riesgo R7).
