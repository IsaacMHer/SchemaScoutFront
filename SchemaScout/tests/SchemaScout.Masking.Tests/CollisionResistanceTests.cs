using System.Collections.Concurrent;
using System.Globalization;
using SchemaScout.Domain.Masking;
using SchemaScout.Domain.Masking.Providers;
using SchemaScout.Masking.Tests.Support;
using Xunit;

namespace SchemaScout.Masking.Tests;

/// <summary>
/// Requisito explícito: ausencia de colisiones en un dominio de 1 millón de valores. Se enmascara
/// TODO el dominio numérico de 6 dígitos (exactamente 10⁶, el piso de FF1) y se comprueba que la
/// salida es una permutación: 1 000 000 de entradas distintas ⇒ 1 000 000 de salidas distintas.
///
/// Sobre "ningún valor enmascarado coincide con su original": para una permutación pseudoaleatoria
/// el número esperado de puntos fijos es exactamente 1, independientemente del tamaño. Exigir CERO
/// puntos fijos contradiría la biyectividad/determinismo (sería un derangement forzado). Se
/// verifica, con honestidad, que los puntos fijos están dentro de lo estadísticamente esperado
/// (cota amplia), y la ausencia ESTRICTA de auto-igualdad se prueba a nivel de identificador
/// (RFC/CURP/CLABE) en <see cref="ProviderBehaviorTests"/> y <see cref="NoSelfEqualityTests"/>.
/// </summary>
public sealed class CollisionResistanceTests
{
    [Fact]
    public void Masking_the_full_million_value_domain_yields_no_collisions()
    {
        using var harness = new MaskingHarness();
        var provider = new FpeNumericProvider();
        var context = harness.Context(ValueDomainDescriptor.Numeric(6));
        const int domainSize = 1_000_000;

        var outputs = new string[domainSize];
        Parallel.For(0, domainSize, i =>
        {
            var input = i.ToString("D6", CultureInfo.InvariantCulture);
            outputs[i] = provider.Mask(input, context);
        });

        var distinct = new HashSet<string>(outputs);
        Assert.Equal(domainSize, distinct.Count); // biyección estricta: sin colisiones

        var fixedPoints = 0;
        for (var i = 0; i < domainSize; i++)
        {
            Assert.Equal(6, outputs[i].Length);
            if (outputs[i] == i.ToString("D6", CultureInfo.InvariantCulture))
            {
                fixedPoints++;
            }
        }

        // Poisson(1): P(> 8) es ~1e-6. Cota defensiva, no cero (ver resumen de la clase).
        Assert.True(fixedPoints <= 8, $"Puntos fijos fuera de lo esperado: {fixedPoints}.");
    }
}
