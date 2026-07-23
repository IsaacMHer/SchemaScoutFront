# ADR-014 — Pipeline de ejecución de enmascaramiento

**Estado:** aceptada

## Contexto

Ya existen: los `IMaskingProvider` criptográficos por método ([masking-engine.md](../masking-engine.md)),
el agregado `MaskingPolicy` con `IdentityDomain`/`MaskingRule` (ADR-002), el `IKeyVault` que resuelve
`KeyReference → KeyHandle` (ADR-008), la tabla `masking_run` (log de auditoría con `scheme_versions`,
`sink_descriptor`, `rows_processed`, `status`) y la maquinaria de orquestación de ADR-013 (cola en
proceso, `RetryExecutor` + `IFailureClassifier`, `LatestValueProgressPump`, publicación SignalR,
cancelación real). Lo que falta es **el motor que aplica todo eso sobre una base real**: el pipeline
Extract → canonicalizar → enmascarar → escribir de §9 de architecture.md.

Restricciones heredadas que acotan el diseño: jamás escribir en la fuente (ADR-006); la fuente es
idealmente una réplica y la presión sobre ella es un riesgo catalogado (R4); el determinismo por
dominio de identidad es la única garantía de integridad referencial (ADR-002) y su contrato está
versionado (R11); runs de horas exigen reanudación sin rehacer trabajo. Seis preguntas quedaban por
resolver: (A) modos de destino, (B) extracción streaming, (C) integridad referencial al escribir,
(D) ubicación y contrato del `CanonicalValueEncoder`, (E) transaccionalidad y reanudación,
(F) orden de procesamiento, concurrencia y progreso.

El motor (`MaskingRunEngine`) vive en `src/SchemaScout.Domain/Masking/Execution/`: orquesta piezas
puras de dominio (canonicalización, proveedores) a través de puertos driven nuevos (`ITableDataReader`,
`IMaskedDataSink`, `IMaskingRunStore`), con implementaciones por motor en un ensamblado de
infraestructura nuevo (`SchemaScout.Infrastructure.MaskingExecution`). Un `MaskingRunWorker`
(`BackgroundService`) lo conduce, reutilizando los componentes de ADR-013.

## Decisión

### A) Destino (`IMaskedDataSink`): tres modos; el primario del MVP es escritura directa sobre una copia restaurada

Los tres modos comparten el núcleo (extracción, canonicalización, enmascarado, checkpoints); cambia
solo el escritor detrás del puerto:

| Modo | A favor | En contra |
|------|---------|-----------|
| **DirectUpdate** (UPDATE por clave sobre copia restaurada por el cliente) | El destino es una base completa y funcional: sprocs, vistas, índices, usuarios y toda la data no enmascarada llegan gratis con el restore. Solo se escriben las columnas con regla (mínimo movimiento de datos). Reanudación natural por rango de clave. El destino valida empíricamente: un valor que no cabe en su tipo falla en el acto, no en casa del cliente. Los datos nunca salen de la infraestructura del cliente. | Exige que el cliente restaure una copia y otorgue una credencial de escritura **al destino**. Hay que neutralizar FKs/triggers durante el run (ver abajo). Presión sobre el transaction log del destino. Riesgo de apuntar al destino equivocado → mitigado por construcción (ver abajo). |
| **SqlScript** (scripts SQL de UPDATE que aplica el cliente) | Cero acceso de escritura del producto a nada: vendible cuando no dejan tocar su infraestructura. Artefacto auditable antes de aplicarse. | Archivos enormes (millones de UPDATEs), aplicación lenta, y la reanudación *de la aplicación* pasa a ser problema del DBA. Escaping de binario/unicode por motor. Sin verificación automática salvo los scripts wrapper que generemos. |
| **Export** (volcado a base nueva / archivos) | Control total de lo que sale: todo valor del destino pasó por la política (defensa en profundidad frente a omisiones). Destino limpio sin restore. | Generar DDL por motor es un proyecto en sí mismo (sprocs, triggers, vistas y permisos no viajan); obliga a leer TODAS las tablas y columnas, no solo las enmascaradas; fidelidad de tipos nativos a cargo nuestra. |

**Modo primario del MVP: DirectUpdate.** Es el flujo que el cliente ya conoce (restaurar backup en
no-producción y enmascarar ahí), evita el mayor coste de Export (DDL) y el peor coste operativo de
SqlScript (aplicación manual de gigabytes de UPDATEs). **SqlScript entra al MVP como segundo modo**
porque su coste marginal es bajo (mismo pipeline, otro escritor + scripts wrapper de constraints) y
desbloquea el escenario de cero escritura. **Export se difiere post-MVP**; el contrato del puerto ya
lo admite sin cambios (un escritor de filas completas en vez de UPDATEs).

Mitigaciones estructurales del modo DirectUpdate:

1. **`MaskedTargetRef` es un tipo distinto de `DataSourceRef`.** El destino se registra y resuelve
   por su propio tipo, con credenciales vía `ISecretStore` igual que las fuentes. Cruzar la conexión
   de la fuente con la del destino es un error de compilación — la misma defensa que ADR-006 aplica
   entre fuente y metadata store, extendida a la frontera fuente/destino.
2. **Fingerprint de destino ≠ fuente.** En `PreflightAsync`, el sink comprueba la identidad de la
   instancia destino por los medios del motor y la compara con el `DataSourceRef` origen; si no puede
   **probar** que son bases distintas, el run no arranca. La confirmación humana del destino queda
   registrada en `audit_log`, como toda operación sensible.
3. **Marker en el destino** (`schemascout_run_marker`, tabla pequeña creada en la base destino):
   registra `run_id`, `scheme_versions` y `key_versions`. El preflight rechaza un destino que ya
   contiene un run completo con un mapa de claves incompatible — un destino jamás mezcla
   `key_version` de un mismo dominio (masking-engine §5.3) — y advierte si hay otro run a medias.
4. **FKs y triggers: neutralización explícita, no orden topológico.** Con constraints inmediatas
   ningún orden de UPDATE funciona: actualizar primero el padre rompe los hijos que apuntan al valor
   viejo; primero los hijos rompe la referencia al valor nuevo aún inexistente. El preflight enumera
   FKs y triggers habilitados sobre tablas con reglas y **genera los scripts de
   deshabilitación/rehabilitación por motor**: SQL Server `NOCHECK` / `WITH CHECK CHECK` (la
   rehabilitación revalida y es la prueba de integridad, ver C); MySQL `foreign_key_checks` (¡su
   rehabilitación NO revalida! → verificación de huérfanos explícita, ver C); PostgreSQL drop/recreate
   de FKs (la recreación valida; las RI triggers exigen superusuario, por eso drop/recreate y no
   `DISABLE TRIGGER`). El run verifica el estado "constraints neutralizadas" antes de escribir.
   En SqlScript, los mismos scripts wrapper acompañan al artefacto.

### B) Extracción streaming: paginación keyset sobre la clave; el lote es la unidad de todo

**Decisión:** lotes sucesivos `WHERE clave > @última ORDER BY clave` con límite por motor
(`TOP`/`LIMIT`/`FETCH FIRST`), sobre la clave de ordenación elegida: la PK; si no hay PK, el mejor
índice único con todas sus columnas NOT NULL; si no hay ninguno, **pasada única streaming** (ver
fallback). Para PKs compuestas: comparación de tuplas `(a,b) > (@a,@b)` en PostgreSQL/MySQL; en
SQL Server, que no la soporta, expansión `(a > @a) OR (a = @a AND b > @b)` generada por el adaptador.

El lote es la unidad de **checkpoint** (E), de **reintento** (`RetryExecutor` + `IFailureClassifier`
de ADR-013), de **cancelación** y de **commit en destino**. Cada lote es una consulta corta de
segundos: compatible con reintentos, con QoS entre consultas (F) y con réplicas justas (R4).

**Por qué no cursores de servidor:** su semántica diverge por motor justo donde duele. MySQL no
expone cursores server-side portables al conector (solo dentro de rutinas almacenadas). SQL Server
los penaliza con round-trips por `FETCH`, y su streaming por defecto ("firehose") es precisamente la
alternativa sin unidad de reanudación. PostgreSQL los soporta pero ligados a la transacción abierta
(salvo `WITH HOLD`, que materializa): un cursor de horas es estado del servidor rehén de cualquier
reconexión, incompatible con reintento por lote. El keyset paga un index seek O(log n) por lote —
nada — y es idéntico en semántica en los tres motores. **OFFSET** queda descartado por coste
cuadrático, y el **stream único sin paginar** por no tener unidad de reanudación (una caída a las 3
horas rehace la tabla entera).

**Fallback sin clave única:** la tabla se procesa en una pasada streaming única; su unidad de
reanudación es la tabla entera (coherente con la filosofía de ADR-013: completa o no se produce),
con advertencia de preflight y un guardarraíl de tamaño (sobre el umbral exige confirmación
explícita). Las claves únicas con columnas NULL se descartan como clave de paginación (los
predicados `>` con NULL no definen un orden total) y se cae al siguiente candidato. Las filas
duplicadas íntegras se enmascaran idénticas por determinismo: inofensivo.

**Consistencia MVCC, dicha sin eufemismos:** cada lote es una lectura independiente; filas
insertadas o actualizadas durante el run pueden aparecer mezcladas entre lotes. El determinismo
hace que *cualquier* versión de una fila se enmascare correctamente (la máscara es función del
valor, no del dataset observado), así que el resultado es siempre un destino internamente
consistente, aunque puede no corresponder a un único corte temporal de la fuente. Recomendación
operativa: réplica pausada o ventana de baja escritura. Un modo "snapshot por tabla" (transacción
`REPEATABLE READ` por tabla) queda como opción post-MVP.

### C) Integridad referencial al escribir: se sostiene sin coordinación entre tablas — con condiciones verificables en preflight

**Se sostiene estructuralmente.** La máscara es función pura del valor canónico bajo (clave, tweak,
`scheme_version`) del dominio: cualquier fila, en cualquier tabla, procesada en cualquier orden y en
cualquier momento, produce la misma máscara. No existe paso de sincronización entre tablas, ni
dependencia del dataset observado (los catálogos de `DomainPermutation` y los diccionarios vienen
de la definición del tipo y de datos de referencia estáticos, no de los datos muestreados), así que
incluso valores insertados en la fuente *después* del snapshot se enmascaran consistentemente. NULL
en componentes de FK se preserva como NULL y sigue sin hacer join, como en origen.

Las condiciones necesarias son **estáticas** — se verifican en preflight sin tocar datos:

1. **Cobertura simétrica:** para toda FK declarada (y toda hipótesis confirmada incorporada a la
   política) en la que al menos un extremo se enmascara, ambos extremos están en el mismo
   `IdentityDomain`. Un extremo enmascarado y el otro no → el run no arranca; el usuario lo resuelve
   explícito (dominio común o `Passthrough` documentado).
2. **Inyectividad en columnas clave:** un método no inyectivo (`DictionarySubstitution`) sobre una
   columna que participa en FK o constraint única es **error de preflight**, no advertencia
   (endurece la "advertencia dura" de masking-engine §8.6 a nivel del motor).
3. **Completitud de alcance:** todas las columnas de un dominio presentes en el esquema del run
   deben estar en el run. Un run que enmascara la hija pero no la madre rompe el join.
4. **Ajuste al tipo destino:** la salida debe pertenecer al dominio de la columna (el
   `OutputDomain` se construye desde las facetas de la propia columna; el dry-run de §9 lo verifica
   empíricamente por muestra antes de procesar volumen).

Casos donde **NO** se sostiene, y su manejo:

- **Claves compuestas:** la igualdad de tuplas se preserva componente a componente (cada componente
  se enmascara por su dominio). El riesgo es cobertura parcial asimétrica — componente enmascarada
  en un extremo y no en el otro — y lo captura la regla 1 aplicada por columna.
- **Columnas polimórficas** (discriminador + id que apunta a varias tablas): su dominio de valores
  es la unión de varios dominios. En v1 solo se soportan cuando TODOS los padres posibles y la
  columna polimórfica comparten un único `IdentityDomain` (típicamente `DeterministicToken` sobre
  todos los ids); en caso contrario la columna queda en `Redact`/`Passthrough` con advertencia. No
  se infieren automáticamente: las declara el autor de la política (confirmación humana, ADR-007);
  el preflight puede *sugerirlas* cuando una columna solapa con varias PKs confirmadas.
- **FKs hacia tablas fuera del alcance del run o hacia sistemas externos:** imposible de preservar
  por construcción; el preflight las lista y la documentación lo declara.
- **Columnas auto-generadas o computadas** (`IsAutoIncrement`, `IsComputed`, `IsEngineGenerated`):
  nunca se leen ni se escriben (su `ColumnDef` ya lo proclama); una regla sobre ellas es error de
  preflight.

**Prueba empírica de cierre:** al rehabilitar constraints con validación (SQL Server `WITH CHECK`,
PostgreSQL recreación), la propia base verifica la integridad. En MySQL, cuya rehabilitación no
revalida, el motor ejecuta **conteo de huérfanos por FK** (anti-join) y lo registra en el run;
esa misma verificación corre en los demás motores como doble check y como evidencia para el cliente.

### D) Canonicalización: `CanonicalValueEncoder` es un servicio de dominio puro, dirigido por dos entradas

Vive en `SchemaScout.Domain.Masking` (ya catalogado como servicio de dominio en §4.6 de
architecture.md; `CanonicalizationRules` persiste las reglas y declara que el encoder "las aplica
pero no vive aquí"). Es puro y sin estado porque es la mitad del contrato de determinismo
(R2/R11): se cubre con tests de propiedad `mask(canon(a)) == mask(canon(b))` junto a los proveedores.

**Dos entradas, dos responsabilidades:**

- el `TypeDescriptor` de la **columna** gobierna el **parseo**: cómo se interpreta el valor crudo
  del driver (MONEY con símbolo y `fixed_scale=4`, literal de miembro de ENUM, collation, unsigned);
- las `CanonicalizationRules` persistidas del **dominio** gobiernan la **normalización semántica**
  (trim, case folding, forma numérica). Esas reglas se decidieron al activar la política — la
  collation CI capturada en el snapshot fuerza `CaseFold` en todo el dominio (ADR-002) — y el
  encoder solo las aplica: no decide nada por sí mismo, condición para que el determinismo sea
  auditable.

**Ida (`ToCanonical`):** valor del driver → canónico. Formas por familia: enteros/decimales sin
separadores ni símbolo y sin ceros a la izquierda, respetando escala fija; texto con trim/case-fold
según reglas; fechas `yyyy-MM-dd`; booleanos `'0'/'1'`; ENUM por literal de miembro (no su índice);
UUID forma `'d'` minúscula; binario hex minúscula. El valor sucio es el caso normal en legacy, así
que el fallo **no** es excepción en el hot path: `ToCanonical` devuelve un resultado con
`CanonicalizationFailure` (`Unparseable`, `OutOfDeclaredDomain`) y el pipeline aplica el desvío a
`DeterministicToken` sin recomputar verificador (masking-engine §4), contabilizado por columna.

**Vuelta (`FromCanonical`):** canónico enmascarado → valor tipado asignable a la columna destino
(cadena numérica → entero, ISO → `DateOnly`, literal de ENUM, redondeo a `fixed_scale`). Por
construcción no falla: el `OutputDomain` se derivó de las facetas de la propia columna y `Supports()`
lo validó al activar la política; lanza `FormatNotMaskableException` solo como defensa de invariante.

**Consecuencia que se documenta al cliente:** la vuelta escribe la **forma canónica**, no la
representación original: `'0042'` enmascara y vuelve como `'7301'`; el padding y el casing
incidental del origen no sobreviven. Es el precio explícito de R2: se preserva la igualdad, no el
formato. Donde hay gramática (RFC/CURP/CLABE), el verificador recomputado mantiene la validez
estructural aunque la forma no sea idéntica a la original.

### E) Transaccionalidad y reanudación: idempotencia estructural + checkpoint después del commit

**Matiz a la premisa:** re-enmascarar el mismo valor *crudo* da el mismo resultado (determinismo);
enmascarar un valor *ya enmascarado* daría uno distinto, pero eso exigiría leer del destino, y el
pipeline jamás lo hace — la fuente es la única entrada (ADR-006). Los dos peligros reales de una
reanudación son otros: **rehacer horas de trabajo** (problema de eficiencia) y **reanudar con un
esquema distinto del que escribió los lotes previos** (problema de corrección). El diseño los
resuelve con checkpointing y fijación de esquema, respectivamente.

**Idempotencia estructural:** toda escritura es una asignación absoluta derivada de la fuente
(`UPDATE ... WHERE clave = valor_original`). Reescribir un lote es inócuo; incluso cuando la PK
misma se enmascara, una reescritura tras caída no encuentra la fila por su valor original (ya lleva
el enmascarado) y actualiza 0 filas: converge. Los scripts SqlScript heredan la misma propiedad:
re-aplicarlos es seguro.

**Checkpoint por tabla y rango de clave**, en tabla nueva del metadata store:

```sql
CREATE TABLE masking_run_table (
    run_id          uuid NOT NULL REFERENCES masking_run(id) ON DELETE CASCADE,
    schema_name     text NOT NULL,
    table_name      text NOT NULL,
    status          text NOT NULL DEFAULT 'pending'
                    CHECK (status IN ('pending','running','done','failed','skipped')),
    ordering_key    jsonb,          -- columnas de la clave de paginación elegida; NULL = pasada única
    last_key        jsonb,          -- checkpoint: última clave COMPROMETIDA en destino
    rows_processed  bigint NOT NULL DEFAULT 0,
    invalid_values  bigint NOT NULL DEFAULT 0,   -- desvíos a token por invalidez (§4 masking-engine)
    started_at      timestamptz,
    finished_at     timestamptz,
    error_detail    text,
    PRIMARY KEY (run_id, schema_name, table_name)
);
```

**Regla de oro: el checkpoint se escribe DESPUÉS del commit del lote en destino.** Análisis de
ventanas de fallo: (i) caída antes del commit → el lote se rehace; (ii) caída entre commit y
checkpoint → el lote se reescribe idéntico (idempotencia); (iii) caída después del checkpoint →
nada que rehacer. Las tres convergen. Checkpointar antes perdería trabajo comprometido: prohibido.

**Reanudación:** al arrancar, `MaskingRunWorker` lista runs en `running` (por construcción ninguno
lo está de verdad si el proceso que los movía ahí ya no existe — el mismo patrón que
`ListInterruptedAsync` de ADR-013) y los reanuda: tablas `done` se saltan, la tabla en curso retoma
desde `last_key`, tablas sin clave se repiten enteras. Un comando `ResumeMaskingRun` transiciona
`failed → running` y re-encola. `cancelled` es terminal: fue decisión del usuario.

**Fijación del esquema (pinning):** al arrancar el run se persisten la política (inmutable una vez
activa, referenciada por id), los `scheme_versions` por dominio (columna ya existente), el mapa
dominio → `key_version` (previsto en masking-engine §8.4), el `sink_descriptor` y el plan resuelto
por tabla. La reanudación usa **exactamente** ese plan — nunca re-lee la política vigente — y si la
clave de un dominio fue destruida (crypto-shredding §5.4) el run no puede reanudarse: falla alto y
claro, jamás enmascara con otra clave.

**Granularidad transaccional:** un commit por lote en destino (nunca una mega-transacción de horas:
transaction log y bloqueos); un upsert de checkpoint por lote en el metadata store (ruido trivial).
Esto reconcilia §4.5: `masking_run` sigue siendo el registro de auditoría (ciclo de vida +
contadores), y el estado operativo mutable vive en `masking_run_table`.

**Límites honestos:** si el operador edita el destino a mano entre fallo y reanudación, nada lo
detecta (fuera del modelo de amenaza). Si la fuente cambió entre tramos, cada fila queda enmascarada
en la versión que tenía cuando se leyó (ver B).

### F) Orden, concurrencia y progreso

**Orden de tablas:** cualquiera es correcto (función pura por valor). Default: ascendente por
estimación de filas del snapshot, desempate por nombre — determinista, valida el pipeline completo
(canonicalización, sink, checkpoint) sobre tablas chicas antes de comprometer horas a las grandes,
y da progreso visible temprano. Configurable.

**Fase 0 — dry-run (§9, R3):** antes de cualquier escritura, muestra por columna enmascarada,
validación contra el dominio declarado, conteo de inválidos por columna; el modo `Strict` por regla
aborta si se supera el umbral.

**Concurrencia — tres recursos, un techo cada uno:**

- **Fuente:** 1 lector por run (default; configurable hasta 2, alineado con
  `SamplingBudget.MaxConcurrentSourceQueries`). La fuente es idealmente réplica pero sigue siendo
  del cliente (R4).
- **CPU:** enmascarado paralelo **dentro** del lote (`MaxDegreeOfParallelism` = núcleos; los
  proveedores son thread-safe por contrato, §6.3).
- **Destino:** 1 escritor por run; commit por lote.

Estructura: por tabla, lector → canal acotado (capacidad 4 lotes) → enmascarado paralelo →
escritor; **tablas secuenciales en v1** (la CPU ya se satura dentro del lote; la concurrencia entre
tablas queda como knob futuro). Tamaño de lote default 5.000 filas (configurable 500–100.000):
equilibrio entre round-trips a la fuente, frecuencia de commit, tamaño del re-trabajo por caída y
latencia del primer checkpoint. Retardo opcional entre lotes (QoS, como
`MinDelayBetweenQueries` del presupuesto de muestreo).

**Progreso al `masking_run` existente:** el engine reporta `IProgress<MaskingRunProgress>` (tabla
actual, tablas hechas/total, filas, filas/s, inválidos); se absorbe con el `LatestValueProgressPump<T>`
ya existente (nunca bloquea al hilo que reporta), se publica por SignalR vía un publisher de masking
equivalente a `IAnalysisProgressPublisher`, y se persiste *throttled* (≥3 s) en
`masking_run.rows_processed`/`status` y en la fila de `masking_run_table`. Reintentos por lote con
`RetryExecutor` + `IFailureClassifier` — nunca ante errores de permisos.

**Worker propio, no extensión de `AnalysisJob`:** `analysis_job` modela fases sin checkpoints
internos ("completa o no se produce"); `masking_run` tiene registro durable propio, FK a política y
semántica de reanudación a mitad de fase. Forzarlo en `analysis_job` arrastraría columnas nulas y
una máquina de estados ajena. Se reutilizan los **componentes** (cola, pump, clasificador, patrón de
cancelación doble), no la tabla.

## Contratos

Firmas — sin implementación — en el estilo de §6 de architecture.md.

```csharp
namespace SchemaScout.Domain.Ports;

// ===================== A) Destino =====================

/// <summary>Tecnología de destino de un run de enmascaramiento.</summary>
public enum MaskedSinkKind
{
    /// <summary>UPDATE por clave sobre una copia restaurada por el cliente (modo primario del MVP).</summary>
    DirectUpdate,

    /// <summary>Scripts SQL de UPDATE que el cliente aplica (cero escritura del producto).</summary>
    SqlScript,

    /// <summary>Volcado completo a base nueva / archivos (post-MVP; el contrato ya lo admite).</summary>
    Export
}

/// <summary>
/// Referencia al destino de escritura de un run. Tipo DISTINTO de <see cref="DataSourceRef"/> a
/// propósito: cruzar la conexión de la fuente con la del destino es un error de compilación
/// (misma defensa que ADR-006 entre fuente y metadata store). El adaptador resuelve credenciales
/// vía ISecretStore; ninguna cadena de conexión cruza este contrato.
/// </summary>
public sealed record MaskedTargetRef(Guid Id, DatabaseEngine Engine);

/// <summary>Clave posicional de una fila, en el orden de las columnas de localización. Serializable: ES el checkpoint.</summary>
public sealed record RowKey(IReadOnlyList<object?> Values);

/// <summary>Columna con regla dentro del plan de escritura, con el tipo que gobierna la vuelta del encoder.</summary>
public sealed record MaskedColumnPlan(string ColumnName, TypeDescriptor ColumnType);

/// <summary>Plan de escritura de una tabla: cómo localizar filas y qué columnas se sobrescriben.</summary>
public sealed record TableWritePlan(
    QualifiedTableName Table,
    /// <summary>Columnas de localización (PK o clave única elegida, §B), en orden.</summary>
    IReadOnlyList<string> KeyColumns,
    /// <summary>Columnas enmascaradas; el orden alinea <see cref="MaskedRow.Values"/>.</summary>
    IReadOnlyList<MaskedColumnPlan> MaskedColumns,
    long? EstimatedRows);

/// <summary>
/// Una fila ya enmascarada. <see cref="Key"/> lleva los valores ORIGINALES de las columnas de
/// localización (el destino todavía tiene los valores sin enmascarar: son el WHERE del UPDATE);
/// si la propia clave se enmascara, su valor enmascarado viaja en <see cref="Values"/>.
/// </summary>
public sealed record MaskedRow(
    RowKey Key,
    /// <summary>
    /// Valores tipados para la columna destino (salida de CanonicalValueEncoder.FromCanonical),
    /// alineados con TableWritePlan.MaskedColumns. NULL se preserva como NULL.
    /// </summary>
    IReadOnlyList<object?> Values);

public enum PreflightSeverity { Blocking, Warning }

public sealed record PreflightIssue(
    PreflightSeverity Severity,
    string Code,
    string Detail,
    QualifiedTableName? Table);

/// <summary>Verificaciones previas del destino. IsViable = ningún issue Blocking.</summary>
public sealed record SinkPreflightReport(bool IsViable, IReadOnlyList<PreflightIssue> Issues);

/// <summary>Contexto de apertura del sink: identidades fijadas al arrancar el run (pinning, §E).</summary>
public sealed record SinkRunContext(
    Guid RunId,
    DataSourceRef Source,
    MaskedTargetRef Target,
    /// <summary>Mapa dominio → key_version fijado al arrancar el run (§5.3 masking-engine).</summary>
    IReadOnlyDictionary<Guid, int> KeyVersionsByDomain,
    IReadOnlyDictionary<string, string> Options);

public sealed record TableWriteResult(long RowsWritten, string? Checksum);

public sealed record SinkCompletion(
    Guid RunId,
    IReadOnlyList<TableWriteResult> Tables,
    DateTimeOffset FinishedAt);

/// <summary>
/// Puerto de destino de datos enmascarados (§9 arquitectura). Una implementación por
/// MaskedSinkKind; el motor es agnóstico al modo. CONTRATO DE IDEMPOTENCIA (§E): WriteBatchAsync
/// puede invocarse dos veces con el mismo lote (caída entre commit y checkpoint) y el destino
/// converge — toda escritura es asignación absoluta derivada de la fuente, jamás función del
/// estado previo del destino. Ninguna implementación lee del destino para enmascarar.
/// </summary>
public interface IMaskedDataSink
{
    MaskedSinkKind Kind { get; }

    /// <summary>
    /// Verifica ANTES de procesar nada: destino ≠ fuente (fingerprint de instancia), permisos,
    /// FKs/triggers sobre tablas con reglas y su plan de neutralización, marker de runs previos
    /// (un destino nunca mezcla key_versions de un dominio), espacio. No escribe datos.
    /// </summary>
    Task<SinkPreflightReport> PreflightAsync(
        SinkRunContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Prepara una tabla (sección de script, statement preparado). No escribe datos.</summary>
    Task OpenTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Escribe un lote completo. UNIDAD DE COMMIT del destino: el lote entero queda o ninguna
    /// fila. El motor solo hace checkpoint DESPUÉS de que este método retorna (§E).
    /// </summary>
    Task WriteBatchAsync(
        TableWritePlan plan,
        IReadOnlyList<MaskedRow> rows,
        CancellationToken cancellationToken = default);

    /// <summary>Cierra la tabla y devuelve conteos efectivos.</summary>
    Task<TableWriteResult> CloseTableAsync(TableWritePlan plan, CancellationToken cancellationToken = default);

    /// <summary>Sello final del run: marker en destino, trailer de script, resumen.</summary>
    Task CompleteAsync(SinkCompletion completion, CancellationToken cancellationToken = default);
}

// ===================== B) Extracción (soporte de §B) =====================

/// <summary>
/// Lector streaming de tablas de la fuente (réplica, solo lectura, ADR-006). Paginación keyset:
/// cada lote se busca por índice (WHERE clave &gt; @after), nunca OFFSET. El lote es la unidad de
/// checkpoint, reintento y cancelación del pipeline (§B/§E).
/// </summary>
public interface ITableDataReader
{
    /// <summary>
    /// Lee el siguiente lote. <paramref name="after"/> es la última clave comprometida
    /// (null = principio). Devuelve filas en orden de clave, la última clave leída y si la tabla
    /// se agotó. En tablas sin clave elegible devuelve la pasada única (EndOfTable = true y
    /// after siempre null): su unidad de reanudación es la tabla entera.
    /// </summary>
    Task<TableBatch> ReadBatchAsync(
        TableReadPlan plan,
        RowKey? after,
        int maxRows,
        CancellationToken cancellationToken = default);
}

public sealed record TableReadPlan(
    QualifiedTableName Table,
    /// <summary>Clave de ordenación elegida (PK, o mejor índice único no nulo). Vacío = pasada única.</summary>
    IReadOnlyList<string> OrderingKeyColumns,
    /// <summary>Proyección: clave + columnas con regla. Nunca auto-generadas ni computadas (§C).</summary>
    IReadOnlyList<ColumnDef> SelectedColumns);

public sealed record TableBatch(
    /// <summary>Filas con valores alineados a SelectedColumns; los NULL llegan como null.</summary>
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    RowKey? LastKey,
    bool EndOfTable);

// ===================== F) Progreso (soporte de §F) =====================

public sealed record MaskingRunProgress(
    Guid RunId,
    QualifiedTableName? CurrentTable,
    int TablesDone,
    int TablesTotal,
    long RowsProcessed,
    long? RowsEstimatedTotal,
    double RowsPerSecond,
    long InvalidValues);
```

```csharp
namespace SchemaScout.Domain.Masking;

// ===================== D) Canonicalización =====================

public enum CanonicalizationFailure
{
    /// <summary>El valor crudo no se interpreta como el tipo declarado (fecha corrupta en VARCHAR).</summary>
    Unparseable,

    /// <summary>Se interpreta pero queda fuera del dominio declarado (valor no listado en un ENUM).</summary>
    OutOfDeclaredDomain
}

/// <summary>Resultado de canonicalizar. Sin excepciones en el hot path: el dato legacy sucio es el caso normal.</summary>
public readonly record struct CanonicalizationResult
{
    public bool Success { get; }
    public string? Canonical { get; }
    public CanonicalizationFailure? Failure { get; }

    public static CanonicalizationResult Ok(string canonical);
    public static CanonicalizationResult Fail(CanonicalizationFailure failure);
}

/// <summary>
/// Servicio de dominio PURO (§4.6 arquitectura): valor crudo ↔ representación canónica. Es la
/// mitad del contrato de determinismo (R2/R11) junto con los IMaskingProvider: mismo valor lógico
/// en representaciones heterogéneas → mismo canónico → misma máscara. Dos entradas, dos
/// responsabilidades: el TypeDescriptor de la columna gobierna el PARSEO (MONEY con símbolo,
/// fixed_scale, literal de ENUM, collation, unsigned) y las CanonicalizationRules persistidas del
/// dominio gobiernan la NORMALIZACIÓN semántica (trim, case folding, forma numérica). El encoder
/// APLICA reglas decididas al activar la política; no decide nada. NULL nunca entra aquí
/// (se preserva aguas arriba, §6.3).
/// </summary>
public sealed class CanonicalValueEncoder
{
    /// <summary>
    /// Valor crudo del driver → canónico listo para IMaskingProvider.Mask. Formas por familia:
    /// enteros/decimales sin separadores ni símbolo y sin ceros a la izquierda, respetando escala
    /// fija; texto con trim/case-fold según reglas; fechas 'yyyy-MM-dd'; booleanos '0'/'1'; ENUM
    /// por literal de miembro (no su índice); UUID forma 'd' minúscula; binario hex minúscula.
    /// </summary>
    public CanonicalizationResult ToCanonical(
        object rawValue,
        TypeDescriptor columnType,
        CanonicalizationRules rules);

    /// <summary>
    /// Canónico enmascarado → valor tipado asignable a la columna destino (cadena numérica →
    /// entero, ISO → DateOnly, literal de ENUM, redondeo a fixed_scale). Por construcción no
    /// falla: el OutputDomain se derivó de las facetas de la propia columna y Supports() lo validó
    /// al activar la política.
    /// CONSECUENCIA DOCUMENTADA (§D): la vuelta escribe la FORMA CANÓNICA, no la representación
    /// original ('0042' enmascara y vuelve como '7301'): se preserva la igualdad, no el formato
    /// incidental del origen (R2).
    /// </summary>
    /// <exception cref="FormatNotMaskableException">
    /// Defensa de invariante; no debe ocurrir en un run cuya política pasó Supports() y dry-run.
    /// </exception>
    public object FromCanonical(string maskedCanonical, TypeDescriptor columnType);
}
```

## Alternativas descartadas

- **Export como modo primario del MVP:** el DDL por motor (tablas, índices, constraints, y todo lo
  que no viaja: sprocs, triggers, vistas, permisos) es un proyecto entero; DirectUpdate lo obtiene
  gratis del restore del cliente.
- **Orden topológico de tablas para no tocar constraints:** con constraints inmediatas no existe
  orden de UPDATE correcto (padre primero rompe hijos, hijos primero rompe padres); la
  neutralización con rehabilitación validada es la única vía general y además deja prueba empírica.
- **Mega-transacción única en destino** (máxima atomicidad): transaction log y bloqueos de horas;
  inaceptable en una base que el cliente pueda estar usando para otra cosa.
- **Reanudación por conteo de filas / OFFSET:** coste cuadrático y frágil ante escrituras
  concurrentes; el checkpoint por clave es O(1) y exacto.
- **Leer del destino para "detectar lo ya enmascarado":** acoplaría la corrección al estado mutable
  del destino y rompería la regla de que la fuente es la única entrada; la idempotencia estructural
  lo hace innecesario.
- **Cursores de servidor para la extracción:** semántica divergente por motor (MySQL sin cursores
  portables), estado de horas rehén de reconexiones, incompatible con reintento por lote (§B).

## Consecuencias

- **DDL nuevo:** `masking_run_table` en el metadata store (migración pendiente) y
  `schemascout_run_marker` en cada base destino. `masking_run` gana el mapa `key_versions` por
  dominio (ya previsto en masking-engine §8.4).
- **Código nuevo:** `SchemaScout.Domain/Masking/Execution/` (engine, plan resuelto, puertos
  `ITableDataReader`, `IMaskedDataSink`, `IMaskingRunStore`), ensamblado
  `SchemaScout.Infrastructure.MaskingExecution` (readers/sinks por motor + generador de scripts),
  `MaskingRunWorker` y endpoints de run/resume/cancel en WebApi con su publisher SignalR.
- **Fricción deliberada en onboarding:** registrar y verificar el destino (credencial de escritura
  al destino + fingerprint + confirmación) es trabajo del cliente — el mismo argumento que ADR-006:
  es un feature vendible, no un bug.
- **Límites documentados para el cliente:** columnas polimórficas solo con dominio único compartido;
  tablas sin clave única reanudan a nivel tabla; la forma original de los valores (padding, casing)
  no se preserva (§D); la consistencia temporal entre lotes no está garantizada sin réplica en
  pausa (§B).
- **Tests de propiedad obligatorios** sobre `CanonicalValueEncoder` + proveedores
  (`mask(canon(a)) == mask(canon(b))`, R2) antes del primer run real.
- Documentación a actualizar al aceptarse: §9 y §11 (índice) de architecture.md.

## Implementación (2026-07-20)

Código: `src/SchemaScout.Domain/Masking/Execution/` (`MaskingRun`/`MaskingRunTableState` — agregados;
`MaskingRunPlanner`, `MaskingRuleResolver`, `ReferentialIntegrityPreflight`, `MaskingRunEngine`,
`MaskingRunSubmissionService`), puertos nuevos en `src/SchemaScout.Domain/Ports/`
(`IMaskedDataSink`, `ITableDataReader`, sus factories, `IKeyVaultFactory`, `IMaskedTargetRepository`,
`IMaskedTargetSecretStore`), agregado `MaskedTarget` en `Domain/MaskedTargets/`. Infraestructura:
`SchemaScout.Infrastructure.MaskingExecution` (dialectos MySQL/SQL Server/PostgreSQL,
`AdoTableDataReader`, `DirectUpdateMaskedDataSink`, `SqlScriptMaskedDataSink`, worker/cola/cancelación),
más `MaskedTargetRepository`/`MaskingRunStore`/`MaskingRunReadModel` en `Infrastructure.Persistence` y
endpoints/hub SignalR en `WebApi`. Migración `0004_MaskingExecution.sql`.

Dos ajustes descubiertos al implementar, respecto al contrato original de este documento:

1. **`SinkRunContext` ganó `Tables`/`ForeignKeys`.** La neutralización de FKs (mitigación #4 de §A)
   necesita ver TODO el run de una vez — ninguna secuencia de `OpenTableAsync` por tabla alcanza,
   que es justamente la razón por la que ningún orden topológico funciona con constraints
   inmediatas. `PreflightAsync` es ahora quien neutraliza (no solo diagnostica) usando ese alcance
   completo; `CompleteAsync` rehabilita.
2. **Límite de clave para métodos standalone, documentado en `MaskingRuleResolver`.** El modelo
   actual de `MaskingPolicy` solo provisiona una clave (`crypto_key`) para `IdentityDomain`
   (`PolicyRepository.InsertIdentityDomainAsync`); pero `BoundedPerturbation`, `DateShift` y
   `CompositeFormat` — que sí necesitan clave determinista — están excluidos de los métodos
   permitidos de `IdentityDomain` y solo pueden declararse standalone. Resultado: hoy no hay ruta
   para provisionar su clave. El preflight bloquea estas reglas explícitamente (`standalone_key_unavailable`)
   en vez de improvisar plumbing criptográfico dentro del motor de ejecución. `Redact`/`Passthrough`
   no se ven afectados (no tocan la clave); `DeterministicToken` funciona vía `IdentityDomain`. Cerrar
   esta brecha es una decisión de diseño aparte sobre `MaskingPolicy`, no de este ADR.

Alcance no cubierto en esta pasada, señalado en el propio código: neutralización de **triggers**
declarados por el cliente (solo FKs se neutralizan automáticamente — mismo espíritu que aplazar
Export); modo `Export`; verificación explícita de que el destino no tiene un run "a medias" (solo se
detecta incompatibilidad de `key_version` entre runs ya completados, vía el marker).
