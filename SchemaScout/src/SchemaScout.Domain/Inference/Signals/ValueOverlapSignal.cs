using System.Globalization;
using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Inference.Signals;

/// <summary>
/// Implementación de la señal de valores (§1.3-1.4). Testea la membresía de cada valor distinto de
/// la hija contra el conjunto del padre; puntúa el containment (dominante, deflactado por p₀) y la
/// cobertura del padre (secundaria). El Jaccard se reporta pero no se puntúa.
/// </summary>
public sealed class ValueOverlapSignal : IValueOverlapSignal
{
    private const double Z95 = 1.959963984540054;

    public ValueOverlapEvidence Evaluate(ValueSignalInput input, ScoringCalibration calibration)
    {
        var childDistinct = input.ChildDistinctSampled;
        if (childDistinct == 0)
        {
            // Hija sin valores no nulos observables: no evaluable (§5.3). Evidencia neutra marcada.
            return new ValueOverlapEvidence(
                0, 0, 1, 0, 0, 0, 0, 0, 0, input.Provenance,
                "sin valores no nulos muestreados en la hija: evidencia de valores no evaluable");
        }

        // Intersección exacta sobre firmas hasheadas (nivel 1 = membresía exacta corregida de FPR).
        var intersection = 0;
        foreach (var h in input.ChildHashes)
        {
            if (input.ParentHashes.Contains(h))
            {
                intersection++;
            }
        }

        var containment = (double)intersection / childDistinct;
        var parentDistinctSampled = Math.Max(1, input.ParentDistinctSampled);
        var coverage = (double)intersection / parentDistinctSampled;
        var union = childDistinct + parentDistinctSampled - intersection;
        var jaccard = union == 0 ? 0 : (double)intersection / union;

        // d_eff = número efectivo de valores distintos de la hija realmente testeados (§1.4).
        var dEff = Math.Min(childDistinct, input.SketchSize);

        var (low, up) = WilsonInterval(containment, dEff);
        var p0 = ChanceContainment.Estimate(input.Chance);

        var containmentLlr = ContainmentLlr(low, up, dEff, p0, calibration);
        var coverageLlr = CoverageLlr(coverage, p0);

        var rationale = string.Create(CultureInfo.InvariantCulture,
            $"containment {containment:F3} (IC95 [{low:F3},{up:F3}]) sobre {dEff} distintos; "
            + $"p₀={p0:F3}; cobertura {coverage:F3}; Jaccard {jaccard:F3} → "
            + $"LLR_cont {containmentLlr:+0.0;-0.0;0.0}, LLR_cov {coverageLlr:+0.0;-0.0;0.0}");

        return new ValueOverlapEvidence(
            containment, low, up, coverage, dEff, p0, jaccard,
            containmentLlr, coverageLlr, input.Provenance, rationale);
    }

    /// <summary>
    /// LLR del containment (§1.4): rama positiva sobre la cota inferior y deflactada por p₀; rama
    /// negativa sobre la cota superior y SIN deflactar (si el azar predice containment alto y aun
    /// así no lo hay, la evidencia en contra es aún más fuerte).
    /// </summary>
    private static double ContainmentLlr(double low, double up, int dEff, double p0, ScoringCalibration cal)
    {
        var positive =
            low >= 0.98 ? cal.ContainmentCap :
            low >= 0.90 ? 4.0 :
            low >= 0.70 ? 1.0 : 0.0;

        var negative =
            up < 0.50 ? -4.0 :
            up < 0.70 ? -1.0 : 0.0;

        var g = positive > 0 ? positive : negative;

        var scale = Math.Min(dEff, cal.FullEvidenceDistinct) / (double)cal.FullEvidenceDistinct;
        var discount = Math.Max(0.0, 1.0 - p0 / 0.9);

        return g > 0 ? scale * g * discount : scale * g;
    }

    /// <summary>LLR de cobertura del padre (§1.4). Solo vive si el padre no es denso (p₀ &lt; 0.9).</summary>
    private static double CoverageLlr(double coverage, double p0)
    {
        if (p0 >= 0.9)
        {
            return 0.0;
        }

        return coverage switch
        {
            >= 0.5 => 1.0,
            >= 0.05 => 0.5,
            >= 0.005 => 0.0,
            _ => -0.5
        };
    }

    /// <summary>
    /// Intervalo de Wilson para una proporción: se comporta bien en muestras pequeñas y con c=0/1
    /// (a diferencia del binomial normal), haciendo el score conservador de forma automática (§1.4).
    /// </summary>
    private static (double Low, double Up) WilsonInterval(double phat, int n)
    {
        if (n <= 0)
        {
            return (0.0, 1.0);
        }

        var z2 = Z95 * Z95;
        var denom = 1.0 + z2 / n;
        var center = (phat + z2 / (2.0 * n)) / denom;
        var half = Z95 * Math.Sqrt(phat * (1.0 - phat) / n + z2 / (4.0 * n * n)) / denom;
        return (Math.Max(0.0, center - half), Math.Min(1.0, center + half));
    }
}

/// <summary>
/// Estima p₀ = probabilidad de que un valor al azar del dominio de la hija caiga en el padre por
/// casualidad (§1.3). El talón de Aquiles del containment ingenuo es el mundo de los enteros densos.
/// </summary>
public static class ChanceContainment
{
    public static double Estimate(ChanceContainmentInputs c)
    {
        // Enteros: densidad del padre en su rango, escalada por el solapamiento con el rango hija.
        if (c.ChildType == CanonicalDataType.Integer
            && c is { ParentMin: { } pMin, ParentMax: { } pMax, ChildMin: { } cMin, ChildMax: { } cMax })
        {
            var parentSpan = pMax - pMin + 1;
            if (parentSpan <= 0)
            {
                return 1.0;
            }

            var density = Math.Min(1.0, (double)c.ParentDistinctEstimate / parentSpan);

            // ¿El rango de la hija cae dentro del rango del padre?
            if (cMin >= pMin && cMax <= pMax)
            {
                return density;
            }

            // Si no, se escala por la fracción del rango de la hija que solapa con el del padre.
            var overlapLow = Math.Max(cMin, pMin);
            var overlapHigh = Math.Min(cMax, pMax);
            var childSpan = cMax - cMin + 1;
            if (overlapHigh < overlapLow || childSpan <= 0)
            {
                return 0.0;
            }

            var overlapFraction = (double)(overlapHigh - overlapLow + 1) / childSpan;
            return density * overlapFraction;
        }

        // UUID / texto codificado / binario: universo enorme → p₀ ≈ 0; el containment de incluso
        // pocas decenas de valores es evidencia casi concluyente.
        return 0.0;
    }
}
