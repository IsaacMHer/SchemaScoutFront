# ADR-007 — Pipeline de evidencias con blocking y confirmación humana

**Estado:** aceptada (v2: blocking de candidatos con topes duros)

## Contexto
La inferencia heurística tendrá falsos positivos (columnas `status_id` que se
parecen a todo) y falsos negativos. Además (v2, revisión pregunta 1): con
15.000 columnas, el producto cartesiano de pares son 225M comparaciones — la
generación de candidatos no puede ser O(C²).

## Decisión
Pipeline de evidencias independientes (nombre, tipo, cardinalidad,
containment/Jaccard) combinadas en un score con pesos configurables por run.
La generación de candidatos usa **blocking**: solo columnas únicas o casi únicas
(dato ya presente en el snapshot, coste cero) son candidatas a padre; los pares
se forman por buckets de tipo normalizado compatible + tokens de nombre, con
topes duros en `InferenceOptions` (`MaxParentCandidatesPerColumn`, default 20;
`MaxHypothesesPerChildColumn`, default 5). Solo los supervivientes llegan a la
etapa cara de muestreo. **Ninguna relación inferida se usa para construir
IdentityDomains ni se presenta como relación a secas hasta que un humano la
confirma.** El grafo distingue declaradas / confirmadas / propuestas.

## Alternativas descartadas
- **Auto-confirmar sobre un umbral alto:** un falso positivo confirmado fusiona
  dominios de identidad incorrectamente; el coste asimétrico justifica al humano.
- **Score de caja negra (modelo entrenado):** inexplicable ante el revisor y sin
  datos de entrenamiento realistas al inicio.
- **Producto cartesiano con poda posterior (v1):** no escala a esquemas legacy
  grandes.

## Consecuencias
El cuello de botella se traslada a la revisión humana: la UI de revisión
(ordenar por score, evidencia desglosada, re-evaluar con más muestra) es parte
del núcleo del producto. Los topes de blocking pueden dejar fuera relaciones
reales en esquemas con naming caótico — mitigable subiendo topes en un re-run
dirigido a un subconjunto de tablas.
