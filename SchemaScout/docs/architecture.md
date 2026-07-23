# SchemaScout — Documento de Arquitectura

**Versión 2** (2026-07-18). Incorpora las correcciones de la revisión escéptica del diseño v1.
Este documento, junto con `docs/adr/*.md` y `db/metadata-store.sql`, es el input de todas las fases siguientes.

---

## 1. Visión

SchemaScout es una herramienta self-hosted de ingeniería inversa y enmascaramiento de datos
para bases de datos legacy (MySQL, SQL Server, PostgreSQL). Capacidades:

1. Introspección de esquemas normalizada a un modelo interno único.
2. Inferencia heurística de relaciones no declaradas como FK (similitud de nombres +
   superposición estadística de valores).
3. Enmascaramiento con Format-Preserving Encryption que preserva integridad referencial.
4. Visualización del grafo de relaciones para validación humana.

Restricciones duras: .NET 8, arquitectura hexagonal con WebApi, PostgreSQL como metadata
store propio, **solo lectura contra la base del cliente** (idealmente réplica), cero
dependencias de servicios externos en runtime.

## 2. Decisiones transversales

1. **Los snapshots son inmutables.** Un `SchemaSnapshot` es una fotografía; comparar esquemas
   entre fechas es comparar dos fotografías ([ADR-001](adr/ADR-001-snapshots-copia-completa.md)).
2. **La integridad referencial del masking se garantiza por dominio de identidad**, no por
   columna: mismas clave, formato y tweak para todas las columnas del dominio
   ([ADR-002](adr/ADR-002-determinismo-por-dominio-de-identidad.md)).
3. **SchemaScout nunca escribe en la base del cliente.** El masking ocurre sobre datos en
   tránsito hacia un destino propiedad del usuario ([ADR-006](adr/ADR-006-solo-lectura-tres-capas.md)).
4. **La identidad lógica de los objetos es por nombre, con un ledger de renombres** que
   reconstruye la continuidad cuando el cliente renombra tablas o columnas
   ([ADR-011](adr/ADR-011-ledger-de-renombres.md)). *(nuevo en v2)*
5. **CQRS-lite:** los agregados existen solo para proteger invariantes en escritura; toda
   lectura va por read models directos sobre el metadata store
   ([ADR-010](adr/ADR-010-cqrs-lite.md)). *(nuevo en v2)*

## 3. Resultado de la revisión v1 → v2

| # | Hallazgo | Corrección | Entregable afectado |
|---|----------|------------|---------------------|
| 1a | Rehidratar el agregado `SchemaSnapshot` (15.000 columnas) para cada consulta degrada todo caso de uso de lectura | CQRS-lite: agregados solo en escritura; lecturas por read models | ADR-010, §5 |
| 1b | Generación de candidatos de inferencia O(C²) = 225M pares con 15.000 columnas | Blocking por claves (tipo normalizado + tokens de nombre) + topes duros por columna en `InferenceOptions` | ADR-007, §6.2 |
| 2a | Un renombre de tabla aparece como drop+add en el diff; pierde continuidad histórica | `object_hash` canónico excluye el nombre propio del objeto; detección de renombres por hash + id nativo del motor | ADR-001, ADR-011, DDL |
| 2b | Renombres huérfanan silenciosamente reglas de masking e hipótesis (vinculadas por nombre) | Ledger `object_rename` con confirmación humana; migración auditada de reglas de política al confirmar | ADR-011, DDL |
| 3a | FPE sobre un `ENUM` de MySQL produce valores fuera del conjunto → el INSERT en el destino falla | Facetas de tipo (`type_facets`) capturan los miembros del enum; nuevo método `DomainPermutation` (permutación con clave sobre dominios finitos) | ADR-003, ADR-005, DDL, §8 |
| 3b | `MONEY`, arrays de PG, `unsigned` de MySQL se aplanaban con pérdida | `type_facets jsonb` por columna (tipo de elemento de array, unsigned, precisión monetaria); arrays excluidos de inferencia en v1 y enmascarados por elemento | ADR-005, §8 |
| 3c | Collations case-insensitive: `'ABC'` y `'abc'` hacen join en SQL Server pero sus máscaras diferían | La collation se captura por columna en el snapshot y **dirige** al `CanonicalValueEncoder` (no es configuración manual) | ADR-002, DDL, §8 |
| 4a | `DataSourceConnection` en las firmas de los puertos filtra plumbing de conexión al dominio | Los puertos reciben `DataSourceRef` (id + engine); el adaptador resuelve credenciales vía `ISecretStore` internamente | §6.1 |
| 4b | `EngineProbeResult` hablaba de `TABLESAMPLE` (vocabulario de infraestructura) | `EngineCapabilities` en vocabulario de dominio (`CanSampleWithoutFullScan`, `ExposesCatalogCardinality`, `ExposesStableObjectIds`) | §6.1 |
| 4c | `IColumnSampler` viajaba como parámetro por la firma del motor de inferencia | `IColumnSamplerFactory` inyectada en la implementación; la firma del puerto queda limpia | §6.2 |
| 4d | `MaskingContext` transportaba material de clave descifrado por un contrato de dominio | `KeyHandle` opaco emitido por `IKeyVault`; solo el adaptador de infraestructura resuelve handle → bytes | §6.3, ADR-008 |
| 4e | `column_signature.hmac_key_id` era una referencia colgante en el DDL | Tabla unificada `crypto_key` con `purpose` (`masking` \| `signature`) y FK real | DDL, ADR-008 |
| 5 | La decisión más cara de revertir: el **contrato de determinismo** (canonicalización + tweak + algoritmo) | `scheme_version` y reglas de canonicalización **declarativas y persistidas** por dominio de identidad; todo run registra con qué esquema se generó | ADR-002, DDL |

Veredicto sobre la escala (pregunta 1): con las correcciones 1a y 1b, el modelo soporta
800 tablas / 15.000 columnas con holgura. Números: un snapshot completo en memoria son
~8–15 MB (solo se materializa durante la captura); 15.000 filas de columna por snapshot ×
365 snapshots/año ≈ 5,5M filas/año en `snapshot_column`, trivial para PostgreSQL con los
índices definidos. El grafo nunca se sirve completo (riesgo R9).

## 4. Modelo de dominio

Regla para trazar límites de agregado: *un agregado existe para proteger una invariante que
requiere transaccionalidad; todo lo que no comparte invariante ni ciclo de vida queda fuera
y se referencia por ID.*

### 4.1 Agregado `DataSource`

- **Root:** `DataSource` (entidad). **VOs:** `ConnectionDescriptor` (host, puerto, base,
  `SecretReference` — nunca la credencial), `EngineType`.
- **Invariante:** solo pasa a `Verified` si `ProbeAsync` confirmó sesión de solo lectura.
  Nada se captura contra un DataSource no verificado.
- **Límite:** ciclo de vida (registrar, verificar, rotar, retirar) independiente de los
  snapshots, que lo referencian por `DataSourceId`.

### 4.2 Agregado `SchemaSnapshot` (inmutable)

- **Root:** `SchemaSnapshot`. **Composición (VOs, por inmutabilidad):** `TableDef`,
  `ColumnDef`, `DeclaredForeignKey`, `IndexDef`.
- **VOs de identidad:** `QualifiedTableName`, `ColumnRef` (schema + tabla + columna),
  `DataTypeInfo` = tipo normalizado + **tipo nativo crudo** + **facetas** (`TypeFacets`:
  miembros de enum, tipo de elemento de array, unsigned, collation efectiva).
- **Invariante:** consistencia interna de la fotografía (toda FK declarada referencia
  columnas existentes; ordinales contiguos). Se valida una vez, en construcción.
- **Límite:** miles de tablas en un agregado sería antipatrón, pero la inmutabilidad lo
  disuelve: se construye completo o no se construye; sin concurrencia de escritura.
  **v2:** el agregado solo se materializa en memoria durante la captura y la inferencia;
  ningún caso de uso de lectura lo rehidrata (ADR-010). El diff es un servicio de dominio
  (`SchemaDiffService`) sobre identidades lógicas + hashes, consciente de renombres (§7).

### 4.3 Agregado `InferenceRun`

- **Root:** `InferenceRun`. **Entidades hijas:** `RelationshipHypothesis` (identidad y ciclo
  de estados propios). **VOs:** `EvidenceSet` (`NameSimilarityEvidence`,
  `ValueOverlapEvidence` — Jaccard + containment—, `TypeCompatibilityEvidence`,
  `CardinalityEvidence`), `ConfidenceScore`.
- **Invariantes:** transiciones `Proposed → Confirmed | Rejected` (sin retorno);
  `ConfidenceScore` siempre función determinista del `EvidenceSet` y los pesos del run.
- **Límite:** las hipótesis viven un ciclo (propuesta → revisión humana) desacoplado del
  snapshot, ya inmutable. Referencian columnas por `ColumnRef` (identidad lógica), no por
  referencia de objeto: los snapshots se pueden archivar sin romper hipótesis.

### 4.4 Agregado `MaskingPolicy`

- **Root:** `MaskingPolicy` (versionada). **Entidades hijas:** `IdentityDomain`,
  `MaskingRule`. **VOs:** `ColumnSelector`, `MaskingMethod` (`FpeNumeric` |
  `FpeAlphanumeric` | `DomainPermutation` | `DeterministicToken` | `Redact` |
  `Passthrough`), `ValueDomainDescriptor`, `KeyReference`, `CanonicalizationRules`.
- **Invariante central del sistema:** todas las columnas de un `IdentityDomain` comparten
  método, formato, `KeyReference`, `scheme_version` y reglas de canonicalización. Esta
  invariante ES la garantía de integridad referencial; cambiarla debe ser atómico sobre
  todas las reglas del dominio → por eso las reglas viven bajo el mismo root.
- **Límite:** la política evoluciona con independencia de los snapshots; se vincula por
  identidad lógica y el ledger de renombres la mantiene apuntando al objeto correcto (§7).
  `PolicyCoverageService` cruza política × snapshot y reporta columnas sin regla.

### 4.5 Agregado menor `MaskingRun`

Registro append-only de cada ejecución: política (y versión), snapshot, destino, filas,
errores, `scheme_version` efectivo. Es log de auditoría, no objeto de negocio mutable.

### 4.6 Servicios de dominio

- `SchemaDiffService` — diff entre snapshots por identidad lógica + hash por objeto,
  con detección y propuesta de renombres (§7).
- `InferencePipeline` — implementa `IRelationshipInferenceEngine`.
- `CanonicalValueEncoder` — valor origen → representación canónica antes de enmascarar,
  dirigido por las facetas capturadas (collation, tipo) y las `CanonicalizationRules`
  persistidas del dominio de identidad.
- `PolicyCoverageService` — cobertura de política sobre un snapshot.

## 5. Modelo de lectura (CQRS-lite)

Los casos de uso de consulta (explorar un snapshot, listar hipótesis por score, servir el
grafo, calcular un diff, auditar runs) **no** rehidratan agregados: consultan el metadata
store mediante read models (Dapper/SQL directo) definidos en la capa de aplicación.
Los agregados se cargan únicamente en comandos que mutan estado protegido por invariantes
(confirmar hipótesis, editar política, registrar DataSource). Ver ADR-010.

El endpoint del grafo sirve **vecindarios** (subgrafo a k saltos de una tabla) y vistas
filtradas por score/estado; nunca el grafo completo por defecto (riesgo R9).

## 6. Puertos e interfaces núcleo

Puertos driving: casos de uso de la WebApi (`CaptureSnapshot`, `RunInference`,
`ReviewHypothesis`, `DefinePolicy`, `ExecuteMaskingRun`, `CompareSnapshots`,
`GetRelationshipGraph`, `IAnalysisJobSubmissionService`/`IFullAnalysisRunner` — §6.4).
Puertos driven: los tres de abajo más `IColumnSamplerFactory`,
`ISnapshotRepository`, `IPolicyRepository`, `IInferenceRepository`, `ISecretStore`,
`IKeyVault`, `IMaskedDataSink`, `IAnalysisJobRepository`, `IAnalysisJobQueue`,
`IAnalysisProgressPublisher`, `IAnalysisJobCancellationSignal`, `IFailureClassifier` (§6.4).

### 6.1 `ISchemaIntrospector`

Implementado en `src/SchemaScout.Infrastructure.Introspection` (Dapper sobre
INFORMATION_SCHEMA y los catálogos nativos, una clase por motor sobre `SchemaIntrospectorBase`).
La captura distingue **catálogos esenciales** (tablas, columnas: su fallo aborta) de
**catálogos de enriquecimiento** (índices, FKs, estimaciones de filas, comentarios: su fallo
degrada y se reporta en `SchemaSnapshot.Gaps`), según [ADR-012](adr/ADR-012-catalogos-esenciales-vs-enriquecimiento.md).

```csharp
namespace SchemaScout.Domain.Ports;

/// <summary>
/// Puerto de introspección de esquemas. Una implementación por motor (MySQL,
/// SQL Server, PostgreSQL). Todas las implementaciones DEBEN abrir la sesión en
/// modo de solo lectura y no ejecutar jamás una sentencia que no sea consulta
/// de metadatos o estadísticas (ADR-006). El adaptador resuelve credenciales a
/// partir del DataSourceRef vía ISecretStore; ninguna cadena de conexión ni
/// credencial cruza este contrato.
/// </summary>
public interface ISchemaIntrospector
{
    /// <summary>Motor que esta implementación sabe introspectar.</summary>
    DatabaseEngine Engine { get; }

    /// <summary>
    /// Verifica conectividad y garantías de solo lectura, y devuelve las
    /// capacidades del motor en vocabulario de dominio. No captura esquema.
    /// Prerrequisito para marcar el DataSource como Verified.
    /// </summary>
    /// <exception cref="ReadOnlyGuaranteeViolationException">
    /// La credencial tiene permisos de escritura o la sesión no pudo fijarse
    /// como de solo lectura.
    /// </exception>
    Task<EngineCapabilities> ProbeAsync(
        DataSourceRef dataSource,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Captura una fotografía completa e inmutable del esquema: tablas,
    /// columnas (tipo nativo, normalizado y facetas: miembros de enum, elemento
    /// de array, unsigned, collation), PKs, FKs declaradas, índices,
    /// estimaciones de cardinalidad e ids nativos estables del motor cuando
    /// existen (oid en PG, object_id en SQL Server). El snapshot devuelto es
    /// internamente consistente o el método lanza; nunca un snapshot parcial.
    /// </summary>
    Task<SchemaSnapshot> CaptureSnapshotAsync(
        DataSourceRef dataSource,
        IntrospectionOptions options,
        IProgress<IntrospectionProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Capacidades del motor expresadas en vocabulario de dominio (nunca en
/// términos de un motor concreto).
/// </summary>
public sealed record EngineCapabilities(
    string EngineVersionDescription,
    /// <summary>Puede muestrear filas sin escanear la tabla completa.</summary>
    bool CanSampleWithoutFullScan,
    /// <summary>Expone cardinalidad estimada desde el catálogo (sin COUNT DISTINCT).</summary>
    bool ExposesCatalogCardinality,
    /// <summary>Expone identificadores de objeto estables ante renombres.</summary>
    bool ExposesStableObjectIds,
    ReadOnlyGuaranteeLevel ReadOnlyGuarantee);
```

### 6.2 `IRelationshipInferenceEngine`

Diseño detallado del pipeline (scoring, muestreo, poda, umbrales, paralelización):
[inference-engine.md](inference-engine.md).

```csharp
/// <summary>
/// Motor de inferencia de relaciones no declaradas. Opera sobre un snapshot ya
/// capturado; el acceso muestreado a valores se resuelve internamente vía la
/// IColumnSamplerFactory inyectada en la implementación (el sampler no viaja
/// por este contrato). Produce hipótesis con evidencia desglosada; nunca
/// confirma relaciones: la confirmación es siempre humana (ADR-007).
/// </summary>
public interface IRelationshipInferenceEngine
{
    /// <summary>
    /// Ejecuta el pipeline completo:
    /// 1) generación de candidatos por blocking (tipo normalizado compatible +
    ///    tokens de nombre), acotada por los topes de options — nunca el
    ///    producto cartesiano de columnas;
    /// 2) poda por cardinalidad: solo columnas únicas o casi únicas son
    ///    candidatas a padre (datos ya presentes en el snapshot, coste cero);
    /// 3) estimación de superposición vía firmas MinHash sobre muestras
    ///    (Jaccard y, más determinante, containment del lado hijo);
    /// 4) score compuesto según los pesos de options.
    /// Devuelve el run con las hipótesis Proposed cuyo score supere el umbral.
    /// Respeta el SamplingBudget de options contra la fuente (ADR-009).
    /// </summary>
    Task<InferenceRun> InferAsync(
        SchemaSnapshot snapshot,
        InferenceOptions options,
        IProgress<InferenceProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-evalúa una hipótesis con una muestra mayor (cuando el revisor pide
    /// más evidencia). Devuelve una nueva hipótesis con evidencia actualizada;
    /// la original no se muta.
    /// </summary>
    Task<RelationshipHypothesis> ReevaluateAsync(
        RelationshipHypothesis hypothesis,
        SchemaSnapshot snapshot,
        SamplingBudget budget,
        CancellationToken cancellationToken = default);
}

/// <summary>Opciones del run. Los topes son obligatorios y con defaults seguros.</summary>
public sealed record InferenceOptions(
    EvidenceWeights Weights,
    double MinCompositeScore,
    SamplingBudget Budget,
    /// <summary>Máx. columnas padre candidatas evaluadas por columna hija (default 20).</summary>
    int MaxParentCandidatesPerColumn,
    /// <summary>Máx. hipótesis emitidas por columna hija (default 5).</summary>
    int MaxHypothesesPerChildColumn);
```

### 6.3 `IMaskingProvider`

Diseño detallado del subsistema (técnica por tipo de dato, construcción FF1,
dígitos verificadores, claves, riesgos residuales): [masking-engine.md](masking-engine.md).

```csharp
/// <summary>
/// Proveedor de enmascaramiento. Una implementación por método (FPE FF1,
/// permutación de dominio finito, tokenización HMAC, redacción...).
/// Contrato de determinismo: para la misma clave, el mismo tweak, el mismo
/// scheme_version y el mismo valor canónico, el resultado es SIEMPRE idéntico.
/// Combinado con la invariante de IdentityDomain, esto preserva la integridad
/// referencial (ADR-002).
/// </summary>
public interface IMaskingProvider
{
    /// <summary>Método que implementa este proveedor.</summary>
    MaskingMethod Method { get; }

    /// <summary>
    /// Indica si este proveedor puede enmascarar valores del dominio dado.
    /// FF1 exige radix^longitud >= 1_000_000; los dominios finitos pequeños
    /// (p. ej. miembros de un ENUM) corresponden a DomainPermutation; si nada
    /// aplica, el llamador degrada a tokenización determinista (ADR-003).
    /// La validación ocurre al activar la política, no en mitad de un run.
    /// </summary>
    bool Supports(ValueDomainDescriptor domain);

    /// <summary>
    /// Enmascara un valor en su representación canónica (producida por
    /// CanonicalValueEncoder según las reglas persistidas del dominio de
    /// identidad; NULL nunca llega aquí — se preserva aguas arriba).
    /// Pura y thread-safe: se invoca desde múltiples hilos.
    /// </summary>
    /// <param name="canonicalValue">Valor canónico (nunca null ni vacío).</param>
    /// <param name="context">
    /// KeyHandle OPACO (el material de clave nunca cruza este contrato; solo el
    /// adaptador de infraestructura lo resuelve contra IKeyVault), tweak del
    /// dominio de identidad, descriptor del dominio de valores de salida y
    /// scheme_version.
    /// </param>
    /// <returns>Valor enmascarado perteneciente al dominio de salida.</returns>
    /// <exception cref="FormatNotMaskableException">
    /// El valor no pertenece al dominio declarado (p. ej. carácter fuera del
    /// alfabeto configurado).
    /// </exception>
    string Mask(string canonicalValue, in MaskingContext context);

    /// <summary>
    /// Capacidades del proveedor (alfabetos, tamaño mínimo de dominio, soporte
    /// de tweaks) para validar políticas en tiempo de diseño.
    /// </summary>
    MaskingCapabilities DescribeCapabilities();
}

/// <summary>Contexto de enmascarado. No contiene material criptográfico.</summary>
public readonly record struct MaskingContext(
    KeyHandle Key,
    ReadOnlyMemory<byte> Tweak,
    ValueDomainDescriptor OutputDomain,
    int SchemeVersion);
```

### 6.4 Orquestación de análisis completo

`CaptureSnapshot` + `RunInference` encadenados como un job de fondo de larga
duración (~20 min): cola en proceso (`System.Threading.Channels`), estado en
PostgreSQL que sobrevive reinicios, progreso en tiempo real por SignalR,
cancelación real hasta el driver ADO.NET, y reintentos con backoff exponencial
condicionados a que el fallo se clasifique como transitorio (nunca a
permisos). Diseño completo, alternativas descartadas y consecuencias:
[ADR-013](adr/ADR-013-orquestacion-analisis-completo.md). Implementación:
`src/SchemaScout.Domain/Orchestration` (agregado `AnalysisJob`, orquestador,
puertos), `src/SchemaScout.Infrastructure.Orchestration` (cola, registro de
cancelación, clasificador consciente de cada driver, `BackgroundService`),
`src/SchemaScout.WebApi` (host: hub SignalR, endpoints REST mínimos).

## 7. Versionado de snapshots, diff y renombres

Estrategia: **copia completa por snapshot + hash por objeto** (ADR-001). Regla v2 crítica:
el `object_hash` se calcula sobre la **definición canónica sin el nombre propio del objeto**
(estructura de columnas, tipos, facetas, PK — para tablas; tipo, facetas, nullability,
default — para columnas). Así, un objeto renombrado pero estructuralmente idéntico conserva
su hash y es detectable.

Detección de renombres (`SchemaDiffService`, ADR-011), en orden de confianza:

1. **Id nativo estable** (`native_object_id`): `oid`/`attnum` en PostgreSQL, `object_id`/
   `column_id` en SQL Server. Si dos snapshots comparten id nativo con nombre distinto,
   es un renombre detectado con certeza. MySQL no expone ids estables portables → cae al 2.
2. **Match por hash:** una tabla desaparecida y una aparecida con el mismo `object_hash`
   (y, como desempate, mismo conjunto de columnas) se proponen como renombre.
3. **Manual:** el revisor declara el renombre en la UI.

Todo renombre (detectado o manual) se registra en el ledger `object_rename` con estado
`proposed` y requiere **confirmación humana** (coherente con ADR-007: el coste de un falso
positivo es alto). Al confirmarse:

- El diff lo reporta como `renamed`, no como drop+add.
- Las `MaskingRule` e hipótesis que apuntaban al nombre viejo se **migran de forma
  auditada** al nombre nuevo (comando sobre el agregado `MaskingPolicy`).
- `PolicyCoverageService` deja de reportar la columna vieja como huérfana.

Diff de tablas entre dos fechas (las confirmadas en el ledger se excluyen de added/removed):

```sql
WITH renames AS (
    SELECT old_schema, old_table, new_schema, new_table
    FROM object_rename
    WHERE data_source_id = :ds AND object_kind = 'table' AND status = 'confirmed'
)
SELECT COALESCE(a.schema_name, b.schema_name) AS schema_name,
       COALESCE(a.table_name,  b.table_name)  AS table_name,
       CASE WHEN a.id IS NULL THEN 'added'
            WHEN b.id IS NULL THEN 'removed'
            ELSE 'altered' END AS change
FROM      snapshot_table a
FULL JOIN snapshot_table b
       ON b.snapshot_id = :snapshot_new
      AND (   (a.schema_name = b.schema_name AND a.table_name = b.table_name)
           OR EXISTS (SELECT 1 FROM renames r
                      WHERE r.old_schema = a.schema_name AND r.old_table = a.table_name
                        AND r.new_schema = b.schema_name AND r.new_table = b.table_name))
WHERE (a.snapshot_id = :snapshot_old OR a.id IS NULL)
  AND (a.id IS NULL OR b.id IS NULL OR a.object_hash <> b.object_hash);
```

Para tablas `altered` se baja a nivel de columna con la misma técnica sobre
`snapshot_column.object_hash`.

**Decisión consciente (ver ADR-011):** se evaluó introducir ids de linaje de primera clase
(un `lineage_id` estable por columna a través de snapshots) y se **difirió**: el ledger de
renombres reconstruye el linaje bajo demanda con mucho menos coste estructural, y deja una
ruta de migración clara si el volumen de renombres lo justifica.

## 8. Tipos que no mapean limpio entre motores

Cada columna captura tres niveles: `normalized_type` (enum interno), `native_type` (crudo)
y `type_facets` (jsonb estructurado), más la **política de mapeo** aplicada
(`mapping_policy` + `mapping_note`): `Exact`, `LossyDocumented`,
`RequiresExplicitMaskingRule` o `Unsupported`. La política es total — un tipo desconocido
sale como `Unsupported` con motivo, nunca como excepción ni como passthrough silencioso.
Implementación: `src/SchemaScout.Domain/TypeSystem` (modelo canónico y puerto `ITypeMapper`)
y `src/SchemaScout.Infrastructure.TypeMapping` (una tabla de mapeo explícita por dialecto).
Casos resueltos:

| Tipo | Problema | Resolución |
|------|----------|------------|
| `ENUM` / `SET` (MySQL) | FPE sobre texto produce valores fuera del conjunto → el INSERT en destino falla | Facetas capturan los miembros (`{"enum_members":["a","b","c"]}`); masking por `DomainPermutation` (permutación con clave del conjunto finito); para inferencia son columnas de baja cardinalidad, útiles como evidencia negativa |
| `MONEY`/`SMALLMONEY` (SQL Server) | Semántica de redondeo fija (4 decimales); acepta símbolos en entrada | Normaliza a `Decimal` con faceta `{"fixed_scale":4,"money":true}`; el `CanonicalValueEncoder` emite decimal canónico sin símbolo |
| Arrays (PostgreSQL) | Ni FPE ni Jaccard aplican al valor compuesto | Faceta `{"array_of":"integer"}`; masking **por elemento** con el mismo dominio de identidad; **excluidos de la inferencia en v1** (documentado; un array de FKs es caso real pero raro — evidencia se pierde, no se corrompe) |
| `unsigned` (MySQL) | Se perdía al normalizar a `Integer` | Faceta `{"unsigned":true}`; el rango del dominio FPE numérico la respeta |
| Collation por columna | `'ABC'` = `'abc'` en collations CI: el join sobrevive en origen pero las máscaras diferían → integridad rota | La collation efectiva se captura por columna; si un `IdentityDomain` incluye alguna columna CI, el `CanonicalValueEncoder` aplica case folding a todo el dominio (derivado de datos capturados, no de configuración manual) |
| `citext`, `sql_variant`, tipos exóticos | Sin equivalente normalizado | `normalized_type = 'other'` + `native_type` como vía de escape; el masking exige regla explícita (`DeterministicToken` o `Redact`); nunca `Passthrough` silencioso |

## 9. Modelo de ejecución del masking

Extract (réplica, solo lectura, streaming) → canonicalizar (`CanonicalValueEncoder`) →
enmascarar (`IMaskingProvider` según regla/dominio) → escribir en `IMaskedDataSink`
(dump SQL, CSV, base destino del usuario). SchemaScout jamás ejecuta DML contra la fuente.
Antes de procesar volumen, el run ejecuta un **dry-run** barato: valida una muestra de cada
columna contra su dominio declarado (riesgo R3). NULL se preserva como NULL sin pasar por
el proveedor. El pipeline de ejecución completo (modos de destino y su default, extracción
por lotes keyset, garantías de integridad referencial, canonicalización, checkpointing y
reanudación, límites de concurrencia y progreso) está decidido en
[ADR-014](adr/ADR-014-pipeline-ejecucion-enmascaramiento.md). Implementación:
`src/SchemaScout.Domain/Masking/Execution` (agregados `MaskingRun`/`MaskingRunTableState`,
`MaskingRunEngine`, `MaskingRunPlanner`, `ReferentialIntegrityPreflight`),
`src/SchemaScout.Infrastructure.MaskingExecution` (dialectos por motor, sinks DirectUpdate/SqlScript,
worker), `src/SchemaScout.Infrastructure.Persistence` (`MaskedTargetRepository`, `MaskingRunStore`),
`src/SchemaScout.WebApi` (endpoints de `masked-targets`/`masking-runs`, hub SignalR). Ver la sección
"Implementación" del propio ADR-014 para los dos ajustes de contrato descubiertos al construirlo.

## 10. Mapa de riesgos

Ordenados por probabilidad × impacto; cada uno con la decisión que lo mitiga.

- **R1 — Falsos positivos de inferencia contaminan el masking.** Una hipótesis errónea
  confirmada fusiona dos dominios de identidad. *Mitigación:* confirmación humana
  obligatoria (ADR-007); `containment` del lado hijo como señal dominante sobre Jaccard;
  la política avisa si un dominio mezcla tipos/facetas incompatibles.
- **R2 — Determinismo roto por representaciones heterogéneas** (`INT` vs `VARCHAR` con
  ceros a la izquierda; collations CI). *Mitigación:* `CanonicalValueEncoder` obligatorio,
  dirigido por facetas capturadas; reglas de canonicalización persistidas y versionadas por
  dominio (ADR-002); tests de propiedad `mask(canon(a)) == mask(canon(b))`.
- **R3 — Valores que no caben en el formato FPE** descubiertos en mitad de un run.
  *Mitigación:* validación de política contra estadísticas del snapshot al activarla;
  degradación explícita (`DomainPermutation` → `DeterministicToken`); dry-run por columna
  antes de procesar volumen.
- **R4 — Sobrecarga de la réplica del cliente.** *Mitigación:* `SamplingBudget` duro
  (ADR-009); estrategia de muestreo por motor; cardinalidad desde catálogos, no
  `COUNT(DISTINCT)`.
- **R5 — Escritura accidental en la fuente.** *Mitigación:* tres capas de ADR-006; las
  capas de fuente y de metadata store no comparten tipos — cruzar conexiones es error de
  compilación.
- **R6 — Pérdida/corrupción de la master key.** *Mitigación:* key-check-values por clave
  (ADR-008); verificación del backup como paso obligatorio del onboarding.
- **R7 — Explosión combinatoria de candidatos.** *Mitigación:* blocking + topes duros en
  `InferenceOptions` (ADR-007); poda por cardinalidad con datos del snapshot (coste cero);
  MinHash hace las comparaciones en memoria, no contra la fuente (ADR-004).
- **R8 — Evolución del modelo normalizado invalida snapshots históricos.** *Mitigación:*
  `model_version` por snapshot; `native_type` + `type_facets` permiten re-derivar la
  normalización sin acceso a la fuente; `SchemaDiffService` rechaza comparar versiones de
  modelo distintas sin re-derivación (ADR-005).
- **R9 — Grafo inusable en esquemas grandes.** *Mitigación:* la API sirve vecindarios y
  vistas filtradas; nunca el grafo completo por defecto.
- **R10 — Renombres del cliente rompen continuidad histórica y huérfanan políticas.**
  *(nuevo en v2)* *Mitigación:* hash canónico sin nombre + ids nativos + ledger
  `object_rename` con confirmación humana y migración auditada de reglas (ADR-011).
- **R11 — Deriva del contrato de determinismo.** Cambiar canonicalización o algoritmo
  invalida silenciosamente la consistencia con datasets ya generados. *Mitigación:*
  `scheme_version` persistido por dominio y registrado en cada `MaskingRun`; cualquier
  cambio de esquema es explícito y por versión, nunca implícito en el código (ADR-002).

## 11. Índice de ADRs

| ADR | Título |
|-----|--------|
| [ADR-001](adr/ADR-001-snapshots-copia-completa.md) | Snapshots por copia completa con hash canónico por objeto |
| [ADR-002](adr/ADR-002-determinismo-por-dominio-de-identidad.md) | Determinismo por dominio de identidad, con esquema versionado |
| [ADR-003](adr/ADR-003-ff1-inhouse-y-degradaciones.md) | FF1 in-house, permutación de dominios finitos y fallback HMAC |
| [ADR-004](adr/ADR-004-minhash-sin-valores-crudos.md) | Firmas MinHash en vez de persistir valores muestreados |
| [ADR-005](adr/ADR-005-modelo-normalizado-con-facetas.md) | Modelo normalizado con tipo nativo y facetas como vía de escape |
| [ADR-006](adr/ADR-006-solo-lectura-tres-capas.md) | Solo lectura garantizado en tres capas |
| [ADR-007](adr/ADR-007-pipeline-evidencias-confirmacion-humana.md) | Pipeline de evidencias con blocking y confirmación humana |
| [ADR-008](adr/ADR-008-claves-locales.md) | Gestión de claves local con master key externa al metadata store |
| [ADR-009](adr/ADR-009-presupuesto-de-muestreo.md) | Presupuesto de lectura explícito para el muestreo |
| [ADR-010](adr/ADR-010-cqrs-lite.md) | CQRS-lite: agregados solo en escritura, read models en lectura |
| [ADR-011](adr/ADR-011-ledger-de-renombres.md) | Ledger de renombres con confirmación humana (linaje diferido) |
| [ADR-012](adr/ADR-012-catalogos-esenciales-vs-enriquecimiento.md) | Catálogos esenciales frente a catálogos de enriquecimiento |
| [ADR-013](adr/ADR-013-orquestacion-analisis-completo.md) | Orquestación de análisis completo de larga duración |
| [ADR-014](adr/ADR-014-pipeline-ejecucion-enmascaramiento.md) | Pipeline de ejecución de enmascaramiento (destino, extracción, integridad, reanudación) |
