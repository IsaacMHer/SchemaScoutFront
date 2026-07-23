# ADR-009 — Presupuesto de lectura explícito para el muestreo

**Estado:** aceptada

## Contexto
La inferencia lee valores de la réplica del cliente; una base legacy con cientos
de tablas podría recibir un escaneo masivo accidental.

## Decisión
Todo run de inferencia declara un `SamplingBudget` (máximo de filas y bytes por
columna y por run). El muestreo usa el mecanismo más barato de cada motor:
`TABLESAMPLE SYSTEM` en PostgreSQL y SQL Server; en MySQL, rangos aleatorios
sobre la PK cuando existe (`ORDER BY RAND()` es un table scan y está prohibido
en el catálogo de consultas). Agotado el presupuesto, el run termina con las
columnas muestreadas hasta entonces y lo reporta.

## Alternativas descartadas
- **Muestreo "hasta terminar" sin límite:** correcto estadísticamente,
  operacionalmente peligroso contra infraestructura ajena.

## Consecuencias
Algunas hipótesis quedarán con evidencia de valores incompleta (marcadas como
tales); `ReevaluateAsync` existe precisamente para ampliar muestra bajo demanda
del revisor humano.
