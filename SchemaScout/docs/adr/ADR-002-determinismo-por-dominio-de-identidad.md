# ADR-002 — Determinismo por dominio de identidad, con esquema versionado

**Estado:** aceptada (v2: scheme_version + canonicalización declarativa persistida)

## Contexto
El mismo valor debe enmascararse igual en todas las tablas donde aparezca o los
joins se rompen. Además (v2, revisión pregunta 5): el contrato de determinismo
(algoritmo + canonicalización + tweak) es **la decisión más cara de revertir**
del sistema — una vez que los clientes generan entornos enmascarados y
construyen fixtures sobre ellos, cualquier cambio silencioso invalida la
consistencia con todo lo generado antes.

## Decisión
La clave y el tweak de FPE se asignan al `IdentityDomain`; todas sus columnas
los comparten (invariante del agregado `MaskingPolicy`). El contrato completo de
determinismo se **versiona y persiste**: `scheme_version` por dominio, reglas de
canonicalización declarativas en `identity_domain.canonicalization` (no
implícitas en el código), y cada `MaskingRun` registra los scheme_version
efectivos. La canonicalización de case folding se **deriva de las collations
capturadas** en el snapshot: si el dominio incluye alguna columna
case-insensitive, todo el dominio hace case folding.

## Alternativas descartadas
- **Tweak por columna:** máxima higiene criptográfica, rompe la integridad
  referencial por construcción.
- **Tweak global único:** preserva joins pero permite correlacionar dominios que
  no deberían correlacionarse.
- **Canonicalización implícita en el código:** un refactor inocente cambiaría
  las máscaras de forma silenciosa e indetectable.

## Consecuencias
La calidad del masking depende del mapeo de dominios, que depende de las
relaciones confirmadas: inferencia, revisión humana y masking quedan encadenados
deliberadamente. Cambiar el esquema de determinismo es siempre una decisión
explícita (bump de `scheme_version`) con consecuencia documentada: los destinos
generados con versiones distintas no son consistentes entre sí.
