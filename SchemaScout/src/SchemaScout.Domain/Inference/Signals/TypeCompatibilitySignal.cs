using SchemaScout.Domain.Inference.Evidence;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Inference.Signals;

/// <summary>
/// Gate de compatibilidad de tipos (§1.2). Ninguna evidencia compensa una imposibilidad física del
/// join (int↔uuid, fecha↔texto): esos pares ni siquiera se generan. Las compatibilidades con
/// pérdida documentada (varchar con ceros a la izquierda vs int) son legítimas y solo restan −0.5.
/// </summary>
public sealed class TypeCompatibilitySignal : ITypeCompatibilitySignal
{
    public TypeCompatibilityEvidence Evaluate(TypeSignalInput input)
    {
        var child = input.Child;
        var parent = input.Parent;
        var (compatible, lossy) = Classify(child, parent);

        var llr = !compatible ? 0.0 : lossy ? -0.5 : 0.0;
        var rationale = !compatible
            ? $"tipos incompatibles ({child.CanonicalType} ↔ {parent.CanonicalType}): join imposible (gate)"
            : lossy
                ? $"compatibles con pérdida documentada ({child.CanonicalType} ↔ {parent.CanonicalType}): −0.5 por la duda"
                : $"tipos compatibles ({child.CanonicalType} ↔ {parent.CanonicalType})";

        return new TypeCompatibilityEvidence(
            compatible, lossy, child.CanonicalType.ToString(), parent.CanonicalType.ToString(), llr, rationale);
    }

    private static (bool Compatible, bool Lossy) Classify(TypeDescriptor child, TypeDescriptor parent)
    {
        var a = child.CanonicalType;
        var b = parent.CanonicalType;

        if (a == CanonicalDataType.Unsupported || b == CanonicalDataType.Unsupported)
        {
            return (false, false);
        }

        if (a == b)
        {
            return (true, false);
        }

        // int ↔ decimal(escala 0) es compatible exacto; decimal con escala > 0 no es clave plausible.
        if (IsPair(a, b, CanonicalDataType.Integer, CanonicalDataType.Decimal))
        {
            var decimalScale = (a == CanonicalDataType.Decimal ? child : parent).Scale ?? 0;
            return decimalScale == 0 ? (true, false) : (false, false);
        }

        // Texto que almacena un número/uuid: compatible con pérdida (ceros a la izquierda, casing).
        if (IsPair(a, b, CanonicalDataType.Integer, CanonicalDataType.Text)
            || IsPair(a, b, CanonicalDataType.Decimal, CanonicalDataType.Text)
            || IsPair(a, b, CanonicalDataType.Uuid, CanonicalDataType.Text))
        {
            return (true, true);
        }

        return (false, false);
    }

    private static bool IsPair(CanonicalDataType a, CanonicalDataType b, CanonicalDataType x, CanonicalDataType y) =>
        (a == x && b == y) || (a == y && b == x);
}
