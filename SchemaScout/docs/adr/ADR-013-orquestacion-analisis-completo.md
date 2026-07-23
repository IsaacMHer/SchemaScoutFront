# ADR-013 — Orquestación de análisis completo de larga duración

**Estado:** aceptada

## Contexto
Un análisis completo (captura de snapshot + inferencia de relaciones) puede
tardar ~20 minutos en un esquema legacy grande. No puede ejecutarse dentro de
una request HTTP: hace falta encolarlo, ejecutarlo en background, sobrevivir a
un reinicio del proceso, reportar progreso en tiempo real y permitir que el
usuario lo cancele de verdad — abortando la consulta en curso contra la fuente,
no solo dejando de leer resultados en el próximo checkpoint. La restricción
dura de cero infraestructura extra en runtime (§1 arquitectura) descarta
cualquier broker externo (Redis, RabbitMQ, Azure Queues).

## Decisión

**Cola en proceso con `System.Threading.Channels`.** `IAnalysisJobQueue`
(puerto de dominio) transporta solo el `Guid` del job — el worker relee el
estado completo desde PostgreSQL — implementado por `ChannelAnalysisJobQueue`
sobre un `Channel<AnalysisJobRequest>` acotado (capacidad 256,
`BoundedChannelFullMode.Wait`: un backlog de cientos de análisis de 20 min cada
uno es una señal de que falta capacidad de cómputo, no una cola más grande).
Sin broker externo: cero infraestructura extra, coherente con el resto del
sistema.

**Estado persistido en PostgreSQL (`analysis_job`), no solo en memoria.** El
agregado `AnalysisJob` (dominio) modela el ciclo de vida
(`Queued → Running → Completed | Failed | Cancelled`), la fase activa
(`Snapshot | Inference`), progreso (0..100 **dentro** de la fase activa, no una
ponderación global), y el resultado fijado una única vez por fase
(`SnapshotId`, luego `InferenceRunId`). La cola en proceso NO sobrevive un
reinicio; por eso el estado durable es la fuente de verdad, no la cola.

**Recuperación tras reinicio: re-encolar, no fingir que se puede reanudar a
mitad de fase.** Ni la captura de snapshot ni la inferencia tienen checkpoints
internos (ambas se producen completas o no se producen, §6.1/§6.2
arquitectura), así que no hay estado intermedio seguro del que partir. Al
arrancar, `AnalysisJobWorker` llama a
`IAnalysisJobRepository.ListInterruptedAsync()` (jobs en `Running`: por
construcción, ninguno lo está de verdad si el proceso que los movía ahí ya no
existe), los devuelve a `Queued` conservando la fase en la que iban
(`AnalysisJob.RequeueAfterInterruption`) y los reencola. Si la interrupción
ocurrió durante la fase de inferencia, `FullAnalysisOrchestrator` ve
`Phase == Inference` con `SnapshotId` ya fijado y **no vuelve a capturar** —
solo rehidrata el snapshot ya persistido y repite la inferencia.

**Progreso en tiempo real vía SignalR, con persistencia throttled.** El
dominio no conoce SignalR: publica a través del puerto
`IAnalysisProgressPublisher`, implementado en `SchemaScout.WebApi` por
`SignalRAnalysisProgressPublisher` sobre un `Hub` (`AnalysisProgressHub`, un
grupo por job). `ISchemaIntrospector`/`IRelationshipInferenceEngine` reportan
progreso de forma síncrona y potencialmente concurrente (pools paralelos); se
absorbe con `LatestValueProgressPump<T>`, un canal de capacidad 1 con
`DropOldest` que colapsa ráfagas al último valor sin bloquear jamás al hilo que
reporta — exactamente lo que necesita una barra de progreso. Cada tick publica
por SignalR (barato) pero solo persiste en PostgreSQL cada ≥3s (una escritura
por tick sería ruido para 20 minutos de progreso).

**Cancelación real, no cooperativa por bandera únicamente.** Dos señales
independientes: (1) `AnalysisJob.CancellationRequested`, bandera durable que
sobrevive un reinicio y es lo que ve la UI; (2)
`IAnalysisJobCancellationSignal`, un registro en proceso
(`InProcessAnalysisJobCancellationRegistry`) de `CancellationTokenSource` por
job. El token que `AnalysisJobWorker` registra ahí es exactamente el que
`FullAnalysisOrchestrator.RunAsync` pasa a
`ISchemaIntrospector.CaptureSnapshotAsync`/
`IRelationshipInferenceEngine.InferAsync` — los mismos puertos que ya
propagaban `CancellationToken` hasta el driver ADO.NET (Npgsql/SqlClient/MySqlConnector
traducen la cancelación en un cancel real contra el servidor). Cancelar desde
la UI llama a ambas: si el job corre en este proceso, aborta la consulta de
inmediato; si no (sigue en cola, o el proceso murió y todavía no lo recuperó
otro), la bandera durable es lo único disponible y `RunAsync` la respeta antes
de arrancar cualquier trabajo.

**Reintentos con backoff exponencial, condicionados a la clasificación del
fallo — nunca a permisos.** `RetryExecutor` (dominio, sin dependencias de
ningún driver) reintenta solo cuando `IFailureClassifier.Classify` devuelve
`FailureKind.Transient`; `Permission` y `Permanent` se propagan en el primer
intento. La clasificación por defecto (`HeuristicFailureClassifier`, dominio)
reconoce señales del BCL (`SocketException`, `IOException`, `TimeoutException`
→ Transient; `ReadOnlyGuaranteeViolationException`,
`UnauthorizedAccessException`, `CatalogUnavailableException` → Permission,
conservador). `VendorAwareFailureClassifier` (infraestructura) la decora con
el conocimiento de cada driver: Npgsql y MySqlConnector ya exponen su propia
bandera `IsTransient` (se usa tal cual); Microsoft.Data.SqlClient no la
expone, se clasifica por número de error conocido. El SQLSTATE/código de
permiso denegado de cada driver se comprueba ANTES que su bandera de
transitoriedad, para que mande sobre ella. Cada fase se reintenta como unidad
completa (recapturar o reinferir entero, nunca a mitad) porque ninguna de las
dos es incremental.

**Límite de conflicto conocido:** `CatalogUnavailableException` no conserva la
excepción original del driver (el introspector la envuelve sin
`InnerException`), así que no se puede diferenciar red de permisos para un
catálogo esencial ilegible. Se trata conservadoramente como `Permission` (no
se reintenta): el costo de reintentar en vano un error de permisos es peor que
el de no reintentar el caso raro de un catálogo esencial genuinamente
transitorio.

**Concurrencia del worker: 1 job a la vez por defecto.**
`InferenceOptions.MaxCpuParallelism` reclama todos los cores del proceso por
job (§6.2 arquitectura); correr varios análisis a la vez los haría competir
sin que nadie lo pidiera. `AnalysisWorkerOptions.MaxConcurrentJobs` lo hace
configurable si hace falta más capacidad.

## Alternativas descartadas
- **Hangfire / Quartz.NET con su propio storage:** persistencia de jobs
  redundante con PostgreSQL, y un modelo de reintento genérico que no puede
  distinguir "transitorio" de "permisos" sin trabajo extra — exactamente lo
  que `IFailureClassifier` ya resuelve a medida.
- **Cola externa (RabbitMQ/Redis Streams):** viola la restricción dura de cero
  infraestructura extra; el volumen (jobs de minutos, no miles/segundo) no la
  justifica.
- **Checkpoints intermedios dentro de cada fase** (para reanudar a mitad de
  captura o de inferencia tras un reinicio): exigiría que
  `ISchemaIntrospector`/`IRelationshipInferenceEngine` expusieran progreso
  reanudable, rompiendo su contrato actual ("completo o no se produce",
  §6.1/§6.2). Se prefirió reencolar la fase entera: más simple, y ~20 minutos
  de más en el caso raro de un reinicio a mitad de análisis es aceptable.
- **`Action<Exception>` síncrono para `onRetry`/progreso:** se descartó a
  favor de callbacks `async` awaited — fire-and-forget habría dejado el estado
  durable desactualizado justo cuando más importa verlo (durante un reintento).

## Consecuencias
Dos flags de cancelación que mantener coherentes (durable + en proceso) — el
costo es aceptable porque cada una cubre exactamente el caso que la otra no
puede. Una interrupción de proceso siempre repite la fase activa completa
(nunca reanuda a mitad): para un análisis de 20 min esto significa, en el peor
caso, repetir toda la inferencia — aceptable frente a la complejidad de
checkpoints intermedios. `CatalogUnavailableException` sin `InnerException` es
deuda técnica conocida y documentada, no un descuido; corregirla exige tocar
el contrato de `ISchemaIntrospector` (fuera de alcance de esta ADR).
`SchemaScout.WebApi` (el host, antes inexistente) queda fijado a
`net8.0-windows`: hereda la restricción de `DpapiMasterKeyProvider`
(ADR-008, DPAPI es de Windows únicamente) porque el contenedor de DI valida el
grafo completo al arrancar y `IPolicyRepository` depende de
`IMasterKeyProvider` aunque este host todavía no exponga endpoints de
masking.
