using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Domain.Masking.Execution;

/// <summary>Plan de ejecución resuelto de una tabla: cómo leerla y cómo escribirla (ADR-014 §B/§A).</summary>
public sealed record TableExecutionPlan(
    QualifiedTableName Table,
    TableReadPlan ReadPlan,
    TableWritePlan WritePlan);

/// <summary>
/// Plan resuelto de un run completo (ADR-014 §E "pinning"): función pura de
/// (<see cref="Model.SchemaSnapshot"/> inmutable, <c>MaskingPolicy</c> Activa e inmutable). No lleva
/// <c>PolicyId</c>/<c>SnapshotId</c> propios — el llamador ya los tiene fijados en
/// <see cref="MaskingRun"/> — y por eso tampoco hace falta serializar este plan aparte para
/// reanudar: recalcularlo desde esos mismos ids produce siempre el mismo resultado.
/// <c>Tables</c>: tablas con al menos una regla, en el orden de procesamiento (ADR-014 §F:
/// ascendente por RowCountEstimate, desempate por nombre). <c>SchemeVersionsByDomain</c>:
/// scheme_version efectivo por IdentityDomain, para el mapa de auditoría de <see cref="MaskingRun"/>.
/// <c>KeyVersionsByDomain</c>: key_version efectivo por IdentityDomain (masking-engine.md §5.3/§8.4).
/// </summary>
public sealed record MaskingRunPlan(
    IReadOnlyList<TableExecutionPlan> Tables,
    IReadOnlyDictionary<Guid, int> SchemeVersionsByDomain,
    IReadOnlyDictionary<Guid, int> KeyVersionsByDomain);
