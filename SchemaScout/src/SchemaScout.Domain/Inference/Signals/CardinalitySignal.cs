using System.Globalization;
using SchemaScout.Domain.Inference.Evidence;

namespace SchemaScout.Domain.Inference.Signals;

/// <summary>
/// Perfil de cardinalidad (§1.4). Componentes sumados y acotados a [−4, +1.5]. Es barata (datos
/// del catálogo, coste cero) y buena para descartar, pero débil para afirmar: de ahí el techo bajo.
/// </summary>
public sealed class CardinalitySignal : ICardinalitySignal
{
    private const double Floor = -4.0;
    private const double Ceiling = 1.5;

    public CardinalityEvidence Evaluate(CardinalitySignalInput input)
    {
        var dh = input.ChildDistinct;
        var np = input.ParentDistinct;

        // Gate: si la hija tiene más valores distintos que el padre (con 10% de margen para el
        // error de estimación), la inclusión es imposible salvo huérfanos masivos.
        if (np > 0 && dh > 1.1 * np)
        {
            return new CardinalityEvidence(
                dh, np, input.ChildRows, SizeFits: false, PossibleOneToOne: false,
                CardinalityImpossible: true, Llr: Floor,
                Rationale: string.Create(CultureInfo.InvariantCulture,
                    $"d_h={dh} > 1.1·n_p={np}: inclusión imposible (gate, casi disqualificante)"));
        }

        double llr = 0;
        var notes = new List<string>();

        var sizeFits = np > 0 && dh <= np;
        if (sizeFits)
        {
            llr += 1.0;
            notes.Add("encaje de tamaño (d_h ≤ n_p) +1.0");
        }

        var oneToOne = input.ChildIsUnique;
        if (!oneToOne && input.ChildRows > dh)
        {
            llr += 0.5;
            notes.Add("multiplicidad típica de FK (valores repetidos) +0.5");
        }
        else if (oneToOne)
        {
            notes.Add("hija también única: posible 1:1");
        }

        // Perfil "status": muy pocos valores distintos contra un padre grande.
        if (dh < 20 && np >= 100)
        {
            llr -= 1.0;
            notes.Add("perfil 'status' (d_h < 20 con padre grande) −1.0");
        }

        llr = Math.Clamp(llr, Floor, Ceiling);

        var rationale = $"cardinalidad: {string.Join("; ", notes.DefaultIfEmpty("sin señal clara"))} "
            + string.Create(CultureInfo.InvariantCulture, $"→ LLR {llr:+0.0;-0.0;0.0}");

        return new CardinalityEvidence(
            dh, np, input.ChildRows, sizeFits, oneToOne, CardinalityImpossible: false, llr, rationale);
    }
}
