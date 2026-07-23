# ADR-008 — Gestión de claves local con master key externa al metadata store

**Estado:** aceptada (v2: crypto_key unificada; KeyHandle opaco en contratos)

## Contexto
Cero servicios externos ⇒ no hay KMS. La revisión (pregunta 4) detectó dos
problemas en v1: material de clave descifrado viajaba por `MaskingContext`
(contrato de dominio), y la clave HMAC de firmas era una referencia colgante en
el DDL.

## Decisión
Las claves (de masking y de firma MinHash) viven en la tabla unificada
`crypto_key`, cifradas con una **master key que vive fuera de PostgreSQL**
(variable de entorno / fichero protegido / DPAPI en Windows). Cada clave lleva
un key-check-value para detectar una master key incorrecta antes de producir
basura determinista. En los contratos de dominio solo circula un **`KeyHandle`
opaco** emitido por `IKeyVault`; únicamente el adaptador de infraestructura lo
resuelve a material, que existe solo en memoria durante el run.

## Alternativas descartadas
- **Claves en claro en el metadata store:** un dump de la base permite revertir
  el masking por fuerza bruta de diccionario.
- **Exigir HSM/KMS:** viola la restricción de cero dependencias.
- **Material de clave en el contexto de dominio (v1):** fuga de infraestructura
  y superficie de exposición innecesaria.

## Consecuencias
La pérdida de la master key rompe la consistencia futura (nuevos runs no
reproducirán las máscaras de runs pasados) aunque no expone datos; el runbook
de backup de la master key es documentación de primera clase y su verificación
es paso obligatorio del onboarding. Rotar claves implica re-enmascarar destinos
completos — operación mayor, documentada.
