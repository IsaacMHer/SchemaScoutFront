namespace SchemaScout.Domain.Inference.Scoring;

/// <summary>
/// Nivel de evidencia de una hipótesis <c>Proposed</c> (§4). NO es un estado del ciclo de vida:
/// incluso "Confirmada (por evidencia)" requiere el clic humano. Ordena la cola de revisión.
/// </summary>
public enum HypothesisClass
{
    /// <summary>Score &lt; 0.4, o evidencia dura en contra (gate, containment negativo concluyente).</summary>
    Descartada,

    /// <summary>0.4–0.7, o tope forzoso por falta/baja potencia de evidencia de valores.</summary>
    Sospechosa,

    /// <summary>0.7–0.9: requiere evidencia de valores recolectada.</summary>
    Probable,

    /// <summary>≥ 0.9 con containment informativo fuerte y pase de verificación (§4).</summary>
    Confirmada
}

/// <summary>Resultado de clasificar: la clase y, si se topó por debajo del score, el motivo.</summary>
public sealed record Classification(HypothesisClass Class, string? CapReason);

/// <summary>
/// Traduce score + evidencia a una <see cref="HypothesisClass"/> aplicando los cortes y los
/// requisitos cualitativos del §4. La asimetría de costes manda: la clase alta exige requisitos
/// además del score porque un falso positivo confirmado corrompe la integridad del masking (R1).
/// </summary>
public sealed class HypothesisClassifier
{
    public Classification Classify(
        ScoreBreakdown breakdown,
        EvidenceSet evidence,
        ScoringCalibration calibration,
        bool verificationPassed)
    {
        // 1. Gates y evidencia dura en contra: Descartada ignorando el score (§4).
        if (evidence.HasEliminatoryFailure)
        {
            return new Classification(HypothesisClass.Descartada, "gate eliminatorio (tipo o cardinalidad)");
        }

        if (evidence.Values is { } v && v.IsHardNegative(calibration.FullEvidenceDistinct))
        {
            return new Classification(HypothesisClass.Descartada,
                "containment concluyente en contra (ĉ_up < 0.5 con evidencia suficiente)");
        }

        var score = breakdown.Score.Value;

        // 2. Clase base por score.
        var baseClass =
            score < calibration.DiscardCeiling ? HypothesisClass.Descartada :
            score < calibration.SuspectCeiling ? HypothesisClass.Sospechosa :
            score < calibration.ProbableCeiling ? HypothesisClass.Probable :
            HypothesisClass.Confirmada;

        // 3. Sin evidencia de valores recolectada o de baja potencia: tope forzoso en Sospechosa.
        var lowPower = !evidence.ValuesSampled
            || evidence.LowPowerReason is not null
            || (evidence.Values?.Provenance.LowPower ?? true);

        if (lowPower && baseClass > HypothesisClass.Sospechosa)
        {
            return new Classification(HypothesisClass.Sospechosa,
                evidence.LowPowerReason ?? "evidencia de valores no recolectada o de baja potencia");
        }

        // 4. Confirmada exige requisitos cualitativos además del score (§4).
        if (baseClass == HypothesisClass.Confirmada)
        {
            var values = evidence.Values;
            var meetsQuality = values is not null
                && values.ContainmentLow >= calibration.ConfirmMinContainmentLow
                && values.DEff >= calibration.ConfirmMinDEff
                && values.ChanceContainment <= calibration.ConfirmMaxChanceContainment;

            if (!meetsQuality)
            {
                return new Classification(HypothesisClass.Probable,
                    "score alto pero sin containment discriminante suficiente (régimen denso o muestra corta)");
            }

            if (!verificationPassed)
            {
                return new Classification(HypothesisClass.Probable, "pendiente de pase de verificación (k=512)");
            }
        }

        return new Classification(baseClass, null);
    }
}
