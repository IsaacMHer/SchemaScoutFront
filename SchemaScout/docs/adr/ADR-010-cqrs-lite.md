# ADR-010 — CQRS-lite: agregados solo en escritura, read models en lectura

**Estado:** aceptada (nueva en v2)

## Contexto
Revisión, pregunta 1: `SchemaSnapshot` con 800 tablas / 15.000 columnas es un
agregado válido para la captura (inmutable, se construye completo, ~8–15 MB en
memoria), pero rehidratarlo para cada caso de uso de lectura (explorar el
esquema, servir el grafo, listar hipótesis, calcular diffs) degradaría todas
las consultas y cargaría el metadata store con lecturas masivas innecesarias.

## Decisión
Los agregados se materializan **únicamente** en comandos que mutan estado
protegido por invariantes (confirmar hipótesis, editar política, registrar
DataSource) y en los procesos de captura e inferencia. Todos los casos de uso
de consulta usan read models: SQL directo (Dapper o equivalente) contra el
metadata store, definidos en la capa de aplicación, devolviendo DTOs de
lectura. El diff entre snapshots se ejecuta como consulta SQL (ver
`architecture.md` §7), no cargando dos agregados. El grafo se sirve por
vecindarios (k saltos) y vistas filtradas, nunca completo por defecto.

## Alternativas descartadas
- **Repositorio único que siempre rehidrata el agregado:** puro DDD de manual,
  O(tamaño del esquema) por consulta trivial.
- **CQRS completo con proyecciones materializadas y eventos:** complejidad
  injustificada — el metadata store ya es la proyección (los snapshots son
  inmutables; no hay desnormalización que mantener).

## Consecuencias
Dos rutas de acceso a datos que mantener coherentes; mitigado porque las tablas
de snapshot son inmutables (una read model sobre datos inmutables no puede
desincronizarse). Las invariantes siguen protegidas: ninguna escritura elude
los agregados.
