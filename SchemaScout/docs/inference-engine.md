# Diseño del motor de inferencia de relaciones (`InferencePipeline`)

**Versión 2** (2026-07-22; v1 2026-07-18). Diseño detallado del servicio de dominio que
implementa `IRelationshipInferenceEngine` (§6.2 de [architecture.md](architecture.md)).
Respeta y desarrolla ADR-004 (MinHash sin valores crudos), ADR-007 (blocking + confirmación
humana) y ADR-009 (presupuesto de muestreo). Los cambios de contrato que este diseño
requiere están consolidados en §8 (v1) y §9.6 (v2).

La v2 añade §9: la adquisición de muestras contra la fuente real del cliente. La v1 fijó
*qué* estimar y con qué precisión (§2), pero dejó sin diseñar el adaptador que ejecuta el
muestreo — el motor se calibró únicamente contra la base sintética del harness, y en
producción la fase de inferencia falla por ausencia de un `IColumnSamplerFactory` real.

---

## 1. Modelo de scoring (A)

### 1.1 Forma del modelo: log-odds calibrado, no combinación lineal

Se descartó la combinación lineal `Σ wᵢ·señalᵢ` por dos defectos:

1. **Es compensatoria:** un nombre perfecto podría compensar un containment de 0.3, cuando
   un 70% de valores huérfanos es evidencia casi disqualificante de FK.
2. **Los pesos serían números mágicos:** no hay unidad común entre "similitud de nombre
   0.8" y "containment 0.98", así que cualquier peso sería arbitrario.

El modelo adoptado expresa cada señal como una **razón de verosimilitud logarítmica (LLR)**
— cuánto más probable es observar esa evidencia si el par ES una FK que si no lo es — y
combina bajo independencia aproximada (naive Bayes con contribuciones acotadas):

```
score = σ( β₀ + Σᵢ wᵢ · LLRᵢ )        σ = sigmoide,  wᵢ = EvidenceWeights (default 1.0)
```

- `β₀ = ln(π/(1−π))` con `π` = tasa base de FKs verdaderas entre los pares que sobreviven
  el blocking. Estimación conservadora: cada columna hija tiene ≤ 20 padres candidatos y
  a lo sumo uno es correcto; no toda hija es FK → `π = 0.05`, `β₀ ≈ −2.94`.
- El score resultante **es interpretable como probabilidad posterior** bajo los supuestos
  declarados, no un índice ad-hoc. La UI puede desglosar: "containment 0.998 sobre 4,812
  valores distintos: LR ≈ 400:1; nombre 0.92: LR ≈ 12:1; …".
- Cumple la invariante del agregado `InferenceRun`: el score es función determinista del
  `EvidenceSet` y de los pesos del run.

**Por qué contribuciones acotadas (caps):** la independencia entre señales es optimista
(nombre y tipo correlacionan; los valores del sketch no son ensayos Bernoulli perfectamente
independientes). El cap de cada señal declara *el máximo de convicción que esa señal puede
aportar por sí sola*, y la razón entre caps ES la jerarquía de pesos, con justificación en
unidades comunes (log-odds) en vez de coeficientes sin dimensión.

### 1.2 Señales eliminatorias (gates) vs. señales ponderadas

No todo es un peso. Tres condiciones son **gates**: si fallan, el par no se genera o se
marca `Descartada` sin importar el resto:

| Gate | Condición | Justificación |
|------|-----------|---------------|
| Compatibilidad de tipos | `ITypeMapper` debe dar `Exact` o compatible-con-pérdida-documentada dentro de la misma familia normalizada (int↔bigint, varchar(10)↔varchar(20), decimal escala 0 ↔ int). Incompatibles (int↔uuid, fecha↔texto) no forman par. | Ninguna evidencia compensa una imposibilidad física del join. Las compatibilidades con pérdida son el pan de cada día legacy y solo restan −0.5 LLR. |
| Unicidad del padre | Unicidad estimada ≥ 0.95 (catálogo o KMV). | Una FK real apunta a algo único. El margen 0.95 tolera basura legacy (padres "casi únicos" sin PK declarada); la impureza se reporta en la evidencia. |
| Cardinalidad posible | `distinct(hija) ≤ 1.1 · distinct(padre)` | Si la hija tiene más valores distintos que el padre, la inclusión es imposible salvo huérfanos masivos. El 10% de margen absorbe error de estimación de cardinalidades. |

### 1.3 Descomposición de la evidencia de valores: containment y cobertura, no Jaccard crudo

**Respuesta a la pregunta 5 del enunciado: sí, la dependencia de inclusión debe pesar más
que el Jaccard, y además el Jaccard crudo no debería puntuarse directamente.** Argumento:

- La propiedad *definitoria* de una FK es `valores(hija) ⊆ valores(padre)` — la dependencia
  de inclusión. El **containment** `c = |H∩P| / |H|` es su estimador directo.
- El **Jaccard** `J = |H∩P| / |H∪P|` es simétrico: penaliza que el padre tenga valores no
  referenciados por la hija. Pero eso es lo *normal* en una FK real (el catálogo de
  clientes tiene 100k filas; los pedidos del último año referencian 5k). Un Jaccard bajo
  con containment alto no es evidencia en contra — es el perfil típico.
- Algebraicamente, `J` es una mezcla confundida de dos cantidades con significados
  distintos: containment `c` y **cobertura del padre** `r = |H∩P| / |P|`
  (`J = 1/(1/c + 1/r − 1)`). El modelo puntúa `c` (dominante) y `r` (secundaria) por
  separado; `J` se reporta en la evidencia como dato derivado, pero no se puntúa.

**La corrección crítica: el containment se deflacta por su probabilidad bajo azar (p₀).**
El talón de Aquiles del containment ingenuo es el mundo de los enteros densos: en una base
legacy con ids autoincrementales `1..n`, *cualquier* columna de enteros pequeños (un
`status` con valores 1–5) está contenida en *cualquier* PK densa grande. Ese containment
no es evidencia. Se modela con `p₀` = probabilidad de que un valor al azar del dominio de
la hija caiga en el padre por casualidad:

- **Enteros:** densidad del padre `δ = n_p / (max_p − min_p + 1)` si el rango de la hija
  cae dentro del rango del padre; escalada por el solapamiento de rangos si no.
  Padre denso 1..n → `p₀ ≈ 1` → el containment no discrimina.
- **UUID / texto codificado:** `p₀ ≈ n_p / |universo|` → prácticamente 0 → el containment
  de incluso pocas decenas de valores es evidencia casi concluyente.
- Refinamiento v2 (documentado, no v1): `p₀` empírico como la mediana del containment entre
  pares del mismo tipo rechazados por nombre en el propio run (null empírico autocalibrado).

### 1.4 Las señales, sus LLR y su justificación

**Containment (dominante).** Con `ĉ_low`/`ĉ_up` = cotas del IC 95% del containment
estimado y `d_eff` = número efectivo de valores distintos de la hija realmente testeados
(= `min(distintos muestreados, k del sketch)`):

```
LLR_cont = escala(d_eff) · g(ĉ) · descuento(p₀)

g:  ĉ_low ≥ 0.98 → +6      0.90–0.98 → +4      (rama positiva usa la cota inferior)
    ĉ_up  0.50–0.70 → −1    ĉ_up < 0.50 → −4    (rama negativa usa la cota superior)
    zona 0.70–0.90 → +1
escala(d_eff) = min(d_eff, 12) / 12         (evidencia plena requiere ≥ 12 valores)
descuento(p₀) = max(0, 1 − p₀/0.9)          (solo sobre la rama positiva)
```

Justificación del cap ±6: el LLR binomial exacto sobre `d` ensayos con
`p₁ = P(valor contenido | FK real) = 0.97` (las FK legacy reales tienen ~3% de huérfanos)
y `p₀ = 0.05` es `d·ln(0.97/0.05) ≈ 3·d` — con d=12 ya vale ~36, es decir, saturaría
cualquier escala razonable. El cap en 6 (odds 400:1) reconoce que los ensayos no son
independientes y que **ninguna señal aislada debe poder superar odds de 400:1**. La rama
negativa NO se descuenta por `p₀`: si el azar predice containment alto y aún así no lo hay,
la evidencia en contra es aún más fuerte. Usar cotas del IC (no la estimación puntual) hace
el score conservador en muestras pequeñas de forma automática.

**Cobertura del padre `r` (secundaria).** Solo cuando `p₀ < 0.9` (si el padre es denso,
cualquier hija densa lo cubre trivialmente y la señal muere con el containment):

```
r ≥ 0.5 → +1.0      0.05–0.5 → +0.5      0.005–0.05 → 0      r < 0.005 → −0.5
```

Justificación: cobertura alta añade que la relación está "viva" (la hija usa buena parte
del dominio padre). Cobertura ínfima es sospecha leve — o el padre es un archivo histórico
(legítimo) o la inclusión es coincidencia. Cap bajo porque es la señal más ambigua.

**Similitud de nombres.** Pipeline de normalización (ver §1.5) → similitud `S ∈ [0,1]` →

```
S ≥ 0.95 (match de convención inequívoco) → +2.5
0.80–0.95 → +1.5       0.60–0.80 → +0.7       0.40–0.60 → 0       S < 0.40 → −0.5
```

Justificación de la asimetría: en legacy, la *ausencia* de parecido es contraevidencia
débil (el caos de naming es la premisa del producto: −0.5), pero la *presencia* de un match
de convención exacto es empíricamente muy fiable (+2.5, odds 12:1). El cap +2.5 —
deliberadamente inferior al del containment — codifica que los nombres son convención
humana falsificable, mientras el containment es una propiedad de los datos. Es además el
único discriminador que sobrevive en el régimen denso (ver ejemplo 2 de §1.6): con
`p₀ ≈ 1`, dos padres densos del mismo tamaño son indistinguibles por valores, y decidir
entre `CLIENTES.id` y `PEDIDOS.id` como destino de `idCliente` recae en el nombre. El
modelo hace esa dependencia explícita en el desglose en vez de esconderla.

**Perfil de cardinalidad.** Componentes sumados y acotados a `[−4, +1.5]`:

```
Encaje de tamaño y rango (d_h ≤ n_p, rangos anidados)          +1.0
Multiplicidad típica de FK en la hija (valores repetidos)       +0.5
Hija también única (patrón 1:1 — partición vertical legacy)      0   (se etiqueta "posible 1:1")
d_h < 20 con padre grande (perfil "status")                     −1.0
d_h > 1.1·n_p                                                   −4  (gate, casi disqualificante)
```

Justificación: la cardinalidad es barata (catálogo, coste cero) y buena para *descartar*,
pero débil para *afirmar* — muchos pares no-FK también encajan en tamaño. De ahí el techo
+1.5 y el suelo −4.

**Penalización de tipo:** compatible-con-pérdida-documentada → −0.5. Coste de la duda
sobre conversiones implícitas (`varchar` con ceros a la izquierda vs `int`).

### 1.5 Similitud léxica: normalización antes que métrica

La métrica de strings es lo de menos; el trabajo está en la normalización. Cadena:

1. **Tokenización:** separa `snake_case`, `camelCase`, `PascalCase`, `MAYÚSCULAS`,
   dígitos. `idClienteFact` → `[id, cliente, fact]`.
2. **Strip de prefijos/sufijos de convención** (lista configurable por engagement):
   `id, cve, cod, cd, nu, num, fk, tbl, tb, c_, n_` como prefijo húngaro (`nCliente` →
   `cliente`), `_id, _cve, _key` como sufijo. El token eliminado se recuerda: que la hija
   tuviera marcador de clave (`id*`, `*_id`, `cve_*`) es un rasgo positivo del match.
3. **Diccionario bilingüe de abreviaturas** (curado + extensible por proyecto):
   `cte→cliente, prov→proveedor, art→articulo, fact→factura, ped→pedido, dir→direccion,
   emp→empleado/empresa (ambiguo: ambas expansiones compiten)`.
4. **Singularización es/en** (`clientes→cliente`, `addresses→address`) y fold de acentos.
5. **Comparación:** la hija se compara contra `tokens(tabla_padre) ∪ tokens(col_PK_padre)`.
   Similitud = máximo sobre alineaciones de conjuntos de tokens, con Jaro-Winkler por token
   para absorber abreviaturas no cubiertas por el diccionario; bonus si la hija contiene
   el token de la tabla padre completo.
6. **Lista de tokens genéricos** (`id, codigo, clave, numero, status, tipo, fecha, activo`):
   una hija cuyo nombre normalizado queda solo en tokens genéricos nunca recibe LLR de
   nombre positivo — `id` a secas se parece a todos los padres por igual.

### 1.6 Tres ejemplos numéricos (β₀ = −2.94)

**1. FK limpia sobre UUID.** `pedido.cliente_uuid` → `cliente.uuid`. 8k distintos
muestreados, ĉ_low = 0.985, p₀ ≈ 0, r = 0.4, nombre 0.97, cardinalidad encaja:
`−2.94 + 6 + 0.5 + 2.5 + 1.5 = +7.56 → score 0.999`. Clase Confirmada (tras verificación).

**2. FK real en régimen denso.** `idCliente` (int, 4.3k distintos) → `CLIENTES.id`
(denso 1..5k, δ = 0.99 → p₀ ≈ 0.99). Containment 0.999 pero descuento(p₀) = 0 →
LLR_cont = 0; cobertura también muerta (p₀ ≥ 0.9); nombre +2.5; cardinalidad +1.5:
`−2.94 + 4.0 = +1.06 → score 0.74`. Clase Probable. **Correcto que no llegue a
Confirmada:** con ids densos, los valores no pueden distinguir a qué padre denso del mismo
tamaño apunta la hija; la certeza extra solo puede darla el humano. Esta limitación es
fundamental del dominio, no del algoritmo, y el modelo la hace visible en vez de fingir
confianza.

**3. La trampa del status.** `venta.status` (valores 1–5) vs `CLIENTES.id` (denso):
containment 1.0 pero descuento(p₀)=0 → 0; nombre genérico → 0; cardinalidad: perfil
status −1: `−2.94 − 1 = −3.94 → score 0.02`. Descartada. El mismo par bajo un modelo
"containment manda siempre" habría salido arriba de la lista.

## 2. Muestreo y estimadores (B)

### 2.1 Los dos errores, y cuál domina de verdad

Hay dos fuentes de error que no deben confundirse:

1. **Error del sketch** (dado un conjunto de valores ya observado): con firmas KMV/bottom-k
   de k slots, `SE(Ĵ) = √(J(1−J)/k)` — máx. 0.044 con k=128 (el 9% del ADR-004 es la cota
   burda `1/√k`; la real es mejor). Para el containment testeado como binomial sobre `k'`
   valores de la hija: `SE(ĉ) = √(c(1−c)/k')` — con c=0.97 y k'=128, SE ≈ 0.015.
   **Este error es el fácil: se controla eligiendo k.**
2. **Error/sesgo de submuestrear las columnas** — y aquí está la trampa estadística real:
   **el containment es inestimable si el padre está submuestreado.** Si del padre de 1M de
   filas muestreo 10k (1%), un valor de la hija que SÍ está en el padre solo aparece en mi
   muestra con probabilidad 1% → el containment observado colapsa a `c·f_p`. La corrección
   `ĉ = ĉ_obs/f_p` es insesgada pero su varianza explota: `SE ≈ √(p(1−p)/k')/f_p`; con
   f_p = 0.01 el error supera el 80%. Ninguna elección de k lo arregla: **la membresía
   contra un padre submuestreado no da evidencia útil.**

### 2.2 Consecuencia de diseño: escalera de estrategias para el padre

El diseño trata al padre y a la hija de forma asimétrica (como el propio score):

**Nivel 1 — Lectura completa de la columna padre (el caso por defecto).** Para padres con
`n_p ≤ ParentFullReadRowLimit` (default 2M filas), se lee la columna completa —
idealmente index-only scan: los padres candidatos son PKs o columnas con índice único, así
que el motor lee el índice, no la tabla. Coste: una columna int de 1M filas ≈ 4–8 MB.
En memoria se construye **filtro de Bloom sobre los HMAC** (10 bits/valor → 1.2 MB por
millón, FPR 1%) + firma KMV; nada crudo se retiene (ADR-004). La membresía de la hija se
testea exacta (corrigiendo el FPR: `ĉ = ĉ_obs − 0.01`), y el error queda solo en el lado
hija: binomial limpio. Los padres típicos de FK legacy (clientes, productos, sucursales)
caen holgadamente aquí.

**Nivel 2 — Muestreo coordinado por hash de valor (padres enormes).** Para `n_p` mayores,
muestrear filas al azar es inútil (§2.1). Lo correcto es coordinar por *valor*: el mismo
predicado determinista sobre el valor en ambos lados —
`abs(hashtext(col::text)) % 100 < 5` (PG), `ABS(CHECKSUM(col)) % 100 < 5` (SQL Server),
`MOD(CRC32(col),100) < 5` (MySQL) — restringe ambas columnas al mismo sub-universo del 5%,
y el containment del slice es estimador insesgado del containment global (el hash es
uniforme e independiente de la semántica). Coste real: el predicado no es sargable → scan
del índice completo contando contra el presupuesto; el slice se elige para que el resultado
quepa en el budget. Capability-gated por motor.

**Nivel 3 — Fallback degradado.** Si ni 1 ni 2 caben en presupuesto: block-sampling del
padre + corrección `1/f_p`, IC anchísimo reportado tal cual, y la hipótesis queda
**topada en clase Sospechosa** con marca "evidencia de valores de baja potencia" —
`ReevaluateAsync` es la vía de escalada cuando el revisor lo pida (ADR-009).

### 2.3 Muestreo de la hija

- **PostgreSQL / SQL Server:** `TABLESAMPLE SYSTEM` con porcentaje calculado para
  ~10,000 filas (default por columna; cap de bytes 10 MB), exigiendo dispersión mínima de
  ~100 páginas — el muestreo por bloques con pocas páginas hereda la correlación física
  (tablas ordenadas por fecha ⇒ ids correlacionados). 
- **MySQL:** N rangos aleatorios sobre la PK (default 64 rangos × filas/64), `ORDER BY
  RAND()` prohibido (ADR-009: es un full scan + sort).
- **Sesgo conocido y aceptado:** muestrear filas ≠ muestrear valores distintos; los valores
  frecuentes entran con más probabilidad. Para containment esto *sobreestima* levemente
  (los huérfanos suelen ser valores raros — padres borrados). Mitigación: la clase
  Confirmada exige el pase de verificación con muestra mayor (§4), y el IC reportado ya es
  conservador. Documentado en la evidencia (`sample_provenance`).
- **Cardinalidades:** catálogo primero (`ExposesCatalogCardinality`); si no, estimador KMV
  `n̂ = (k−1)/τₖ` con CV ≈ `1/√(k−2)` ≈ 9% (k=128) — gratis, sale de la propia firma.

### 2.4 Dimensionamiento: cuántas filas y por qué

El objetivo estadístico manda sobre el número redondo:

| Decisión a soportar | Requisito | k'/d_eff necesario |
|---|---|---|
| Rankear candidatos (screening) | distinguir c≈0.95 de c≈0.5 | SE ≤ 0.05 → k' ≥ 19 (!) |
| Clase Probable | distinguir c≈0.95 de c≈0.8 | SE ≤ 0.03 → k' ≥ 80 |
| Clase Confirmada | IC inferior ≥ 0.95 con ĉ ≈ 0.98 | SE ≤ 0.01 → k' ≥ 200 |

Es decir: **para rankear, bastan sketches k=128 y muestras de 10k filas** (que saturan el
sketch salvo columnas casi-únicas); la precisión de grado Confirmada no se compra en el
screening sino en el **pase de verificación**: re-muestreo con k=512 y presupuesto mayor
solo para los pares que superaron 0.85 (típicamente < 3% de las hipótesis). Dos pases
gastan el presupuesto donde la decisión lo necesita, en vez de comprar precisión uniforme
que el 97% de los pares no usará.

## 3. Pipeline de poda (C)

Principio: **el coste real contra la fuente escala con las columnas muestreadas, no con
los pares comparados** (las comparaciones de firmas son en memoria, ADR-004). La poda
persigue dos objetivos distintos: reducir pares (CPU propia) y reducir columnas a muestrear
(infraestructura del cliente — el recurso caro).

Estimaciones para el caso de referencia: 800 tablas, 15,000 columnas.

| Etapa | Filtro | Coste | Sale con | Reducción |
|---|---|---|---|---|
| 0. Universo | pares ordenados | — | 225M | — |
| 1. Gate de padre | PK o índice único o casi-único de catálogo (§1.2) → ~1,200 padres (800 PKs + ~400 únicos) | 0 (snapshot) | 18M | 12.5× |
| 2. Gate de hija | tipos FK-plausibles: fuera identity/autoincrement (generan sus valores, no pueden referenciar), bool, float, fechas, texto largo, `ENUM` (evidencia negativa per §8 arch.), arrays (v1) → ~6,000 hijas | 0 (snapshot) | 7.2M | 2.5× |
| 3. Blocking por tipo | familia normalizada + facetas compatibles (`ITypeMapper`), buckets hash | O(C) en memoria | ~2.4M | 3× |
| 4. Sanidad de cardinalidad | `d_h ≤ 1.1·n_p`, rowcounts > 0, rangos no disjuntos (catálogo) | 0 (snapshot) | ~1.2M | 2× |
| 5. Blocking por nombre + topes | índice invertido token→padres; hijas con match: sus padres token-compatibles (típico 2–5); hijas sin match: **carril comodín** — top padres por encaje de cardinalidad/schema, porque el naming caótico es precisamente el caso de uso. Todo topado por `MaxParentCandidatesPerColumn = 20` | O(C·avg) en memoria | **~50k pares** | ~25× |
| 6. Muestreo | columnas presentes en pares supervivientes: ~1,000 padres + ~6,000 hijas, en orden de prioridad hasta agotar `SamplingBudget` | **el coste real** (fuente) | ~7,000 columnas | — |
| 7. Comparación de firmas + score | 50k pares × merge de sketches k=128 | ms, en memoria | hipótesis ≥ `MinCompositeScore` | — |
| 8. Verificación | re-muestreo k=512 para score ≥ 0.85 | fuente, acotado | < 3% de hipótesis | — |

Reducción total de pares: **225M → ~50k ≈ 4,500×**, con las etapas gratuitas (1–4, datos
ya en el snapshot) haciendo el 90% del trabajo antes de tocar CPU siquiera. Los topes duros
de `InferenceOptions` garantizan el peor caso por construcción: pares ≤ `hijas × 20`,
hipótesis ≤ `hijas × 5` (ADR-007).

Nota sobre la etapa 6: el presupuesto se consume por prioridad — primero las columnas que
desbloquean más pares pendientes (los padres, típicamente compartidos por muchas hijas).
Si el presupuesto se agota, el run termina con lo muestreado y las hipótesis sin evidencia
de valores quedan marcadas y topadas en Sospechosa (ADR-009).

## 4. Umbrales de clasificación (D)

Las clases son **niveles de evidencia de hipótesis `Proposed`**, no estados del ciclo de
vida: incluso "Confirmada (por evidencia)" requiere el clic humano (ADR-007, invariante
`Proposed → Confirmed | Rejected`). Ordenan la cola de revisión y fijan qué puede
auto-sugerirse con un solo clic.

Los cortes no son puntos arbitrarios de una escala continua: **cada corte está donde
cambia la combinación mínima de evidencia capaz de alcanzarlo** (con β₀ = −2.94, pesos
default):

| Clase | Score | ΣLLR mínima | Qué combinación la alcanza | Requisitos cualitativos adicionales |
|---|---|---|---|---|
| **Descartada** | < 0.4 | — | — | También por evidencia dura en contra, ignore el score: `ĉ_up < 0.5` con `d_eff ≥ 12`, o `d_h > 1.1·n_p`. Se persiste el descarte para no re-proponer en re-runs. |
| **Sospechosa** | 0.4 – 0.7 | ≥ 2.54 | Alcanzable **sin evidencia de valores**: nombre fuerte (+2.5) + cardinalidad (+1.5) = 4.0. Por diseño: lo que solo tiene nombre a favor jamás pasa de aquí sin muestrear. | Tope forzoso para hipótesis con evidencia de valores no recolectada (presupuesto) o de baja potencia (nivel 3 de §2.2). |
| **Probable** | 0.7 – 0.9 | ≥ 3.79 | Requiere evidencia de valores positiva, o el perfil máximo sin valores *con* valores recolectados-pero-no-discriminantes (régimen denso, ejemplo 2 §1.6). | Evidencia de valores recolectada. |
| **Confirmada (evidencia)** | ≥ 0.9 | ≥ 5.14 | Inalcanzable sin containment informativo fuerte: exige LLR_cont ≥ +4 — ni nombre+cardinalidad+cobertura al máximo (2.5+1.5+1.0 = 5.0 < 5.14 con margen de β₀) llegan solos. | `ĉ_low ≥ 0.95`, `d_eff ≥ 100`, `p₀ ≤ 0.5` (valores realmente discriminantes — el régimen denso queda excluido a propósito), y pase de verificación (k=512) superado. |

Justificación de la asimetría de costes: un falso positivo confirmado fusiona dos
`IdentityDomain` y corrompe silenciosamente la integridad del masking (riesgo R1) — coste
alto e invisible. Un falso negativo deja una relación sin proponer — coste visible y
recuperable (re-run con topes mayores, `PolicyCoverageService` lo delata). Por eso la clase
alta exige requisitos cualitativos además del score, y por eso el corte inferior de emisión
(`MinCompositeScore`, default 0.4) es deliberadamente bajo: ante la duda, proponer como
Sospechosa y dejar decidir al humano es barato; no proponer es caro.

## 5. Casos especiales (E)

### 5.1 Claves compuestas

Se infieren **después** del pase de columnas simples, y solo dirigidas por los padres:

1. Solo se consideran los padres con PK/índice único **compuesto** (k ≤ 3 columnas en v1;
   más, diferido y documentado).
2. Para cada componente del padre, se buscan hijas candidatas en la misma tabla hija con el
   pipeline normal **relajando el gate de unicidad del padre** (un componente de PK
   compuesta no es único por sí solo — el gate aplica a la tupla, no al componente).
3. Las tuplas candidatas (producto de listas por componente, topado por
   `MaxParentCandidatesPerColumn` global a la tupla) reciben evidencia de valores **sobre
   la tupla**: firma KMV del HMAC de la concatenación canónica de los componentes
   (separador no ambiguo), muestreadas las dos tablas una sola vez por tupla.
4. Gates de cardinalidad sobre la tupla; el score usa el mismo modelo, con el LLR de nombre
   = media de los componentes (un componente sin match de nombre no mata la tupla: los
   componentes de claves compuestas legacy suelen tener nombres pobres).
5. Se emite **una** hipótesis con evidencia desglosada por componente.

La combinatoria queda acotada porque las PK compuestas son pocas, las listas por componente
son cortas (≤ 5) y el muestreo de tuplas reutiliza las muestras de tabla ya tomadas.

### 5.2 Columnas polimórficas (discriminador + id compartido)

Firma detectable: una hija con **varias hipótesis de containment intermedio** (0.2–0.9)
contra padres distintos, ninguna cercana a 1, suma de intersecciones ≈ total. Pipeline:

1. La detección se dispara solo con esa firma (≥ 2 padres en zona intermedia) — no se busca
   proactivamente (coste).
2. Se buscan **discriminadores candidatos** en la misma tabla: columnas de baja cardinalidad
   (≤ 20 valores; los `ENUM` excluidos como hijas reaparecen aquí como discriminadores
   naturales) con nombre en la familia `tipo|type|clase|entidad|origen|tabla`.
3. Re-muestreo particionado (`WHERE discriminador = v`, dentro del presupuesto) y
   containment por partición contra cada padre.
4. Si las particiones limpian el containment (cada partición ≥ 0.9 contra un padre), se
   emite un **grupo de hipótesis condicionales**: `hija.entity_id → padre_v CUANDO
   discriminador = v`, agrupadas y con la evidencia por partición.
5. **Implicación de masking que debe viajar con la hipótesis:** una columna polimórfica
   confirmada exige dominios de identidad *particionados por valor del discriminador* — si
   la política la trata como una columna monolítica, la integridad referencial del masking
   se rompe. El grupo de hipótesis lleva el flag para que `MaskingPolicy` lo valide.

### 5.3 Columnas con altísima proporción de nulos

Los nulos **no son evidencia en contra**: una FK opcional con 95% de nulos es un patrón
legacy legítimo. Reglas:

- Containment y cobertura se computan **solo sobre no-nulos** (semántica SQL de FK).
- La fracción nula `ν` (catálogo o muestra) infla el muestreo: para obtener `m` filas
  útiles se piden `m/(1−ν)`, o mejor `WHERE col IS NOT NULL` cuando hay índice que lo
  hace barato (el índice salta los nulos).
- Si los no-nulos distintos observables son pocos, `d_eff` cae y el modelo **ya** degrada
  la evidencia (escala(d_eff), §1.4) — no hace falta regla extra.
- `ν ≥ 0.99`: la hipótesis se marca "potencia baja por nulos", tope Sospechosa, y
  `ReevaluateAsync` puede escalar con muestreo dirigido `IS NOT NULL`.
- 100% nulos en muestra: hija no evaluable; se reporta en gaps del run, no se inventa par.

## 6. Paralelización (F)

Dos pools con restricciones opuestas — el error clásico es un solo grado de paralelismo
para ambos:

**Pool A — consultas a la fuente (el recurso ajeno).** Semáforo global
`SamplingBudget.MaxConcurrentSourceQueries` (**default 2**, límite duro configurable; es
parte del presupuesto porque protege al cliente igual que filas/bytes — ADR-009). Además:
`MinDelayBetweenQueries` opcional (QoS para réplicas justas de recursos), timeout por
consulta, `application_name`/`APP` etiquetado (`schemascout-inference-run-{id}`) para que
el DBA del cliente vea y pueda matar, cancelación cooperativa de arriba abajo. El
scheduler del pool consume una cola de prioridad: **primero las columnas que desbloquean
más pares pendientes** (padres compartidos), de modo que si el presupuesto muere a mitad,
maximiza pares con evidencia completa en vez de dejar todo a medias.

**Pool B — CPU propia (tokenización, HMAC, sketches, scoring).**
`Parallel.ForEachAsync` con `MaxDegreeOfParallelism = Environment.ProcessorCount`
(configurable `MaxCpuParallelism`). El HMAC-eo de muestras y el merge de sketches son
triviales frente al IO; nunca son cuello de botella pero tampoco deben serializarse.

**Forma del pipeline:** `System.Threading.Channels` acotados entre etapas —
generación de candidatos (CPU) → scheduler de muestreo (pool A) → constructor de firmas
(pool B) → scorer de pares (se dispara cuando **ambas** firmas del par existen; join por
`TaskCompletionSource` por columna) → sink de hipótesis. Los canales acotados dan
backpressure natural: si la fuente va lenta, no se acumulan muestras sin procesar.

**Determinismo bajo paralelismo:** la invariante del score (función determinista del
`EvidenceSet`) exige que el orden de llegada no afecte al resultado. El scoring es puro;
los topes (top-20 padres, top-5 hipótesis) se aplican por clave de orden determinista
(score desc, luego `ColumnRef` ordinal) sobre el conjunto completo, nunca por orden de
llegada. Dos runs con el mismo snapshot, presupuesto y semilla de muestreo dan las mismas
hipótesis.

## 7. Riesgos residuales del diseño

- **Régimen denso:** con ids enteros densos, los valores no pueden distinguir padres del
  mismo tamaño (§1.6 ej. 2). Asumido: el techo es Probable y decide el humano. Evidencia
  futura (v2): forma de la distribución de multiplicidades / correlación de rangos.
- **Sesgo de frecuencia en la hija** (§2.3): containment sobreestimado si los huérfanos son
  raros. Mitigado por IC conservador + pase de verificación; no eliminado.
- **Diccionario de abreviaturas:** es mantenimiento eterno y específico del cliente. Debe
  ser dato (configurable por engagement), no código.
- **Carril comodín del blocking:** hijas sin match de nombre dependen del encaje de
  cardinalidad para entrar; naming caótico + cardinalidad atípica sigue siendo el punto
  ciego (ya reconocido en ADR-007: re-run dirigido con topes mayores).

## 8. Cambios de contrato y ADRs derivados

1. **`SamplingBudget`** += `MaxConcurrentSourceQueries` (default 2), `MinDelayBetweenQueries`
   (default 0), `ParentFullReadRowLimit` (default 2M). Amplía ADR-009 en su propio espíritu.
2. **`EvidenceSet`** — `ValueOverlapEvidence` pasa a portar: `ContainmentLow/Up` (IC 95%),
   `Coverage`, `DEff`, `ChanceContainment` (p₀), `SampleProvenance` (nivel de la escalera
   §2.2, filas leídas, ν). El Jaccard queda como derivado informativo.
3. **ADR-004, enmienda propuesta:** precisar la firma como **KMV/bottom-k** (soporta
   Jaccard + containment + estimación de distintos), `k` por propósito (128 screening,
   512 verificación), y permitir el filtro de Bloom sobre HMACs del padre como artefacto
   *en memoria del run* (misma clase de privacidad que la firma; su persistencia en
   `column_signature` es opcional y decisión separada).
4. **`InferenceOptions`** += `VerificationScoreThreshold` (default 0.85) y las constantes
   de calibración de §1.4 (p₁, caps, cortes de clase) como registro versionado
   `ScoringCalibration` — mismo razonamiento que `scheme_version` en masking (R11): cambiar
   la calibración cambia los scores; debe ser explícito y por versión, nunca implícito.
   Los cambios de contrato de la v2 (adquisición de muestras) están en §9.6.
5. **ADRs candidatos** si estas decisiones se quieren al nivel del índice de arquitectura:
   "Score como log-odds calibrado con contribuciones acotadas" y "Escalera de muestreo del
   padre (lectura completa / coordinado por hash / degradado)". *(Corrección v2: la v1 los
   numeraba ADR-013/ADR-014, pero esos números los tomaron la orquestación del análisis
   completo y el pipeline de ejecución de masking; de crearse, serían ADR-015/ADR-016.)*

## 9. Adquisición de muestras contra la fuente del cliente (G)

**Añadido en v2 (2026-07-22); implementado el mismo día en `SchemaScout.Infrastructure.Sampling`
(`PostgreSqlColumnSampler`, `SqlServerColumnSampler`, `MySqlColumnSampler` + `ColumnSamplerFactory`,
registrados vía `AddSchemaScoutSampling()` en el host).** La v1 fijó la estadística del muestreo
— qué estimar (§1.3), la escalera del padre (§2.2), el dimensionamiento (§2.4) — pero no diseñó
el adaptador que la ejecuta contra la base real: el SQL concreto por dialecto, la coordinación
entre los dos lados de un par y el contrato del puerto quedaron implícitos. La consecuencia era
visible en el repo: el motor se calibraba exclusivamente contra la base sintética del harness
(`HarnessColumnSampler`: lectura completa contra PostgreSQL, sin escalera — su propio comentario
lo declara no apto para producción) y el host registraba `NotImplementedColumnSamplerFactory`,
que hacía fallar la fase de inferencia de forma explícita. Esta sección documenta el diseño y su
implementación. El puerto `IColumnSampler`/`IColumnSamplerFactory` ya existía en `Domain.Ports`
(nació con la implementación del pipeline) sin cambios de contrato: el adaptador de producción
implementa ese mismo puerto tal cual, y el análisis del código existente (`InferencePipeline`,
`ValueOverlapSignal`) reveló dos huecos que §9.6 documenta explícitamente en vez de resolverlos
en silencio — no estaban en el alcance de este trabajo, que es infraestructura, no el motor:
`ParentTier()` nunca emite `SamplingTier.ParentHashCoordinated` (nivel 2 queda implementado en
los tres dialectos pero sin camino que lo invoque desde el pipeline), y `SampleProvenance.
ParentReadFraction` no se consume todavía en `ValueOverlapSignal` (la corrección `1/f_p` del
nivel 3 degradado de §2.1 se reporta correctamente en la evidencia pero el scorer aún no la
aplica). Los deltas de contrato "aspiracionales" que §9.6 había propuesto para la v2
(`SamplerCapabilities`, `StreamAsync`, `HashSliceSpec`, extraer `ISourceConnectionFactory`) NO
se implementaron: el adaptador de producción los evita a propósito — el nivel 2 usa un
predicado de porcentaje fijo (5%) en vez de un `HashSliceSpec` por-run, y el drenado es
materializado (no streaming) porque el contrato actual no lo pedía y el pipeline actual nunca
solicita `ParentFullRead` sobre columnas mayores a `MaxParentFullReadRows`. Quedan como
refinamientos futuros documentados, no como deuda oculta.

### 9.1 Tamaño de muestra y error del estimador (A)

La cadena de error tiene tres eslabones: filas leídas `m` → valores distintos observados
`d` → `d_eff = min(d, k)` entradas de firma → error del estimador. **La palanca de
precisión es k (el sketch), no m:** a partir del punto en que la muestra satura el sketch
(`d ≥ k`), leer más filas no reduce el error de Jaccard ni de containment — solo reduce el
sesgo de frecuencia (§2.3). Por eso `m` se dimensiona para *saturar el sketch del pase*,
no contra un objetivo de error directo.

**Error del Jaccard estimado por firmas KMV.** De las firmas bottom-k de H y P se computa
el bottom-k de la unión; `Ĵ` = fracción de esas k entradas presentes en ambas firmas. Como
el hash es uniforme, esas k entradas son una muestra aleatoria simple del universo `H∪P`,
así que `k·Ĵ ~ Binomial(k, J)` (hipergeométrica en rigor; la binomial es la cota
conservadora):

```
SE(Ĵ) = √(J(1−J)/k)          IC 95% (Wald):  Ĵ ± 1.96·√(Ĵ(1−Ĵ)/k)
```

| k   | peor caso (J=0.5) | J=0.9  |
|-----|-------------------|--------|
| 128 | ±0.087            | ±0.052 |
| 512 | ±0.043            | ±0.026 |

En los extremos (Ĵ cerca de 0 o 1) el Wald colapsa o sale de [0,1]; el intervalo normativo
es **Wilson** — el mismo que ya usa el containment para `ĉ_low/ĉ_up` (§1.4):

```
centro = (p̂ + z²/2n) / (1 + z²/n)
semiancho = z/(1 + z²/n) · √( p̂(1−p̂)/n + z²/4n² )        z = 1.96, n = k o k'
```

**El containment** se testea como binomial sobre `k' = d_eff` valores de la hija contra la
membresía (casi) exacta del padre (Bloom de lectura completa, nivel 1). El ejemplo que
ancla los dos pases: con `ĉ = 0.98`, Wilson da `ĉ_low ≈ 0.938` con k'=128 (no alcanza el
requisito `ĉ_low ≥ 0.95` de Confirmada), `ĉ_low ≈ 0.950` con k'=200 (justo en el corte) y
`ĉ_low ≈ 0.964` con k'=512. Los umbrales de §4 y el re-muestreo k=512 de §2.4 no son
convención: k' ≥ 200 es exactamente donde el IC cruza el requisito, y el pase de
verificación es lo que hace la clase alcanzable.

**De filas a distintos.** Default `m = 10,000` filas por columna hija (cap de bytes
`MaxBytesPerColumnSample`, §9.4). Con multiplicidad media `μ = n_h/d_h` (catálogo), la
muestra rinde `≈ min(d_h, m/μ̃)` distintos, con `μ̃ ≥ μ` porque los valores frecuentes
entran más (§2.3). En el rango típico de multiplicidad FK (5–50), 10k filas dan 200–2,000
distintos — cubre k'=200 con margen. Si el catálogo anuncia μ mayor, el adaptador infla m
hasta `min(k_pase · μ, cap de bytes)`; si ni así llega, `d_eff` cae y `escala(d_eff)` ya
degrada el LLR (§1.4) — el modelo absorbe la muestra pobre sin regla extra.

### 9.2 Método de muestreo por dialecto (B)

**PostgreSQL — `TABLESAMPLE SYSTEM (p) REPEATABLE (s)`.** `p = 100·m/n_h`, inflado por
`1/(1−ν)` cuando hay nulos (el sample se aplica antes del `WHERE col IS NOT NULL`).
SYSTEM lee *solo* las páginas elegidas: coste proporcional a la muestra. BERNOULLI se
descarta razonadamente: visita todas las páginas para decidir fila a fila — paga
uniformidad de nivel de fila al precio de un full scan (ADR-009). La correlación física
del muestreo por páginas (tablas ordenadas por fecha ⇒ ids correlacionados) se mitiga con
la guardia de dispersión de §2.3: si `relpages < 100`, la tabla es tan pequeña que se lee
completa (más barato y sin sesgo); si no, `p` garantiza ≥ 100 páginas esperadas. La
semilla `s` deriva de `RandomSeed` del run + hash del `ColumnRef`: determinista dentro del
run; entre runs sobre una réplica viva es best-effort (la tabla cambió).

**SQL Server — `TABLESAMPLE SYSTEM (p PERCENT) REPEATABLE (s)`.** Mismo diseño y guardia.
Dos particularidades: el conteo devuelto es impreciso (muestrea por extents) → se pide
1.5× el objetivo y el adaptador trunca; y no aplica a vistas → una hija definida sobre
vista se lee completa si cabe en presupuesto o cae a nivel 3 (LowPower).

**MySQL — sondas por rangos de PK (no hay TABLESAMPLE).** Fallbacks argumentados:

- `ORDER BY RAND() LIMIT m`: full scan + filesort de n filas. Prohibido (ADR-009); es el
  peor patrón posible sobre una réplica compartida.
- `WHERE RAND() <= m/n`: evita el sort pero sigue evaluando cada fila — full scan. Solo
  tendría sentido en tablas que caben en lectura completa, y ahí la lectura completa
  determinista es estrictamente mejor (sin varianza y reproducible).
- **Elegido:** `N = 64` sondas `WHERE pk >= s_i ORDER BY pk LIMIT ceil(m/N)`, con
  arranques `s_i = PRNG(seed)` uniformes en `[MIN(pk), MAX(pk)]` (dos index seeks).
  Coste: N range scans sobre el índice cluster ≈ `O(m + N·log n)` — proporcional a la
  muestra. Sesgo conocido: los huecos de PK (deletes masivos) sobre-pesan la primera fila
  tras cada hueco; N alto lo diluye (64 sondas ≈ la guardia de 100 páginas de los otros
  motores) y se reporta en `SampleProvenance`.
- PK no ordenable o inexistente (heap legacy): lectura completa si `n_h` cabe en
  presupuesto; si no, nivel 3. No se inventa aleatoriedad donde el motor no la da barata.

La selección de estrategia está gated por `EngineCapabilities.CanSampleWithoutFullScan`
(Fase 1) más las capacidades del propio sampler (§9.6.1).

### 9.3 Correlación entre los dos lados del par (C)

Principio, consecuencia directa de §2.1: **los dos lados de un par jamás se submuestrean
por filas de forma independiente.** El containment se testea siempre como "valores
observados de la hija" contra "membresía (casi) exacta del padre sobre el mismo universo".

**Régimen normal (nivel 1): hija submuestreada × padre completo.** `ĉ` es insesgado
*condicional a los valores observados de la hija*: submuestrear la hija solo encoge k'
(varianza, que el IC ya captura), no sesga — salvo el sesgo de frecuencia asumido en §2.3.
El Jaccard reportado es `J(Ĥ, P)`, que **subestima** `J(H, P)` cuando la hija está
submuestreada (el numerador pierde valores de H y el denominador lo domina P): una razón
más por la que J es informativo y no se puntúa (§1.3). La evidencia lo etiqueta
"estimado sobre muestra de hija".

**Padres enormes (nivel 2): coordinación por valor.** El mismo predicado hash determinista
en ambos lados (§2.2) restringe ambas columnas al mismo sub-universo del s%. Por qué es
insesgado: el hash es uniforme e independiente de la semántica, así que el slice es una
muestra aleatoria simple del universo de *valores* (no de filas); `c` y `r` del slice
estiman sin sesgo los globales, con `k'_slice ≈ s·d_h` valores efectivos. Dentro del slice
el padre se lee completo (Bloom del slice): estructuralmente idéntico al nivel 1, sobre el
sub-universo. Reglas operativas:

- `s` se elige para que `k'_slice` cubra el k' del pase: s = 5% default cubre `d_h ≥ 4,000`
  para k'=200. Si la hija aporta pocos distintos al slice, `d_eff` cae y el modelo degrada
  la evidencia solo (§1.4); `ReevaluateAsync` puede re-ejecutar con s mayor.
- Un run opera sobre un único DataSource, así que ambos lados comparten motor y función
  hash nativa. El predicado es **global al run** (mismo módulo/umbral/semilla, derivado de
  `RandomSeed`): una única muestra-slice por hija sirve contra todos los padres de nivel 2.
- Una hija que participe contra padres de nivel 1 *y* de nivel 2 se muestrea dos veces
  (normal + slice), contabilizado contra presupuesto — caso raro: los padres > 2M filas
  son pocos.
- El predicado viaja en la provenance: sin él el run no es reproducible.

**Lo prohibido** queda demostrado en §2.1: submuestreo independiente en ambos lados
colapsa `ĉ_obs` a `c·f_p` con varianza que explota como `1/f_p`. El nivel 3 (block-sampling
+ corrección `1/f_p`) existe solo como último recurso, con IC anchísimo reportado tal cual
y tope forzoso en Sospechosa — jamás como camino normal.

### 9.4 Cotas de presión sobre la fuente (D)

Tabla normativa del `SamplingBudget` (las tres primeras filas ya estaban en §8.1; la de
bytes se anunció en §2.3 pero faltaba en el contrato):

| Cota | Default | Justificación |
|---|---|---|
| `MaxConcurrentSourceQueries` | 2 | Semáforo duro del pool A (§6). En el peor caso sostenido, la inferencia se comporta como un usuario de reporting con dos consultas indexadas concurrentes. |
| `MinDelayBetweenQueries` | 0 | QoS opcional para réplicas justas de recursos. |
| `PerQueryTimeout` | 30 s | Ninguna consulta legítima del diseño (sonda, sample, index-only scan acotado) tarda más; la que tarda más está haciendo un scan que no debía, y debe morir. |
| `TargetSampledRowsPerColumn` | 10,000 | §9.1: satura el sketch del screening en el rango típico de multiplicidad FK. |
| `MaxBytesPerColumnSample` | 10 MB | Corta columnas de texto ancho; el objetivo estadístico es de valores, no de bytes. |
| `MaxTotalSampledRows` | 5M | Tope del run; el corte es determinista por el plan priorizado (§3, nota etapa 6) y deja gaps explícitos. |
| `ParentFullReadRowLimit` | 2M | Frontera del nivel 1 (§2.2). |

Además, no negociables por configuración: etiquetado `application_name`/`APP` =
`schemascout-inference-run-{id}` (el DBA del cliente ve y puede matar), sesión de solo
lectura idéntica a la de introspección (ADR-006, misma fábrica de conexión — §9.5),
cancelación cooperativa hasta el driver (el token del `AnalysisJob` ES el token de cada
consulta, ADR-013). Deriva snapshot↔réplica: una columna borrada entre la captura y el
muestreo produce un gap "columna desaparecida de la fuente" en el run, nunca un aborto —
misma filosofía de degradación que los catálogos opcionales de la Fase 1.

El presupuesto es el contrato operativo con el DBA: agotarlo termina el run con lo
muestreado, y las hipótesis sin evidencia de valores quedan marcadas y topadas en
Sospechosa (§3 nota, §4) — ya diseñado, sin cambios.

### 9.5 Contrato del puerto (E)

Firmas (las existentes en `Domain.Ports` + los deltas v2 marcados):

```csharp
public interface IColumnSamplerFactory
{
    IColumnSampler Create(SchemaSnapshot snapshot);
}

public interface IColumnSampler
{
    SamplerCapabilities Capabilities { get; }                                  // v2 (§9.6.1)

    /// Muestra materializada: hijas y columnas pequeñas (<= ~10k valores).
    Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken ct);

    /// Streaming: ParentFullRead y slices de nivel 2 (§9.6.3).
    IAsyncEnumerable<string> StreamAsync(SampleRequest request, CancellationToken ct);  // v2
}
```

Principios que el contrato encierra:

- **Resolución de conexión = Fase 1.** `Create(snapshot)` resuelve
  `DataSourceRef(snapshot.DataSourceId, engine)` vía `ISecretStore.ResolveAsync`: ninguna
  cadena de conexión cruza el dominio (mismo criterio que `ISchemaIntrospector`). La
  mecánica de apertura + sesión de solo lectura + etiquetado hoy vive *privada* en
  `SchemaIntrospectorBase.OpenAsync`; se extrae como `ISourceConnectionFactory` (una
  implementación por motor) que consumen introspección y muestreo — una sola definición de
  la garantía ADR-006 en vez de dos copias que divergen.
- **La criptografía no cruza el puerto.** El adaptador entrega valores canónicos; HMAC,
  KMV y Bloom se construyen en el motor con la semilla del run (ADR-004). El adaptador ni
  conoce la clave ni retiene nada tras la consulta.
- **Canonicalización normativa.** Valores en forma canónica por familia de tipo (números
  en formato invariante sin ceros no significativos, fechas ISO-8601, texto tal cual,
  binario en hex): es lo que hace comparables hija y padre de tipos
  compatibles-con-pérdida. Definida en el puerto, implementada por dialecto, cubierta por
  una suite de tests de contrato compartida por los tres adaptadores.
- **Provenance obligatoria** (tier realizado, filas leídas, ν, predicado de slice si
  aplica): alimenta el IC, las marcas LowPower y la reproducibilidad del run.
- **Testeabilidad.** El motor se testea con dobles del puerto (ya existen en
  `Domain.Inference.Tests`); cada dialecto con testcontainers (patrón de
  `Introspection.IntegrationTests`); el harness de calibración conserva su sampler trivial.

Estructura del adaptador de producción — proyecto nuevo
`SchemaScout.Infrastructure.Sampling`: una plantilla base (presupuesto, timeout,
canonicalización, provenance) + tres dialectos (`PostgreSqlColumnSampler`,
`SqlServerColumnSampler`, `MySqlColumnSampler`) que solo aportan el SQL de §9.2 — la misma
forma que ya tiene la introspección.

### 9.6 Deltas de contrato de la v2

1. **`IColumnSampler.Capabilities`** (`SupportsTableSample`, `SupportsHashCoordinated`,
   `SupportsPkRangeProbes`): la selección de tier del motor consulta capacidades reales.
   Corrige de paso un hueco del código actual: `ParentTier()` solo decide entre
   `ParentFullRead` y `ParentDegraded` — `ParentHashCoordinated` existe en el enum pero
   ningún camino lo emite. Con capacidades, el orden pasa a ser FullRead →
   HashCoordinated (si la capacidad existe y `n_p > ParentFullReadRowLimit`) → Degraded.
2. **`SampleRequest` += `HashSliceSpec(Modulus, Threshold, Seed)`** (nullable): el
   predicado del nivel 2, global al run (§9.3), presente también en `SampleProvenance`.
3. **`IColumnSampler.StreamAsync`**: para `ParentFullRead` y slices, el adaptador emite
   valores en streaming y el motor digiere incrementalmente (HMAC → Bloom + KMV): memoria
   pico O(firma) (~1.2 MB/millón el Bloom, §2.2), no O(n_p) strings. El
   `SampledColumn.From` actual (que materializa un `HashSet` con todos los valores) se
   sustituye por el digestor incremental para los tiers de padre; `SampleAsync`
   materializado queda para hijas.
4. **`SamplingBudget` += `MaxBytesPerColumnSample`** (default 10 MB) — §2.3 lo anunciaba,
   el contrato no lo tenía.
5. **Registro del host:** `NotImplementedColumnSamplerFactory` se reemplaza por la factory
   real de `Infrastructure.Sampling`; el placeholder queda solo como doble para tests del
   host.
