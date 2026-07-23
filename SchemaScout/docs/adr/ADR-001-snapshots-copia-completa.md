# ADR-001 — Snapshots por copia completa con hash canónico por objeto

**Estado:** aceptada (v2: hash canónico excluye el nombre del objeto)

## Contexto
Se necesita comparar el esquema de un cliente entre dos fechas, y (v2) detectar
renombres de tablas/columnas sin perder continuidad histórica.

## Decisión
Cada captura persiste el esquema completo. Cada tabla y columna lleva un
`object_hash` calculado sobre su **definición canónica excluyendo su propio
nombre** (estructura, tipos, facetas, PK / tipo, facetas, nullability, default).
El diff es un join por identidad lógica comparando hashes; un objeto renombrado
pero estructuralmente idéntico conserva su hash y es detectable (ver ADR-011).

## Alternativas descartadas
- **Almacenar solo deltas:** reconstruir el estado de una fecha exige reproducir
  la cadena completa; un delta corrupto envenena todo lo posterior.
- **Deduplicación content-addressable:** ahorra espacio pero complica cada consulta.
- **Incluir el nombre en el hash (v1):** convertía todo renombre en drop+add
  indistinguible de un cambio real.

## Consecuencias
Almacenamiento redundante pero pequeño (~15.000 filas de columna por snapshot en
el peor caso evaluado; 5,5M filas/año con capturas diarias — trivial para
PostgreSQL). Diff trivial e indexable. Cada snapshot es autosuficiente y
borrable de forma independiente. El hash canónico obliga a definir con precisión
la serialización canónica de una definición (parte del contrato del modelo,
versionada por `model_version`).
