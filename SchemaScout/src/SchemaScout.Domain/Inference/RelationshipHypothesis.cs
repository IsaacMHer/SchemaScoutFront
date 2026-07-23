using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Model;

namespace SchemaScout.Domain.Inference;

/// <summary>Estado del ciclo de vida de una hipótesis. Transición sin retorno (§4.3 invariante).</summary>
public enum HypothesisState
{
    Proposed,
    Confirmed,
    Rejected
}

/// <summary>
/// Hipótesis de relación no declarada (entidad hija del agregado <c>InferenceRun</c>). Referencia
/// columnas por <see cref="ColumnRef"/> (identidad lógica), no por objeto: los snapshots se pueden
/// archivar sin romperla. El score es función determinista del <see cref="EvidenceSet"/> y los
/// pesos, y su desglose por señal se persiste completo (el usuario debe entender POR QUÉ).
/// </summary>
public sealed class RelationshipHypothesis
{
    private RelationshipHypothesis(
        Guid id,
        ColumnRef childColumn,
        ColumnRef parentColumn,
        EvidenceSet evidence,
        ScoreBreakdown breakdown,
        HypothesisClass hypothesisClass,
        string? classCapReason,
        bool verificationPassed)
    {
        Id = id;
        ChildColumn = childColumn;
        ParentColumn = parentColumn;
        Evidence = evidence;
        Breakdown = breakdown;
        Class = hypothesisClass;
        ClassCapReason = classCapReason;
        VerificationPassed = verificationPassed;
        State = HypothesisState.Proposed;
    }

    public Guid Id { get; }
    public ColumnRef ChildColumn { get; }
    public ColumnRef ParentColumn { get; }
    public EvidenceSet Evidence { get; }

    /// <summary>Desglose del score por señal: el registro que explica la propuesta.</summary>
    public ScoreBreakdown Breakdown { get; }

    public ConfidenceScore Score => Breakdown.Score;
    public HypothesisClass Class { get; }

    /// <summary>Motivo por el que la clase quedó por debajo de lo que el score permitiría, si aplica.</summary>
    public string? ClassCapReason { get; }

    public bool VerificationPassed { get; }
    public HypothesisState State { get; private set; }

    /// <summary>
    /// Confirmación humana (ADR-007). Solo desde <c>Proposed</c>; la transición no tiene retorno.
    /// </summary>
    /// <exception cref="DomainConflictException">La hipótesis ya salió del estado Proposed.</exception>
    public void Confirm()
    {
        RequireProposed();
        State = HypothesisState.Confirmed;
    }

    /// <exception cref="DomainConflictException">La hipótesis ya salió del estado Proposed.</exception>
    public void Reject()
    {
        RequireProposed();
        State = HypothesisState.Rejected;
    }

    private void RequireProposed()
    {
        if (State != HypothesisState.Proposed)
        {
            throw new DomainConflictException(
                $"La hipótesis {Id} está en estado {State}: la transición Proposed → Confirmed|Rejected no tiene retorno.");
        }
    }

    public static RelationshipHypothesis Create(
        Guid id,
        ColumnRef childColumn,
        ColumnRef parentColumn,
        EvidenceSet evidence,
        ScoreBreakdown breakdown,
        Classification classification,
        bool verificationPassed) =>
        new(id, childColumn, parentColumn, evidence, breakdown,
            classification.Class, classification.CapReason, verificationPassed);
}
