# SchemaScout — Guía del cliente (instalación self-hosted)

**Versión 1** (2026-07-21). Dirigida al equipo que despliega y opera SchemaScout contra sus
propias bases de datos legacy. Complementa [architecture.md](architecture.md) (diseño interno)
y [masking-engine.md](masking-engine.md) (diseño detallado del enmascaramiento); esta guía es
la puerta de entrada operativa.

---

## 1. Qué es y qué NO es SchemaScout

SchemaScout se instala **dentro de la infraestructura del cliente**. No hay SaaS, no hay
servicio en la nube de terceros, no hay llamadas salientes a servicios externos en tiempo de
ejecución. Todo el procesamiento —introspección de esquema, inferencia de relaciones,
enmascaramiento— ocurre en el proceso que ustedes despliegan, contra bases de datos que
ustedes controlan.

SchemaScout **nunca escribe en la base de datos fuente**. Es una restricción dura de diseño,
verificada en tres capas independientes (ADR-006, §2 abajo), no una promesa de configuración.

## 2. Requisitos previos

| Componente | Versión mínima | Notas |
|---|---|---|
| .NET 8 Runtime (ASP.NET Core) | 8.0 | Host de la API |
| PostgreSQL | 12+ | Metadata store propio de SchemaScout — **no** es la base que se analiza |
| Motor(es) a analizar | MySQL 5.7+/8.x, SQL Server 2016+, PostgreSQL 12+ | Uno o varios; ver §3 |

**Nota de plataforma:** el host `SchemaScout.WebApi` está fijado a `net8.0-windows` porque la
gestión de la master key de cifrado (`DpapiMasterKeyProvider`, ADR-008) usa DPAPI, exclusivo de
Windows. Un despliegue self-hosted de SchemaScout hoy requiere Windows Server (o Windows como
estación de trabajo) como sistema operativo del host de la API. Esto es una decisión de diseño
documentada, no una limitación temporal.

El PostgreSQL del metadata store es una base **separada y propia de SchemaScout** — no debe ser
la misma instancia que la base de datos legacy que se va a introspeccionar, salvo que estén en
esquemas/bases completamente aisladas.

## 3. Requisitos de permisos del usuario de solo lectura, por motor

SchemaScout aplica defensa en profundidad de solo-lectura en tres capas (ADR-006):

1. **En el registro:** al verificar la fuente, `ProbeAsync` consulta los privilegios reales de
   la credencial y **rechaza el registro si detecta cualquier permiso de escritura** — no lo
   acepta con una advertencia.
2. **En la sesión:** cada conexión de introspección fija modo de solo lectura a nivel de sesión
   o de cadena de conexión, según lo que soporte el motor.
3. **En el código:** la capa de acceso a la fuente solo ejecuta un catálogo interno cerrado de
   consultas parametrizadas; nunca hay ejecución de SQL arbitrario contra la fuente.

**Esto significa que crear el usuario de solo lectura con los permisos exactos de abajo no es
opcional ni "por si acaso": una credencial con permisos de más es rechazada activamente en el
paso de verificación.** Es fricción deliberada (ADR-006), no un defecto.

### 3.1 PostgreSQL

```sql
CREATE ROLE schemascout_reader WITH LOGIN PASSWORD '...';
GRANT CONNECT ON DATABASE nombre_de_su_base TO schemascout_reader;
GRANT USAGE ON SCHEMA public TO schemascout_reader;  -- y cada esquema adicional a introspeccionar
GRANT SELECT ON ALL TABLES IN SCHEMA public TO schemascout_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO schemascout_reader;
```

**Verificación aplicada por el probe:** SchemaScout consulta
`information_schema.table_privileges` buscando grants `INSERT`, `UPDATE`, `DELETE` o `TRUNCATE`
sobre `current_user` o `PUBLIC`, y `has_database_privilege(..., 'CREATE')` a nivel de base. Si
cualquiera de los dos existe, el registro se rechaza.

**Nota importante:** el `CREATE` sobre el esquema `public` **no** se comprueba, porque hasta
PostgreSQL 14 ese permiso está concedido a `PUBLIC` por defecto en toda instalación nueva —
comprobarlo generaría un falso positivo universal. Revisar esto manualmente si su instalación
es sensible a ese detalle.

**Capacidades que esto habilita:** muestreo con `TABLESAMPLE SYSTEM` (sin escaneo completo),
cardinalidad estimada desde catálogo (`pg_class.reltuples`, nunca `COUNT(*)`), e IDs de objeto
estables (`oid`/`attnum`) que sobreviven renombres.

### 3.2 SQL Server

```sql
CREATE LOGIN schemascout_reader WITH PASSWORD = '...';
USE nombre_de_su_base;
CREATE USER schemascout_reader FOR LOGIN schemascout_reader;
ALTER ROLE db_datareader ADD MEMBER schemascout_reader;
```

**Verificación aplicada por el probe:** SchemaScout comprueba `HAS_PERMS_BY_NAME` para
`INSERT`/`UPDATE`/`DELETE`/`ALTER` a nivel de base, y membresía en los roles `db_datawriter` y
`db_owner`. Cualquiera de estos rechaza el registro.

**Recomendado, opcional:** `db_datareader` por sí solo **no incluye** `VIEW DATABASE STATE`, el
permiso del que dependen las estimaciones de cardinalidad de filas
(`sys.dm_db_partition_stats`). Sin él, SchemaScout **no falla** — captura el resto del snapshot
con normalidad y reporta la ausencia de estimaciones de filas como un hueco documentado
(`CatalogGap`, ADR-012). Si quiere esas estimaciones, añada:

```sql
GRANT VIEW DATABASE STATE TO schemascout_reader;
```

**Ausencia de modo de sesión de solo lectura vía T-SQL:** a diferencia de PostgreSQL/MySQL, SQL
Server no tiene un equivalente de `SET TRANSACTION READ ONLY` aplicable desde la sesión. La
garantía equivalente en esta capa es `ApplicationIntent=ReadOnly` en la cadena de conexión
(gestionada internamente por SchemaScout), combinada con la verificación de privilegios del
probe. Si su topología tiene un *readable secondary* en un Always On Availability Group, apuntar
ahí es la opción más segura y además descarga la instancia primaria.

**Capacidades que esto habilita:** muestreo con `TABLESAMPLE`, IDs de objeto estables
(`object_id`/`column_id`).

### 3.3 MySQL

```sql
CREATE USER 'schemascout_reader'@'%' IDENTIFIED BY '...';
GRANT SELECT ON nombre_de_su_base.* TO 'schemascout_reader'@'%';
```

**Verificación aplicada por el probe:** SchemaScout ejecuta `SHOW GRANTS FOR CURRENT_USER()` y
rechaza el registro si algún grant incluye `ALL PRIVILEGES`, `INSERT`, `UPDATE`, `DELETE`,
`CREATE`, `DROP`, `ALTER`, `TRUNCATE`, `REPLACE` o `LOAD`.

**Limitaciones nativas de MySQL que afectan el análisis (no son un fallo de permisos, son del
motor):**
- MySQL no expone `TABLESAMPLE`: el muestreo usa rangos aleatorios sobre la clave primaria
  cuando existe. `ORDER BY RAND()` está explícitamente prohibido en el catálogo de consultas de
  SchemaScout por ser un table scan completo.
- `information_schema` de MySQL no expone un ID de objeto estable ante renombres de tabla o
  columna — a diferencia de PostgreSQL y SQL Server, el ledger de renombres (ADR-011) para
  MySQL depende exclusivamente de la comparación de hash estructural, no de un ID nativo.

**En MySQL, "esquema" y "base de datos" son el mismo concepto**, y la introspección se limita a
la base indicada en la cadena de conexión.

### 3.4 Resumen de fricción esperada

Si el registro de una fuente falla con `ReadOnlyGuaranteeViolationException`, el mensaje indica
exactamente qué grant sobra (p. ej. *"5 grants de escritura sobre tablas"* o *"Permiso
infractor: db_datawriter"*). Es el comportamiento esperado: revise el usuario creado contra la
tabla de arriba y quite el permiso señalado.

## 4. Instalación

### 4.1 Preparar el metadata store

```bash
dotnet run --project tools/SchemaScout.MigrationRunner -- "Host=localhost;Port=5432;Database=schemascout;Username=schemascout;Password=..."
```

O bien, exportando la variable de entorno en lugar de pasarla por argumento (recomendado si la
cadena de conexión contiene la contraseña y quiere evitar que quede en el historial de shell):

```bash
export SCHEMASCOUT_METADATA_CONNECTION="Host=localhost;Port=5432;Database=schemascout;Username=schemascout;Password=..."
dotnet run --project tools/SchemaScout.MigrationRunner
```

Esto crea la base si no existe y aplica el esquema completo (`db/metadata-store.sql`) de forma
idempotente — ejecutarlo de nuevo tras una actualización solo aplica los scripts nuevos.

### 4.2 Configurar el host de la API

Edite `src/SchemaScout.WebApi/appsettings.json` (o, preferible en producción, use variables de
entorno / `appsettings.Production.json` / un gestor de secretos — nunca commitee credenciales
reales al control de versiones):

```json
{
  "ConnectionStrings": {
    "MetadataStore": "Host=localhost;Port=5432;Database=schemascout;Username=schemascout;Password=CHANGEME"
  },
  "DataProtection": {
    "KeyRingPath": "./keys/dataprotection"
  },
  "Masking": {
    "MasterKeyPath": "./keys/master.key.protected"
  },
  "Jwt": {
    "Issuer": "SchemaScout",
    "Audience": "SchemaScout",
    "SigningKey": "CHANGEME-replace-with-a-random-secret-of-at-least-32-bytes",
    "AccessTokenLifetimeMinutes": 60
  }
}
```

| Clave | Propósito |
|---|---|
| `ConnectionStrings:MetadataStore` | Cadena de conexión al PostgreSQL propio de SchemaScout (§4.1). Obligatoria; el proceso no arranca sin ella. |
| `DataProtection:KeyRingPath` | Carpeta donde ASP.NET Data Protection guarda las claves con las que se cifran las credenciales de las fuentes registradas (`DataProtectionSecretStore`). Debe persistir entre reinicios y estar excluida de backups públicos/compartidos. |
| `Masking:MasterKeyPath` | Ruta del fichero de la master key de enmascaramiento, protegido con DPAPI (ADR-008). **Ver §4.4 — el backup verificado de este fichero es obligatorio.** |
| `Jwt:SigningKey` | Secreto de firma de los JWT de sesión. Mínimo 32 bytes aleatorios; cámbielo del valor de ejemplo antes de exponer el servicio. |
| `Jwt:AccessTokenLifetimeMinutes` | Vigencia del token de sesión. |

Genere el `SigningKey` con, por ejemplo:

```bash
openssl rand -base64 32
```

### 4.3 Arrancar el host

```bash
dotnet run --project src/SchemaScout.WebApi
```

Swagger UI queda disponible en la raíz del host para explorar todos los endpoints con sus
esquemas de request/response. Los dos hubs de progreso en tiempo real (SignalR) quedan montados
en `/hubs/analysis-progress` y `/hubs/masking-run-progress`.

### 4.4 Backup de la master key — paso obligatorio, no opcional

`Masking:MasterKeyPath` apunta al único material que permite descifrar las claves de dominio
usadas para enmascarar (ADR-008). **Perder este fichero sin backup no expone datos** (las
máscaras ya generadas siguen siendo seguras), **pero rompe para siempre la capacidad de generar
máscaras consistentes con las de runs anteriores.** No hay recuperación posible sin el backup.

Antes de dar por terminado el onboarding:

1. Copie `Masking:MasterKeyPath` a un almacenamiento de backup separado del servidor.
2. Verifique que el backup restaura correctamente (no basta con copiarlo: pruebe la
   restauración en un entorno de prueba).
3. Repita la verificación en cada rotación de la master key (§5.2 de masking-engine.md).

### 4.5 Bootstrap del primer usuario

No hay proveedor de identidad externo: autenticación propia con JWT, un solo tenant, tres roles
(`Admin`, `Analyst`, `ReadOnly`).

```
POST /api/auth/bootstrap
{ "username": "...", "password": "..." }
```

Este endpoint **solo funciona una vez**: si ya existe cualquier usuario, responde `409
Conflict`. El usuario creado aquí es `Admin`. Usuarios subsiguientes se crean autenticado, vía
`POST /api/users` (solo `Admin`).

Roles y qué habilitan:

| Rol | Puede |
|---|---|
| `ReadOnly` | Todas las lecturas (`GET`): fuentes, snapshots, grafo, hipótesis, políticas, runs |
| `Analyst` | Todo lo de `ReadOnly` + registrar/verificar fuentes, encolar análisis, confirmar/rechazar hipótesis, definir políticas de masking |
| `Admin` | Todo lo de `Analyst` + gestión de usuarios, rotación y retiro de credenciales de fuentes/destinos |

## 5. Guía de primer análisis

Flujo de extremo a extremo para el primer esquema legacy que se analiza.

### Paso 1 — Registrar la fuente

```
POST /api/data-sources
{
  "name": "ERP legacy producción",
  "engine": "PostgreSql",   // o "SqlServer" | "MySql"
  "host": "...",
  "port": 5432,
  "databaseName": "...",
  "username": "schemascout_reader",
  "password": "..."
}
```

La credencial se cifra en reposo (Data Protection) inmediatamente; nunca se persiste en claro
ni se registra en logs o en el log de auditoría. La fuente queda en estado `Registered` — nada
se ha leído todavía de ella.

### Paso 2 — Verificar

```
POST /api/data-sources/{id}/verify
```

Este es el paso donde se aplican los tres controles de solo-lectura del §2/§3. Si la credencial
tiene cualquier permiso de escritura, la llamada falla con el detalle de qué grant sobra
(§3.4) y la fuente permanece sin verificar. Si pasa, la respuesta incluye las capacidades
detectadas del motor (versión, si soporta muestreo sin escaneo completo, si expone cardinalidad
de catálogo, si expone IDs de objeto estables) y la fuente pasa a `Verified`. **Ninguna captura
procede contra una fuente no verificada.**

### Paso 3 — Encolar el análisis completo

```
POST /api/analysis-jobs
{ "dataSourceId": "..." }
```

Esto encola un job de fondo que encadena **captura de snapshot** + **inferencia de
relaciones** (ADR-013). En un esquema legacy grande puede tardar del orden de 20 minutos. El
job sobrevive un reinicio del proceso (se reencola desde el estado persistido en PostgreSQL) y
se puede cancelar de verdad en cualquier momento:

```
POST /api/analysis-jobs/{id}/cancel
```

**Progreso en tiempo real:** conéctese al hub SignalR en `/hubs/analysis-progress` (grupo por
`jobId`), o haga polling de:

```
GET /api/analysis-jobs/{id}
```

que devuelve `status`, `phase` (`Snapshot` | `Inference`), `progressPercent` (dentro de la fase
activa, no global) y, al terminar cada fase, `snapshotId` / `inferenceRunId`.

> **Estado actual de esta build: la fase de captura de snapshot es plenamente funcional; la
> fase de inferencia de relaciones todavía no tiene un muestreador de valores implementado
> contra la fuente del cliente.** El job completa la captura del esquema con normalidad y falla
> de forma explícita y clasificada (no se reintenta en vano) al entrar a la fase de inferencia;
> el motivo queda visible en `lastError`/`lastErrorKind` del job. Esto no afecta la introspección
> de esquema, la exploración de tablas/columnas ni la definición de políticas de masking — afecta
> únicamente la detección automática de relaciones no declaradas. Confirme con su proveedor si
> esta pieza ya está disponible en la versión que están desplegando.

### Paso 4 — Explorar el snapshot capturado

```
GET /api/data-sources/{dataSourceId}/snapshots
GET /api/snapshots/{id}                                    -- resumen + huecos de catálogo (ADR-012)
GET /api/snapshots/{id}/tables?schema=...&search=...
GET /api/snapshots/{id}/tables/{schema}/{table}/columns
```

Revise siempre `GET /api/snapshots/{id}` antes de sacar conclusiones del esquema: el campo de
huecos (`gaps`) le dice qué catálogos no pudo leer la credencial (por ejemplo, estimaciones de
filas en SQL Server sin `VIEW DATABASE STATE`, §3.2). Un snapshot con huecos es válido y
consistente (ADR-012) — pero no completo en riqueza.

### Paso 5 — Revisar el grafo y las hipótesis de relación (cuando la inferencia esté disponible)

```
GET /api/snapshots/{id}/schema-graph                        -- FKs declaradas + hipótesis inferidas
GET /api/inference-runs/{runId}/hypotheses?status=proposed
GET /api/relationships/{hypothesisId}/evidence               -- desglose de evidencia por señal
POST /api/inference-runs/{runId}/hypotheses/{hypothesisId}/confirm
POST /api/inference-runs/{runId}/hypotheses/{hypothesisId}/reject
```

**Ninguna hipótesis se confirma sola.** SchemaScout nunca trata una relación inferida como
verdadera hasta que un humano la confirma (ADR-007) — la transición es sin retorno, así que
revise la evidencia (similitud de nombre, superposición de valores, compatibilidad de tipo,
cardinalidad) antes de confirmar. Una hipótesis confirmada erróneamente fusiona dos dominios de
identidad de enmascaramiento (riesgo R1, §10 de architecture.md).

### Paso 6 — Siguiente paso: política de enmascaramiento

Con el esquema capturado (y, cuando esté disponible, las relaciones confirmadas), el siguiente
paso natural es definir una `MaskingPolicy` sobre el snapshot y ejecutar un `MaskingRun` contra
un destino propio. Esto es un flujo separado, fuera del alcance de esta guía de primer análisis
— antes de tocarlo, **lea completa la sección §6 de este documento**: describe exactamente qué
protege y qué no protege el enmascaramiento.

## 6. Límites y riesgos residuales del enmascaramiento

*Esta sección traduce directamente el análisis técnico de diseño del subsistema de
enmascaramiento (`docs/masking-engine.md`, §6 "Riesgos residuales"). Se incluye aquí de forma
íntegra porque es la parte de la documentación que un cliente debe leer antes de decidir qué
tan lejos puede llevar un entorno enmascarado — hacia UAT, hacia demos con terceros, hacia
analítica compartida. Ninguna técnica de enmascaramiento —de SchemaScout o de cualquier otro
producto— elimina estos límites. La diferencia está en decirlos con claridad.*

**Contexto normativo:** si sus datos están sujetos a la LFPDPPP u otro marco de protección de
datos personales equivalente, lea especialmente el §6.7.

### 6.1 El determinismo es la garantía y es la fuga

La propiedad que hace que los `JOIN` sigan funcionando en el entorno enmascarado —mismo valor
de entrada, misma máscara de salida, siempre— implica que el dataset enmascarado **preserva el
patrón completo de repeticiones** del original: qué valor aparece cuántas veces, junto a
cuáles, en qué tablas. Es, en efecto, cifrado determinista a granularidad de valor (el análogo
de un modo ECB). De aquí se derivan los riesgos de los apartados siguientes.

Además: **quien posea la clave de un dominio de identidad puede montar un ataque de
diccionario** — enmascarar todos los valores posibles o plausibles de un dominio enumerable
(todos los RFC válidos, todas las CLABE de un banco) y buscar coincidencias contra el destino.
Con dominios de entrada enumerables, poseer la clave equivale a poder revertir el
enmascaramiento. **La clave de un dominio es, por tanto, tan sensible como los datos
originales.** Trátela con ese nivel de control de acceso.

### 6.2 Ataques de frecuencia

Si la distribución del dato original es pública o estimable, la distribución de las máscaras la
delata — sin necesidad de la clave. El caso extremo es la **cardinalidad baja**: en un catálogo
de 32 estados, el estado más frecuente en un padrón nacional real seguirá siendo el más
frecuente tras la permutación (con clave de 256 bits y todo), y esa correlación de frecuencia
por sí sola revela buena parte de la permutación. Lo mismo aplica a códigos de banco
(concentrados en 4–5 entidades), dominios de correo (la clase más frecuente es Gmail) y valores
de `ENUM`.

**Regla honesta:** en dominios pequeños con distribución sesgada y pública, el enmascaramiento
garantiza que el valor de salida sea estructuralmente válido — no garantiza confidencialidad
del valor. Donde eso no sea aceptable, la alternativa disponible es redactar la columna
(`Redact`), al precio de perder esa columna como dato de prueba.

### 6.3 El formato preservado es, en sí mismo, información

Preservar el formato para que el software del cliente siga funcionando tiene un costo
inevitable: un RFC enmascarado sigue diciendo "aquí hay un RFC válido", y su longitud revela si
el titular es persona física o moral. Una CURP enmascarada preserva el sexo del titular
(passthrough documentado — el dominio de 2 valores no admite enmascaramiento significativo), el
siglo de nacimiento, y el hecho de que el titular existe y tiene una CURP válida. Una fecha
perturbada preserva la edad aproximada. **Preservar formato es preservar metadatos:** es el
trato que se acepta a cambio de que las validaciones del software del cliente no rompan contra
datos de prueba.

### 6.4 Inferencia por datos auxiliares y por composición

Quien conozca *parcialmente* el dato original de una persona puede anclarse a su fila
enmascarada: si un atacante (o un tester malintencionado con acceso al entorno de prueba) sabe
que la persona X es cliente y conoce rasgos aproximados suyos (fecha, sucursal, un monto
atípico), puede localizar su fila en el destino enmascarado. Y por el propio determinismo
(§6.1), **una identidad resuelta una vez queda resuelta en todas sus apariciones, en todas las
tablas del mismo dominio de identidad.**

La composición de varios cuasi-identificadores preservados a la vez (código postal permutado
dentro del mismo estado + fecha perturbada en una ventana de ±30 días + sexo passthrough) puede
seguir siendo única para individuos concretos, especialmente en poblaciones pequeñas.

**SchemaScout no garantiza k-anonimato ni privacidad diferencial.** No es ese tipo de
herramienta, y ningún producto de enmascaramiento por preservación de formato (FPE) lo es.
Cualquier proveedor que afirme lo contrario de un producto de esta categoría está vendiendo algo
que la técnica no puede dar.

### 6.5 La perturbación de montos no esconde valores atípicos

La perturbación de montos preserva la magnitud por diseño (así es útil para reportes y reglas
de negocio de prueba): un depósito de 500 millones seguirá apareciendo como un depósito de
aproximadamente 500 millones tras enmascarar. Si en la base hay un solo registro así, sigue
siendo identificable como "el depósito grande". Para valores extremos en poblaciones pequeñas,
la perturbación protege el valor exacto, no la identidad asociada al extremo. Cuando esto
importe, las alternativas son agrupar en rangos (*bucketing*), redactar la columna, o excluir
esa fila específica del destino.

### 6.6 Colisiones en nombres y apellidos

Los nombres y apellidos se sustituyen por diccionario, no por cifrado — es una decisión
deliberada (un nombre cifrado con preservación de formato produce texto ilegible que delata
inmediatamente qué está enmascarado). La consecuencia es que esta sustitución **no es
inyectiva**: existe una probabilidad no nula de que dos personas reales distintas reciban el
mismo nombre ficticio en el destino (del orden de 1 colisión por millón de identidades
distintas, con la composición por componentes usada internamente). Es tolerable para
visualización, demos y pruebas de UI; **no lo es si una columna de nombre actúa como clave de
unión (join) en su esquema** — para ese caso, la política debe usar tokenización determinista en
su lugar, y el sistema emite una advertencia dura si detecta que una columna así configurada
participa en una relación confirmada.

### 6.7 Qué es esto bajo la LFPDPPP (o marcos equivalentes) — y qué no es

Los datos enmascarados **con la clave de dominio todavía viva** son, técnicamente,
**pseudonimización**: la re-identificación sigue siendo posible para quien controle la clave, o
para quien combine los vectores de ataque de §6.1 a §6.4. El dataset enmascarado debe seguir
tratándose como datos personales — con menor exposición que el original, pero no con exposición
cero — mientras exista una capacidad razonable de reversión.

La destrucción deliberada de la clave de un dominio (disponible como acción explícita e
irreversible al cerrar un proyecto) y la reducción de los campos preservados mueven el dato
hacia la disociación real. Pero **la calificación jurídica concreta de un dataset dado —si
cuenta como disociado, pseudonimizado o personal bajo su marco normativo aplicable— corresponde
al responsable del tratamiento y a su asesoría legal, no a SchemaScout.**

**En una frase: SchemaScout reduce la superficie de exposición de sus entornos no productivos;
no exime del cumplimiento de la ley de protección de datos que le aplique.**

### 6.8 Qué queda completamente fuera del perímetro de protección

- **Columnas de texto libre con PII incrustada por usuarios** (un campo "observaciones" donde
  alguien escribió un correo o un RFC a mano) no se protegen por sí solas. SchemaScout reporta
  qué columnas no tienen regla de enmascaramiento asignada, y el default para tipos que no
  reconoce es exigir una regla explícita — nunca deja pasar una columna sin tocar en silencio.
  Pero detectar PII *dentro* de texto libre no estructurado no es una capacidad de esta versión.
- **Un operador con acceso a las claves de enmascaramiento o a la fuente original** está,
  por definición, fuera del modelo de amenaza que el enmascaramiento resuelve — ese es el
  problema que resuelve el control de acceso a su infraestructura, no el enmascaramiento.
- **Canales laterales de tiempo de ejecución** en la máquina donde corre SchemaScout (variación
  de tiempo según el valor procesado) se aceptan como riesgo teórico bajo el modelo de amenaza
  de un despliegue self-hosted sin atacante con acceso al mismo proceso. Si su modelo de
  despliegue cambiara a un entorno multi-tenant compartido, esta aceptación debe revisitarse
  antes que cualquier otra decisión de diseño.

### 6.9 Resumen operativo: qué preguntarse antes de compartir un entorno enmascarado

1. ¿Quién tiene acceso a la clave del dominio de identidad de las columnas más sensibles? Esa
   lista de personas es, en la práctica, la lista de quien puede revertir el enmascaramiento.
2. ¿El destino se comparte con terceros externos a la organización? Considere si eso cambia su
   calificación bajo la ley aplicable (§6.7) — probablemente sí.
3. ¿Alguna columna preservada como cuasi-identificador (código postal, sexo, rango de edad,
   dominio de correo) podría, combinada, identificar a un individuo específico en su población?
4. Si la respuesta a 2 o 3 le preocupa: la palanca disponible es reducir campos preservados,
   redactar en vez de preservar formato, o destruir la clave del dominio una vez que el destino
   ya no se necesite (§5.4 de masking-engine.md).

## 7. Referencias

- [architecture.md](architecture.md) — diseño interno completo, mapa de riesgos (§10)
- [masking-engine.md](masking-engine.md) — diseño detallado del enmascaramiento (fuente de §6 de esta guía)
- [inference-engine.md](inference-engine.md) — diseño del pipeline de inferencia de relaciones
- [ADR-006](adr/ADR-006-solo-lectura-tres-capas.md) — garantía de solo lectura
- [ADR-008](adr/ADR-008-claves-locales.md) — gestión de claves y master key
- [ADR-009](adr/ADR-009-presupuesto-de-muestreo.md) — presupuesto de muestreo contra la fuente
- [ADR-012](adr/ADR-012-catalogos-esenciales-vs-enriquecimiento.md) — huecos de catálogo y degradación con gracia
- [ADR-013](adr/ADR-013-orquestacion-analisis-completo.md) — orquestación del análisis completo
- [ADR-014](adr/ADR-014-pipeline-ejecucion-enmascaramiento.md) — pipeline de ejecución de enmascaramiento
