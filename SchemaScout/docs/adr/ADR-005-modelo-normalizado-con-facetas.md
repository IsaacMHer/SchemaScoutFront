# ADR-005 — Modelo normalizado con tipo nativo y facetas como vía de escape

**Estado:** aceptada (v2: añade type_facets y collation por columna)

## Contexto
Tres motores con metadatos incompatibles. La revisión (pregunta 3) demostró que
un enum plano de tipos normalizados pierde información que **sí** importa:
miembros de un ENUM (el masking debe producir miembros válidos), tipo de
elemento de un array de PG, `unsigned` de MySQL, escala fija de `MONEY`,
y la collation por columna (case-insensitivity afecta al determinismo del
masking, ver ADR-002).

## Decisión
Cada columna captura **tres niveles**: `normalized_type` (enum interno, única
moneda del dominio), `native_type` (crudo, vía de escape) y `type_facets`
(jsonb estructurado: `enum_members`, `array_of`, `unsigned`, `fixed_scale`,
`case_insensitive`), más `collation_name`. Un `ISchemaIntrospector` por motor.
El snapshot registra `model_version`. Arrays: excluidos de la inferencia en v1
(documentado), enmascarados por elemento. Tipos sin equivalente
(`sql_variant`, `citext`): `other` + regla de masking explícita obligatoria,
nunca passthrough silencioso.

## Alternativas descartadas
- **Scaffolding de un ORM (EF) como introspector:** su modelo sirve a la
  generación de código, no al diffing ni a la inferencia.
- **Modelo por motor sin normalizar:** inferencia y diff escritos tres veces.
- **Enum plano sin facetas (v1):** rompía el masking de ENUMs y la
  canonicalización collation-aware.

## Consecuencias
La normalización sigue perdiendo a propósito lo que no afecta a inferencia ni
masking; lo que sí afecta vive en facetas consultables. `model_version` +
`native_type` + facetas permiten re-derivar la normalización sobre snapshots
viejos sin acceso a la fuente (riesgo R8); el diff rechaza comparar
`model_version` distintos sin re-derivación previa.
