# Diseño del subsistema de enmascaramiento (`MaskingEngine`)

**Versión 1** (2026-07-19). Diseño detallado de los proveedores que implementan
`IMaskingProvider` (§6.3 de [architecture.md](architecture.md)) y del modelo de claves.
Respeta y desarrolla ADR-002 (determinismo por dominio de identidad), ADR-003 (FF1
in-house y degradaciones) y ADR-008 (claves locales). Los cambios de contrato que este
diseño requiere están consolidados en §8. La sección §6 (riesgos residuales) está escrita
para incorporarse a la documentación del producto de cara al cliente.

Contexto normativo: este módulo procesa datos personales sujetos a la LFPDPPP. El diseño
prioriza corrección verificable sobre elegancia; toda afirmación de seguridad viene con su
límite explícito.

---

## 1. Principios

1. **Determinismo contractual (ADR-002).** Para la misma clave, mismo tweak, mismo
   `scheme_version` y mismo valor canónico, la salida es idéntica. Es la única garantía de
   integridad referencial y es transversal a todas las técnicas: incluso la perturbación y
   la sustitución por diccionario son funciones deterministas del valor canónico.
2. **Validez estructural del destino.** Un valor enmascarado debe poder insertarse en el
   destino y sobrevivir a los validadores que el software del cliente aplique (longitud,
   alfabeto, dígito verificador). Un RFC enmascarado es un RFC sintácticamente válido.
3. **Preservación de la partición válido/inválido.** Los datos legacy contienen RFCs y
   CLABEs corruptos. Un valor de entrada *inválido* no se "lava": se enmascara por
   tokenización con la misma forma pero sin recomputar el verificador, de modo que sigue
   siendo inválido en destino. Los caminos de código del cliente que manejan datos sucios
   siguen siendo ejercitables. El conteo de inválidos por columna se reporta en el
   `MaskingRun`.
4. **Coherencia semántica entre campos: fuera del alcance v1, documentada.** El nombre
   ficticio no coincidirá con las iniciales del RFC/CURP enmascarado, y la fecha de
   nacimiento perturbada no coincidirá con la fecha incrustada en la CURP (salvo que se
   configuren en el mismo dominio de identidad, §2.10). Es una limitación conocida, no un
   bug; la coherencia total exigiría regenerar identificadores desde el nombre ficticio y
   se difiere.

## 2. (A) Qué técnica aplica a cada tipo de dato

### 2.1 Criterio de selección

El árbol de decisión, en orden:

1. **¿La columna pertenece a un dominio de identidad (participa en joins)?** → el método
   debe ser determinista e inyectivo sobre el dominio observado. FPE y DomainPermutation
   son biyectivos por construcción; diccionario y tokenización no lo son (§2.4, §6.6).
2. **¿El dominio es cerrado y sintáctico** (identificadores con gramática y validadores:
   RFC, CURP, CLABE, teléfono)? → FPE por subcampos + recomputación de verificador. La
   máquina valida estos valores; la preservación de formato es preservación *exacta* de la
   gramática.
3. **¿El dominio es abierto y semántico** (nombres, direcciones: los valida un humano, no
   una gramática)? → sustitución por diccionario. FPE aquí produce basura pronunciable por
   nadie (`"MARÍA"` → `"XQZKT"`) que delata el enmascaramiento, pierde toda utilidad de
   prueba y además filtra la longitud exacta del original.
4. **¿Lo que importa es la magnitud, no la identidad** (montos, fechas como medida)? →
   perturbación acotada. Cifrar un monto destruye orden, distribución y agregados: los
   datos dejan de servir para probar reportes, límites o reglas de negocio.
5. **¿Nada aguas abajo necesita el valor** (texto libre, observaciones)? → `Redact`. Es el
   default para `normalized_type = 'other'` (§8 de architecture.md) y la opción más segura
   siempre que sea viable.

La **tokenización determinista** (HMAC) es el fallback universal: preserva determinismo y
una forma superficial, pero no la gramática interna. Se usa cuando FPE no aplica
(dominio < 10⁶, valor inválido, tipo exótico).

### 2.2 Matriz por tipo de dato mexicano

| Tipo | Método | Justificación |
|------|--------|---------------|
| RFC física (13) / moral (12) | `CompositeFormat`: FPE por subcampos + verificador recalculado | Dominio sintáctico cerrado; los ERP validan estructura y a veces el verificador (§4) |
| CURP (18) | `CompositeFormat` con alfabetos por posición | Estructura estricta por posición (vocal en pos. 2, consonantes en 14–16, catálogo de estados) + dígito verificador (§4) |
| Nombres y apellidos | `DictionarySubstitution` consistente | Dominio abierto semántico; ver argumento completo en §2.4 |
| Correo electrónico | `CompositeFormat`: parte local por token/diccionario + dominio de un pool reservado | La parte local es semántica; el dominio real filtra empleador/proveedor y un correo enmascarado **jamás debe ser entregable** (§2.6) |
| Teléfono (10 díg.) | `FpeNumeric` sobre 10 dígitos; flag opcional de preservar LADA | Dominio numérico cerrado; 10¹⁰ ≥ 10⁶. Preservar LADA filtra geografía: opt-in documentado |
| CLABE (18 díg.) | `CompositeFormat`: banco por permutación de catálogo + plaza/cuenta por FPE + verificador | El código de banco debe ser un banco real (catálogo Banxico) o el destino/validador lo rechaza; verificador ponderado 3-7-1 (§4) |
| Código postal | `DomainPermutation` sobre el catálogo SEPOMEX | FPE de 5 dígitos produce CPs inexistentes; el catálogo (~145k) está bajo el umbral FPE de 10⁶ y la permutación garantiza CP real. Opción de restringir la permutación al mismo estado (más utilidad, filtra estado: documentado) |
| Dirección (texto) | `DictionarySubstitution` por componentes, o `Redact` | Dominio abierto; raramente es clave de join. Calle/colonia por diccionario, número exterior por FPE corto. Si no se necesita aguas abajo: `Redact` |
| Montos | `BoundedPerturbation` multiplicativa | §2.8. FPE solo si el monto es clave de join exacta (raro); `Redact` si la magnitud misma es el secreto |
| Fechas | `DateShift` acotado; FPE sobre el dominio de fechas cuando la fecha está incrustada en un identificador | §2.9. Dentro de RFC/CURP gana la validez estructural; como columna suelta gana la plausibilidad analítica |

### 2.3 RFC y CURP: descomposición en subcampos

El proveedor `CompositeFormat` parsea el valor, enmascara cada subcampo con su propio
dominio (misma clave, tweak derivado por subcampo, §3.5) y recompone recalculando el
verificador (§4).

**RFC persona física** `AAAA-YYMMDD-HHV`: 4 letras (alfabeto A–Z + Ñ + &, con `X`
frecuente), fecha (FPE sobre el dominio de fechas válidas 1900–hoy, §3.4), homoclave 2
caracteres alfanuméricos por FPE, verificador recalculado. **Persona moral** es idéntico
con 3 letras iniciales. El parser decide física/moral por longitud; ambas variantes
comparten dominio de identidad si el cliente las mezcla en una columna.

**CURP** `AAAA-YYMMDD-S-EE-CCC-D-V`:

- Posiciones 1–4: letras con restricción por posición (pos. 2 ∈ vocales). El rank/unrank
  de radix mixto (§3.3) modela alfabetos distintos por posición de forma nativa.
- Fecha: FPE sobre fechas válidas **preservando siglo**, porque la posición 17
  (diferenciador de homonimia) es dígito para nacidos antes de 2000 y letra después: si el
  siglo cambiara, el dominio de la posición 17 cambiaría con él. Preservar siglo filtra
  una cohorte de edad gruesa; se documenta en §6.3.
- Sexo (`H`/`M`): **dominio de 2 elementos — la permutación con clave es degenerada**
  (o identidad global o intercambio global; un bit). No hay enmascaramiento significativo
  posible que preserve el dominio: la política elige `Passthrough` (default, documentado
  como cuasi-identificador preservado) o `Redact`-a-valor-fijo. Nunca se pretende que esté
  "cifrado".
- Estado: `DomainPermutation` sobre el catálogo de 32 entidades + `NE`.
- Posiciones 14–16: consonantes internas — alfabeto restringido a consonantes.
- Posición 17: FPE sobre su dominio (dígitos o letras según siglo, intacto por el punto
  anterior). Verificador (pos. 18) recalculado.

Opcional (predicado de cycle-walking, §3.4): excluir que las posiciones 1–4 formen una
palabra de la lista de inconvenientes de RENAPO. Bajo riesgo, coste marginal.

### 2.4 Nombres y apellidos: por qué diccionario y no FPE — y su coste

**Argumento contra FPE:** (1) el dominio es abierto — no hay alfabeto ni longitud que lo
definan; FPE necesita un dominio cerrado. (2) La salida debe parecer un nombre: los datos
enmascarados alimentan demos, pruebas de UI y UAT; `"XQZKT ÑWPRT"` delata inmediatamente
qué está enmascarado y qué no (§6.4). (3) FPE preserva la longitud exacta, que en nombres
es una fuga real (apellidos largos/raros son cuasi-identificadores).

**Construcción:** `índice = HMAC-SHA256(k_dict, canon(valor)) mod |diccionario|`, con
diccionarios curados de nombres de pila (por género gramatical opcional), apellidos
paternos y maternos de corpus mexicano. El nombre completo se compone con **tiradas
independientes por componente** (tweak distinto por componente): con diccionarios de
~5k/10k/10k el espacio compuesto es ~5·10¹¹.

**El coste que hay que decir en voz alta:** la sustitución por diccionario **no es
inyectiva**. Dos nombres reales distintos pueden colisionar en el mismo nombre falso
(paradoja del cumpleaños: con 10⁶ personas distintas sobre 5·10¹¹ combinaciones, se espera
~1 colisión por millón — aceptable; sobre un solo diccionario de 10k, las colisiones son
masivas — inaceptable). Por eso la composición por componentes es obligatoria. Y si una
columna de nombre **es clave de join** (legacy real), `PolicyCoverageService` emite una
advertencia dura: o se usa `DeterministicToken` (inyectivo salvo colisión criptográfica,
pero no parece nombre) o se acepta el riesgo de fusión de identidades explícitamente.
Regla general: **diccionario donde el humano valida, FPE donde la máquina valida,
tokenización donde la inyectividad importa más que la forma.**

### 2.5 Cuándo diccionario vs. FPE vs. tokenización (resumen normativo)

| Propiedad | FPE | DomainPermutation | Diccionario | Token HMAC |
|-----------|-----|-------------------|-------------|------------|
| Inyectivo (preserva joins sin falsos positivos) | ✔ | ✔ | ✘ (colisiones) | ✔ en la práctica (2⁻¹²⁸) |
| Salida en el dominio exacto de entrada | ✔ | ✔ | ✔ (plausible) | ✘ (solo forma superficial) |
| Requiere dominio cerrado | ✔ (≥10⁶) | ✔ (<10⁶) | ✘ | ✘ |
| Reversible con la clave | ✔ | ✔ | ✘ | ✘ |
| Salida plausible para un humano | ✘ | ✔ | ✔ | ✘ |

### 2.6 Correos electrónicos

`CompositeFormat` sobre `local@dominio`:

- **Parte local:** token HMAC en base32 de longitud fija (default), o derivada del nombre
  ficticio cuando la fila tiene columna de nombre en el mismo dominio de identidad (v2).
- **Dominio:** jamás se conserva (filtra empleador/proveedor) y jamás se genera al azar
  (podría ser un dominio real → correos de prueba a personas reales). Se sustituye por un
  dominio de un **pool reservado** (RFC 2606/6761: `example.com/net/org` y subdominios
  sintéticos `d-<token>.example.com`), elegido determinísticamente por HMAC del dominio
  original. Esto preserva las clases de equivalencia "mismo dominio" (útil para agrupar
  por empresa) sin revelar cuál es — con la fuga de frecuencias documentada en §6.2.
- **Propiedad de seguridad no negociable: el correo enmascarado es estructuralmente válido
  e imposible de entregar.** Un entorno de pruebas que dispara correos reales a clientes
  reales es un incidente; este diseño lo hace imposible por construcción.

### 2.7 Teléfonos

Canonicalización a 10 dígitos nacionales (quitar `+52`, separadores). `FpeNumeric` sobre
el dominio completo de 10 dígitos; flag `PreserveAreaCode` que fija los primeros 2–3
dígitos y cifra el resto (más plausible y preserva geografía para pruebas — y por eso
mismo la filtra: opt-in documentado). **Advertencia de producto:** a diferencia del
correo, no existe un rango telefónico mexicano reservado para ficción; un número
enmascarado *puede* ser el número real de alguien. La política puede fijar un prefijo de
pool configurable para destinos donde se disparen SMS de prueba.

### 2.8 Montos: por qué perturbación y no cifrado

FPE sobre `1,250.00` produce `8,703.41`: determinista y reversible, pero destruye orden,
magnitud, distribución y agregados. Los montos casi nunca son claves de join; su valor en
un entorno enmascarado es **analítico y de prueba** (reportes, corte de límites, reglas de
negocio por rangos). La perturbación acotada preserva eso:

```
masked = round_scale( v · (1 + ε) ),   ε = PRF(k_perturb, canon(v)) → uniforme en [−p, +p]
```

- Determinista por valor canónico (mismo monto → mismo monto perturbado: los cuadres
  exactos entre tablas del mismo dominio sobreviven). `p` configurable por regla (default
  10%). Signo y cero se preservan (un cero suele ser semántico); la escala respeta la
  faceta `fixed_scale` (MONEY = 4).
- El mapeo del PRF a `[−p, +p]` usa los 64 bits altos del HMAC con reducción de sesgo
  despreciable (< 2⁻⁵³); nunca `mod` ingenuo.
- **Cuándo NO usar perturbación:** si el monto es clave de join exacta → `FpeNumeric`
  (respetando la faceta `unsigned`); si la magnitud es en sí el dato sensible (el saldo
  del cliente VIP) → `Redact` o bucketing, porque la perturbación acotada **preserva la
  magnitud por diseño** y un outlier sigue siendo el outlier (§6.5).

### 2.9 Fechas

Mismo razonamiento: una fecha cifrada uniformemente en el dominio (cliente "dado de alta"
en 1954 con contrato de 2031) destruye edad, antigüedad, orden y estacionalidad.

- **Columna de fecha suelta:** `DateShift` — desplazamiento determinista de `±w` días
  (`w` configurable; default 30; para fechas de nacimiento típicamente 365 con
  preservación de año ±1). Preserva orden aproximado y distribuciones; distorsiona día de
  semana y cortes de mes (documentado — si el cliente prueba lógica de fin de mes, debe
  saberlo).
- **Fecha incrustada en identificador (RFC/CURP):** FPE sobre el dominio de fechas
  válidas (§3.4), porque ahí manda la validez estructural, no la plausibilidad analítica.
- **v2 (diferido):** desplazamiento coherente por entidad (todas las fechas de la misma
  persona se desplazan igual, preservando intervalos entre ellas). Requiere linkage de
  entidad que el dominio de identidad ya insinúa, pero complica el contrato; documentado
  como limitación v1.

### 2.10 Subcampos y dominios de identidad compartidos

Una `MaskingRule` puede apuntar a un **subcampo** (la fecha dentro de la CURP) y
compartir dominio de identidad con una columna completa (la columna `fecha_nacimiento`).
Si el cliente lo configura así, ambas se enmascaran con FPE de fechas bajo la misma
clave/tweak y **la coherencia CURP↔columna se preserva**. Es la vía opt-in para recuperar
coherencia semántica parcial sin regenerar identificadores completos. Requiere el
`FieldSelector` de §8.

## 3. (B) Construcción FPE

### 3.1 FF1 sobre red Feistel: qué se implementa exactamente

Se implementa **FF1 de NIST SP 800-38G, sin desviación alguna**, sobre AES-256 de la BCL
(ADR-003). Estructura: red Feistel de **10 rondas** con partición máximamente balanceada
(`u = ⌊n/2⌋`, `v = n − u`) sobre la cadena de numerales en base `radix`; la función de
ronda es un PRF construido como **CBC-MAC de AES** sobre un bloque estructurado que liga
radix, longitudes, número de ronda, el tweak completo y la mitad opuesta interpretada como
entero.

**Por qué 10 rondas y por qué no es negociable:**

- Luby–Rackoff da seguridad asintótica con 4 rondas, pero esos límites **colapsan en
  dominios pequeños** — exactamente el régimen de FPE. Las 10 rondas de FF1 son el margen
  del estándar frente a los ataques conocidos sobre Feistel de dominio chico.
- La historia de FF3 es el contraejemplo aleccionador: 8 rondas con un manejo de tweak más
  simple (XOR en la ronda) permitió el ataque de Durak–Vaudenay que forzó FF3-1. FF1, con
  el tweak procesado dentro del CBC-MAC, no tiene ese vector. **No implementamos FF3-1** y
  no ajustamos el número de rondas en ninguna dirección: un FF1 con 8 rondas "porque va
  sobrado" ya no es FF1 — es un cifrador casero sin análisis, y pierde el único argumento
  de auditabilidad que tiene implementar un estándar: los vectores de prueba oficiales.
- Los ataques de recuperación de mensaje de Bellare–Hoang–Tessaro sobre dominios pequeños
  motivaron el piso actual del estándar: **radix^n ≥ 1.000.000**. Se aplica en
  `Supports()` al activar la política (nunca a mitad de run); por debajo, el dominio es de
  `DomainPermutation` (§3.6).

### 3.2 Contrato del proveedor

`FpeProvider` es puro y thread-safe (§6.3 de architecture.md): el material de clave se
resuelve del `KeyHandle` una vez por run en el adaptador, se expande el key schedule de
AES una vez, y `Mask` no aloca por llamada más que lo inevitable. Determinismo cubierto
por tests de propiedad (biyectividad sobre dominios muestreables completos, estabilidad
bajo re-ejecución) además de los vectores NIST.

### 3.3 Dominios arbitrarios: rank-then-encipher con radix mixto

FF1 cifra cadenas de numerales en una base fija. Los dominios reales de §2 no lo son
(alfabetos distintos por posición, catálogos de fechas). La construcción general:

1. **Rank:** biyección exacta `dominio → [0, N)`. Para dominios producto con alfabeto por
   posición (CURP: 27 × 5 × 27 × 27 × …) es aritmética de radix mixto; para fechas, el
   índice ordinal del día dentro del rango válido. El rank/unrank es código aritmético
   puro, determinista y testeable exhaustivamente.
2. **Encipher:** FF1 con **radix 2** sobre `n = ⌈log₂ N⌉` bits.
3. **Cycle-walking** para el excedente `[N, 2ⁿ)`: ver §3.4.

Elegir radix 2 en el paso 2 no es estético: garantiza `2ⁿ < 2N`, lo que acota el
cycle-walking (esperanza < 2 iteraciones). Con radix 10 el dominio ambiente puede ser
hasta 10× el objetivo y el walking se encarece sin ganar nada.

### 3.4 Cycle-walking: corrección y término

Para cifrar sobre un subconjunto `S ⊆ D` de una permutación `E` sobre `D`: aplicar `E`
repetidamente hasta caer en `S`. Propiedades:

- **Es una biyección sobre `S`:** la restricción de una permutación a la intersección de
  sus ciclos con `S` es una permutación de `S`. Determinista por construcción (mismo valor
  → mismo camino → misma salida).
- **Término:** cada iteración cae en `S` con probabilidad ≈ `N/2ⁿ > 1/2` (bajo el
  modelo de permutación pseudoaleatoria), esperanza < 2 iteraciones,
  `P(> k) < 2⁻ᵏ`. Se fija un tope defensivo de 128 iteraciones cuya superación se trata
  como bug de invariante (con `2ⁿ < 2N` es criptográficamente inalcanzable), no como error
  de datos.
- El número de iteraciones depende del valor (canal temporal teórico); en el modelo de
  amenaza self-hosted sin atacante co-residente se acepta y se documenta (§7.3).
- El mismo mecanismo admite **predicados de exclusión** (palabras inconvenientes de
  RENAPO en CURP, §2.3): `S` = dominio menos la lista negra. La esperanza de iteraciones
  apenas cambia si la exclusión es pequeña.

Cuando el rank exacto es práctico (todos los casos de §2), el cycle-walking solo absorbe
el hueco `[N, 2ⁿ)`. El walking sobre predicados complejos sin rank (cifrar "cadenas que
pasan tal regex") queda explícitamente fuera de v1: todo dominio soportado tiene
rank/unrank exacto.

### 3.5 Tweak: por qué existe y cómo se construye

Sin tweak, una misma clave induce **la misma permutación en todos los contextos**: el
valor `"12345"` se enmascararía igual en el dominio "número de cliente" y en el dominio
"número de empleado", creando correlación entre dominios que no comparten identidad — la
negación exacta de ADR-002 (que descartó el tweak global por esto). El tweak es separación
de dominios barata: cambia la permutación sin gestionar otra clave, y **es público** — su
secreto no aporta seguridad; su estabilidad sí aporta corrección.

Construcción (persistida, parte del contrato de determinismo, ADR-002):

```
tweak_dominio   = UTF8("SchemaScout/s{scheme_version}/dom/{identity_domain_uuid}")
tweak_subcampo  = tweak_dominio ∥ UTF8("/sub/{etiqueta}")     p. ej. "/sub/rfc.fecha"
```

Los subcampos de un `CompositeFormat` usan la misma clave con tweaks derivados: las
permutaciones de la fecha del RFC y de sus letras son independientes entre sí, pero cada
una es consistente en todas las columnas del dominio. FF1 admite tweak de longitud
arbitraria, así que la forma legible-auditable no cuesta nada. El tweak efectivo queda
registrado (vía `scheme_version` + UUID) en cada `MaskingRun`; cambiarlo es cambiar el
esquema, nunca un efecto lateral de un refactor.

### 3.6 `DomainPermutation` (dominios < 10⁶)

Para catálogos finitos (miembros de ENUM, estados, códigos de banco, CPs): permutación
explícita del catálogo por **Fisher–Yates determinista**, alimentado por un stream
AES-CTR con clave derivada `HKDF(k_dominio, info = tweak ∥ "perm")` y muestreo por
rechazo para índices sin sesgo. O(m) memoria; el catálogo más grande (SEPOMEX, ~145k)
cuesta < 1 MB. La permutación se materializa una vez por run y las consultas son O(1).
Mismo contrato de determinismo: clave + tweak + versión del catálogo (el catálogo es
parte del dominio: se persiste su hash en la política — un catálogo actualizado es un
`scheme_version` nuevo).

## 4. (C) Recomputación de dígitos verificadores

Principio: **el verificador no se cifra; se deriva.** El pipeline de `CompositeFormat`:

```
parsear → validar → enmascarar subcampos de carga útil → recomputar verificador → recomponer
```

El verificador del valor enmascarado se calcula con el **algoritmo oficial sobre la carga
útil ya enmascarada**. Consecuencias:

- La salida pasa cualquier validador estructural del cliente (objetivo §1.2).
- El determinismo se conserva: el verificador es función determinista de subcampos
  deterministas.
- La biyectividad se conserva: la carga útil es biyectiva y el verificador no añade ni
  quita información (es redundancia calculada). El dominio efectivo del cifrado es la
  carga útil; el verificador aporta **cero entropía** — cosa que un atacante también
  sabe, y por eso no se cuenta el verificador al evaluar el tamaño de dominio contra el
  piso de 10⁶.

Algoritmos (funciones puras en `SchemaScout.Domain.Masking.CheckDigits`, con vectores de
prueba oficiales/publicados en la suite):

| Documento | Algoritmo |
|-----------|-----------|
| CLABE (díg. 18) | Suma ponderada de los 17 primeros dígitos con pesos cíclicos `3,7,1`, cada producto mod 10; control = `(10 − suma mod 10) mod 10` |
| CURP (pos. 18) | Cada uno de los 17 caracteres se valúa contra la tabla `"0123456789ABCDEFGHIJKLMNÑOPQRSTUVWXYZ"` y se pondera por `(18 − posición)`; dígito = `(10 − suma mod 10) mod 10` |
| RFC (carácter final de homoclave) | Módulo 11 sobre los 12 caracteres previos (con espacio antepuesto en persona moral) valuados por la tabla oficial del SAT, ponderados de 13 a 2; residuo 0 → `'0'`, 10 → `'A'`, resto → `11 − residuo` |

Entradas cuyo verificador **no** valida (legacy sucio): no entran al `CompositeFormat`;
se desvían a `DeterministicToken` con la forma del tipo (misma longitud y clase de
caracteres) **sin** recomputar verificador — preservación de la partición válido/inválido
(§1.3). El desvío se contabiliza por columna en el `MaskingRun` y el dry-run (§9 de
architecture.md) lo detecta antes de procesar volumen. Modo `Strict` opcional por regla:
abortar el run si el porcentaje de inválidos supera un umbral (síntoma de que la columna
no es lo que la política cree que es).

## 5. (D) Gestión de claves

Extiende ADR-008; nada de esta sección viaja por contratos de dominio (solo `KeyHandle`).

### 5.1 Jerarquía

```
Master key (instalación)          — fuera del metadata store: DPAPI / fichero protegido / env
  └── claves de dominio           — 256 bits ALEATORIOS por IdentityDomain, envueltas con
      (tabla crypto_key)            AES-GCM bajo la master; KCV por clave
        └── subclaves de uso      — HKDF(k_dominio, info = "ff1" | "hmac-token" | "dict" |
            (efímeras, por run)     "perturb" | "perm"), derivadas en memoria por run
```

Decisiones y porqués:

- **Claves de dominio aleatorias, no derivadas de la master.** Si fueran
  `HKDF(master, dominio)`, rotar la master rotaría *todas* las claves de dominio y con
  ellas todas las máscaras (§5.3). Con claves aleatorias envueltas, rotar la master es
  re-envolver (`unwrap` + `wrap`): operación de segundos, **cero impacto en los datos**.
- **Subclaves por algoritmo vía HKDF.** El mismo material crudo jamás alimenta dos
  algoritmos (FF1 y HMAC de tokenización, p. ej.): higiene estándar que elimina clases
  enteras de interacciones. Se derivan al resolver el `KeyHandle` y se destruyen
  (`ZeroMemory`) al cerrar el run.
- **KCV por clave (ADR-008):** cifrado de un bloque fijo, truncado. Se verifica antes de
  cada run: una master incorrecta se detecta en milisegundos, no tras generar un destino
  entero de basura determinista.
- **Por proyecto:** los dominios de identidad pertenecen a una `MaskingPolicy` y esta a un
  proyecto; el borrado de proyecto ofrece **destrucción de claves** (§5.4).

### 5.2 Rotación de la master key

Programada o por compromiso: generar master nueva, re-envolver todas las filas de
`crypto_key`, verificar KCVs, invalidar la anterior. Sin efecto en máscaras ni destinos.
El runbook de backup (verificación obligatoria en onboarding, ADR-008/R6) aplica a cada
rotación: master nueva sin backup verificado = rotación no completada.

### 5.3 Rotación de claves de dominio: qué pasa con lo ya enmascarado

Aquí no hay magia y el diseño lo dice sin eufemismos: **una clave de dominio nueva produce
máscaras nuevas.** Todo destino generado con la clave anterior es internamente consistente
pero **incompatible** con cualquier run futuro. La salvación estructural es que
SchemaScout nunca escribe en la fuente (ADR-006): los destinos son **derivados
desechables** — no se "migran"; se **regeneran** completos desde la fuente con la clave
nueva y los anteriores se destruyen o se marcan obsoletos.

Mecánica: `key_version` por dominio en `crypto_key`; cada `MaskingRun` registra el mapa
`dominio → key_version` junto al `scheme_version` (mismo patrón que R11); un destino jamás
mezcla versiones de clave de un mismo dominio (se valida al arrancar el run). La tensión
de fondo se gestiona como producto, no como cripto: la higiene pide rotar y el
determinismo pide no rotar (fixtures de prueba estables entre regeneraciones). Por eso la
rotación de dominio **no es automática nunca**: es un evento explícito, versionado y con
consecuencia documentada ("sus entornos generados dejan de ser comparables con los
anteriores"), reservado a compromiso de clave o a decisión deliberada del cliente.

### 5.4 Destrucción de claves (crypto-shredding)

Consecuencia útil de que las máscaras no requieran la clave para *leerse*: destruir la
clave de dominio no daña ningún destino existente — elimina para siempre la capacidad de
(a) reproducir el mapeo en runs futuros y (b) montar el ataque de diccionario del §6.1
contra esos destinos. "Cerrar proyecto" ofrece destrucción de claves como acción
explícita e irreversible: los destinos existentes pasan de pseudonimizados-con-clave-viva
a un estado sustancialmente más cercano al dato disociado en términos de la LFPDPPP.
No es una declaración jurídica automática (§6.7), pero es la palanca técnica correcta.

## 6. (E) Riesgos residuales — límites del esquema

*Esta sección está redactada para la documentación del producto. Describe lo que el
enmascaramiento de SchemaScout NO protege. Ninguna técnica de esta categoría —de ningún
proveedor— elimina estos límites; la diferencia está en decirlos.*

### 6.1 El determinismo es la garantía y es la fuga

La propiedad que hace funcionar los joins — mismo valor, misma máscara — implica que el
dataset enmascarado **preserva el patrón completo de repeticiones** del original: qué
valor aparece cuántas veces, junto a cuáles, en qué tablas. Es cifrado determinista a
granularidad de valor (el análogo de ECB), y de ahí se derivan los ataques siguientes.
Además, quien posea la clave del dominio puede montar un **ataque de diccionario**:
enmascarar todos los RFC/CURP/CLABE posibles o plausibles y buscar coincidencias — con
dominios de entrada enumerables, poseer la clave equivale a poder revertir. La clave es,
por tanto, tan sensible como los datos originales (por eso §5 y ADR-008 existen).

### 6.2 Ataques de frecuencia

Si la distribución del dato original es pública o estimable, la distribución de las
máscaras la delata. El caso extremo es **cardinalidad baja**: en la permutación de las 32
entidades federativas, la más frecuente en un padrón nacional será CDMX/Estado de México
con alta probabilidad — el histograma revela la permutación casi completa, con clave de
256 bits y todo. Lo mismo aplica a códigos de banco (concentración en 4–5 bancos),
dominios de correo (la clase más frecuente es Gmail) y miembros de ENUM. **Regla honesta:
en dominios pequeños con distribución sesgada y pública, la permutación con clave
garantiza validez estructural del destino, no confidencialidad del valor.** Donde eso no
baste, la alternativa es `Redact` — al precio de la utilidad.

### 6.3 El formato preservado es, en sí, información

Un RFC enmascarado sigue diciendo "aquí hay un RFC" (y si es de 12 o 13, si el titular es
persona moral o física). La CURP enmascarada preserva sexo (passthrough documentado,
§2.3), siglo de nacimiento y que el titular existe. La perturbación de fechas preserva la
edad aproximada. Preservar formato es preservar metadatos: es el trato que se acepta a
cambio de que el software del cliente siga funcionando.

### 6.4 Inferencia por datos auxiliares y por composición

Quien conozca *parcialmente* el dato original puede anclarse: si un atacante sabe que la
persona X es cliente y conoce su patrón (fechas aproximadas, sucursal, monto atípico),
puede localizar su fila enmascarada — y el determinismo propaga el hallazgo: **una
identidad resuelta se resuelve en todas sus apariciones en todas las tablas del dominio.**
La composición de cuasi-identificadores preservados (CP permutado dentro del estado +
fecha perturbada ±30 días + sexo) puede seguir siendo única para individuos concretos.
SchemaScout **no garantiza k-anonimato ni privacidad diferencial**; no es lo que esta
clase de herramienta hace, y quien lo afirme de un producto de FPE está vendiendo humo.

### 6.5 La perturbación no esconde outliers

La perturbación acotada preserva magnitud por diseño: el depósito de 500 millones seguirá
siendo un depósito de ~500 millones, y si en el banco hay uno, está identificado. Para
valores extremos y poblaciones pequeñas, la perturbación protege el valor exacto, no la
identidad del extremo. Alternativas cuando esto importa: bucketing, `Redact`, o exclusión
de la fila del destino.

### 6.6 Colisiones de diccionario

La sustitución de nombres no es inyectiva (§2.4): existe probabilidad no nula de que dos
personas distintas reciban el mismo nombre ficticio. Mitigada por composición por
componentes (~1 caso por millón de identidades distintas), es tolerable para visualización
y pruebas; no lo es si el nombre actúa como clave — para eso está la advertencia de
cobertura y el desvío a tokenización.

### 6.7 Qué es esto bajo la LFPDPPP — y qué no es

Los datos enmascarados con clave viva son **pseudonimización**: la re-identificación es
técnicamente posible para quien controle la clave o combine los vectores de §6.1–§6.4. El
dataset enmascarado debe tratarse como datos personales — con menos exposición, no con
ninguna — mientras exista capacidad razonable de reversión. La destrucción de claves
(§5.4) y la reducción de campos preservados mueven el dato hacia la disociación; la
calificación jurídica concreta corresponde al responsable del tratamiento y a su asesoría,
no a esta herramienta. SchemaScout **reduce la superficie de exposición de los entornos
no productivos; no exime del cumplimiento de la ley.**

### 6.8 Lo que queda fuera del perímetro

- **Columnas sin regla:** una columna de texto libre ("observaciones") con PII pegada por
  usuarios no se protege sola. `PolicyCoverageService` reporta columnas sin cubrir y el
  default para tipos exóticos es exigir regla explícita (nunca passthrough silencioso,
  §8 de architecture.md), pero detectar PII dentro de texto libre es roadmap, no v1.
- **El operador con acceso a claves o a la fuente** está fuera del modelo de amenaza del
  masking (es el modelo de amenaza del control de acceso).
- **Canales laterales de la máquina self-hosted** (timing del cycle-walking, memoria):
  aceptados y documentados; ver §7.3.

## 7. (F) Frontera criptográfica: qué NO se implementa aquí

### 7.1 Prohibido implementar (sin excepción ni debate)

Todo lo siguiente viene de la BCL de .NET 8 y **jamás** se reimplementa, "optimiza" ni
envuelve con lógica propia que altere su semántica:

| Necesidad | API BCL | Nota |
|-----------|---------|------|
| Cifrado por bloque | `System.Security.Cryptography.Aes` | Único primitivo bajo FF1 y bajo el stream CTR de §3.6 |
| Envoltura de claves | `AesGcm` | Nonce aleatorio de 96 bits por envoltura, almacenado junto al criptograma; tag de 128 bits |
| MAC / PRF | `HMACSHA256` | Tokenización, diccionarios, perturbación, KCV |
| Derivación de subclaves | `System.Security.Cryptography.HKDF` (RFC 5869) | Nunca "hash de concatenaciones" casero |
| Aleatoriedad de claves y nonces | `RandomNumberGenerator` | `System.Random`/`Guid.NewGuid()` quedan prohibidos para todo uso criptográfico |
| Master key en reposo (Windows) | `ProtectedData` (DPAPI) | |
| Comparaciones de secretos | `CryptographicOperations.FixedTimeEquals` | KCVs, verificación de envolturas |
| Borrado de material | `CryptographicOperations.ZeroMemory` | Al cerrar cada run |

Y categóricamente: ningún cifrador propio, ninguna función hash propia, ningún DRBG
propio, ningún KDF propio, ningún modo autenticado propio, ninguna "ofuscación" propia
como sustituto de nada de lo anterior. Tampoco FF3-1 (historial de roturas, §3.1) ni
variantes de FF1 con parámetros ajustados.

### 7.2 Lo único in-house, y bajo qué condiciones

ADR-003 autoriza exactamente una pieza criptográfica propia: **la composición del modo
FF1 sobre el AES de la BCL** (más el Fisher–Yates de §3.6, que es composición sobre
AES-CTR + HKDF). Condiciones no negociables:

1. Implementación literal de SP 800-38G: mismos nombres de variables que el estándar en
   el código, para que la revisión línea-a-línea contra el documento sea mecánica.
2. Los **vectores de prueba oficiales de NIST** para FF1 en la suite, más tests de
   propiedad: biyectividad exhaustiva en dominios chicos muestreables, determinismo bajo
   re-ejecución y entre plataformas, `mask(canon(a)) == mask(canon(b))` para
   representaciones equivalentes (R2).
3. Rank/unrank, cycle-walking y dígitos verificadores son aritmética determinista, no
   criptografía — se implementan aquí con tests exhaustivos por dominio (todos los días
   de un siglo, catálogos completos, los tres verificadores contra casos publicados).
4. Es, junto con `CanonicalValueEncoder`, el primer código del proyecto y el de mayor
   presupuesto de revisión (ADR-003): un bug aquí corrompe datos de forma determinista y
   silenciosa.

### 7.3 Desviación aceptada y documentada

La aritmética de FF1 sobre `BigInteger` de .NET **no es de tiempo constante**, y el número
de iteraciones de cycle-walking depende del valor. En el modelo de amenaza declarado
(self-hosted, sin atacante co-residente midiendo tiempos del proceso) se acepta; se
documenta para que la aceptación sea del cliente y no nuestra por omisión. Si el modelo de
despliegue cambiara (SaaS multi-tenant), esta decisión se revisita antes que ninguna otra.

## 8. Cambios de contrato requeridos

Consolidado de lo que este diseño añade a los contratos de architecture.md:

1. **`MaskingMethod`** gana los miembros: `DictionarySubstitution`, `BoundedPerturbation`,
   `DateShift`, `CompositeFormat` (se suman a `FpeNumeric | FpeAlphanumeric |
   DomainPermutation | DeterministicToken | Redact | Passthrough`).
2. **`FieldSelector`** (nuevo VO): columna + subcampo opcional (`rfc.fecha`), para que un
   subcampo pueda pertenecer a un dominio de identidad compartido (§2.10). `ColumnSelector`
   pasa a ser el caso sin subcampo.
3. **`ValueDomainDescriptor`** describe dominios producto con alfabeto por posición,
   rangos de fecha y catálogos versionados por hash (SEPOMEX, bancos, diccionarios de
   nombres: el hash del catálogo forma parte del contrato de determinismo, §3.6).
4. **`MaskingRun`** registra por dominio: `key_version`, hashes de catálogos efectivos y
   conteo de desvíos a token por invalidez (§4).
5. **`crypto_key`** gana `key_version` y el estado `destroyed` (crypto-shredding, §5.4).
6. **`PolicyCoverageService`** emite advertencia dura cuando un método no inyectivo
   (`DictionarySubstitution`) cubre una columna que participa en hipótesis confirmadas o
   FKs declaradas (§2.4).
7. Nuevo ADR propuesto: **ADR-013 — Verificadores derivados y partición válido/inválido**
   (decisiones §1.3 y §4, citables desde la documentación de producto).
