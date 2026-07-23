# SchemaScout · Visualizador de esquema

Frontend standalone (React 18 + TypeScript + Tailwind) para SchemaScout. Vive fuera del repo
`SchemaScout` — consume su API HTTP, nada más. Dos vistas (tabs en la barra superior):

1. **Grafo**: tablas y relaciones (FKs declaradas + inferidas), con panel de revisión de hipótesis.
2. **Políticas de enmascarado**: asignación de técnica de enmascarado por columna, tabla por tabla,
   con vista previa sobre valores de ejemplo y advertencias de columnas con posibles datos
   personales sin política. Ver `src/masking/`.

## Stack

- **React 18** + **TypeScript** + **Vite** + **Tailwind v4**.
- **Zustand** para estado global (selección, filtros, esquemas colapsados) — sin Context ni prop
  drilling.
- **TanStack Query** para data fetching: el grafo se trae completo una vez (metadatos, no filas —
  hasta ~800 tablas es JSON chico) y el filtrado por score/estado ocurre client-side; la evidencia
  de una hipótesis se trae on-demand solo cuando se selecciona una arista inferida.
- **react-force-graph-2d** para el grafo dirigido force-directed. Justificación abajo.

## react-force-graph vs D3 puro — decisión

**Elegido: `react-force-graph-2d`** (wrapper de `force-graph`, que a su vez usa `d3-force` para la
simulación física y `<canvas>` para el render).

Por qué, con la prioridad explícita de rendimiento de render sobre vistosidad:

1. **Render en Canvas, no SVG, desde el día uno.** Con 800 nodos + aristas, SVG (el default si se
   arma algo "D3 puro" a mano sin pensarlo) degrada mal pasados unos cientos de elementos DOM —
   cada nodo/arista es un elemento real que el navegador tiene que layoutear y pintar. Canvas es
   inmediato-mode: un solo elemento, redibujado por frame. `force-graph` ya resuelve esto.
2. **Hit-testing O(1) sin reimplementarlo.** `force-graph` mantiene un canvas offscreen indexado
   por color para picking de mouse — clic/hover en un nodo o arista es una lectura de píxel, no un
   recorrido de todos los nodos calculando distancias. Reimplementar esto a mano en D3 puro es
   semanas de trabajo para igualar lo que ya viene resuelto.
3. **Sigue siendo D3-force real por debajo.** No es una caja negra que sacrifica control: expone
   `d3Force('charge'|'link'|'center', ...)`, `d3AlphaDecay`, `cooldownTicks`, etc. Se pueden tunear
   las fuerzas exactamente igual que con D3 puro.
4. **Zoom/pan/drag ya vienen.** Con D3 puro hay que cablear `d3-zoom` + `d3-drag` a mano contra el
   canvas; con la librería es gratis y ya interactúa bien con el picking del punto 2.
5. **Sigue siendo 100% custom donde importa.** `nodeCanvasObject`/`linkCanvasObject` en modo
   `'after'` dan control total de pixel para el estilo de aristas por origen/confianza y el
   culling de labels por zoom (la palanca de rendimiento real a 800 nodos) — no hay pérdida de
   control ahí, solo se evita reimplementar el motor de render y el picking.

**Trade-off consciente:** una dependencia más pesada que D3 solo, y menos control de bajísimo nivel
sobre el pipeline de render que un canvas 100% artesanal. Para un visualizador de un solo propósito
con estas prioridades (render rápido a 800 nodos, no un producto de visualización genérico),
reimplementar quadtree + picking + zoom/pan a mano en D3 puro es tiempo que no compra nada que
`force-graph` no dé ya, y si algo llegara a quedarse corto, el escape hatch (`nodeCanvasObject`/
`linkCanvasObject`) sigue ahí.

## Estrategia de escala a 800 nodos

- **Clustering por esquema + colapso de grupos**: cada `schemaName` es un cluster colapsable. Un
  esquema con más de 15 tablas arranca colapsado (`AUTO_COLLAPSE_TABLE_THRESHOLD` en
  `store/graphStore.ts`); colapsado, se renderiza un solo nodo cluster en vez de N tablas, y las
  aristas que cruzan hacia/desde ese cluster se agregan en una sola (`graph/buildRenderGraph.ts`).
  Esta es la palanca principal: el grafo completo nunca se le pasa al canvas si hay clusters
  colapsados.
- **Culling de labels por zoom**: por debajo de `LABEL_ZOOM_THRESHOLD` no se dibuja texto por nodo
  — a 800 nodos, 800 strings por frame es el costo real a evitar, y además es ilegible a ese zoom.
- **Búsqueda con foco**: el buscador filtra la lista de tablas (virtualizada) y resalta coincidencias
  en el canvas; clickear una tabla la enfoca (`zoomToFit` acotado a ese nodo) y expande su esquema
  si estaba colapsado.
- **Virtualización**: el propio grafo es un canvas, no hay DOM que virtualizar ahí. Donde sí aplica
  es en el navegador de esquemas/tablas de la izquierda (`graph/SchemaBrowser.tsx`), que puede tener
  cientos de filas visibles simultáneamente si se expande todo — usa `react-window` (`List`) para
  montar solo las filas dentro del viewport.

## Estilo de aristas

- **Origen**: FK declarada = línea sólida gris; inferida = punteada (sólida si ya fue `confirmed`
  por un humano).
- **Confianza** (solo inferidas, por `compositeScore`): baja/media/alta/muy alta → color y grosor
  crecientes (`graph/confidence.ts`). Rechazadas se atenúan y quedan ocultas por defecto (toggle
  "Mostrar rechazadas").

## Panel lateral

Clic en una arista inferida trae `GET /api/relationships/{id}/evidence` (nuevo endpoint agregado en
el backend de SchemaScout para esta fase) y muestra el desglose por señal (containment, nombre,
tipo, cardinalidad, cobertura) con LLR/peso/rationale, más los botones Aceptar/Rechazar que llaman
`POST /api/inference-runs/{runId}/hypotheses/{id}/confirm|reject`. Clic en una FK declarada muestra
un panel liviano de solo información (no requiere revisión humana).

## Políticas de enmascarado (`src/masking/`)

Vista tabla-por-tabla: elegís una política (o creás un draft), navegás esquema → tabla, y para cada
columna asignás una técnica de enmascarado — heredando un `IdentityDomain` existente, creando uno
nuevo, o un método standalone (`RuleAssignmentPanel.tsx`).

- **Vista previa real**: el analista escribe sus propios valores de ejemplo (nunca datos reales del
  cliente) y `PreviewSection.tsx` los manda a `POST /api/masking-policies/{id}/preview` (endpoint
  nuevo agregado en el backend para esta fase) — corre el mismo `IMaskingProvider` y la misma clave
  que usaría un run real, así que el resultado es exacto, no una aproximación.
- **Advertencias de "datos personales sin política"**: la mitad "sin política" es 100% real —
  `ColumnTable.tsx` cruza las columnas del snapshot (`GET .../tables/{schema}/{table}/columns`)
  contra las reglas de la política (`GET /api/masking-policies/{id}`), client-side, porque
  `PolicyCoverageService` está documentado en la arquitectura pero nunca se implementó en el
  backend. La mitad "datos personales" es una **heurística de frontend, explícitamente no
  autoritativa** (`piiHeuristic.ts`, patrón sobre el nombre de columna) — el backend no tiene ningún
  concepto de PII/columna sensible (`docs/masking-engine.md` §6.8 lo marca como roadmap, no v1), así
  que esto no podía ser una proyección de datos reales como en el visualizador de grafo.
- **Reglas append-only**: `MaskingPolicy` (dominio) no expone forma de editar ni borrar una regla ya
  guardada, ni siquiera en Draft — es intencional, no un descuido (mismo diseño que
  `relationship_hypothesis`: transición sin retorno). La UI lo refleja: una columna con regla
  asignada se vuelve de solo lectura (`ExistingRuleView`); para cambiar de técnica hay que crear una
  nueva versión Draft de la política.
- **Métodos bloqueados**: `BoundedPerturbation`/`DateShift`/`CompositeFormat` están permitidos por el
  validador como standalone pero no tienen ruta de aprovisionamiento de clave hoy
  (`MaskingRuleResolver` los marca `RequiresUnprovisionedKey`); `DictionarySubstitution` no tiene
  `IMaskingProvider` implementado. El selector de método standalone los deshabilita con el motivo en
  vez de ocultarlos.

## Configuración

No hay build-time config: la URL de la API, el token Bearer, el Data Source ID, el Snapshot ID y el
Run ID (opcional — vacío = el backend resuelve el último run `complete` de ese snapshot) se cargan
desde la barra superior y persisten en `localStorage` (`store/settingsStore.ts`). El login contra
`POST /api/auth/login` queda fuera de alcance a propósito: se pega el token ya obtenido.

## Desarrollo

```bash
npm install
npm run dev      # http://localhost:5173
npm run build    # tsc -b && vite build
```
