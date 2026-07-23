using System.Data.Common;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using Xunit;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

/// <summary>
/// Verifica que el containment/Jaccard estimado por el sampler sobre una muestra se acerca al real
/// (calculado sin muestrear) dentro del margen que predice el diseño estadístico
/// (docs/inference-engine.md §9.1): <c>SE(ĉ) = √(c(1−c)/k')</c>, con k' = distintos de la hija
/// efectivamente muestreados. El margen de aceptación es 4×SE (95% ya es 1.96×SE; 4× absorbe la
/// varianza extra de TABLESAMPLE por bloques frente al muestreo aleatorio simple ideal, con un piso
/// absoluto para no exigir una precisión irreal cuando k' resulta grande) — generoso a propósito
/// para no ser un test parpadeante, pero sigue siendo una cota real: si el sampler estuviera roto
/// (p. ej. devolviendo una muestra sesgada o vacía) la desviación sería muchísimo mayor que esto.
/// </summary>
internal static class SamplingAccuracyAssertions
{
    public static async Task RunAsync(
        IColumnSampler sampler,
        ColumnRef childColumn,
        ColumnRef parentColumn,
        DbConnection groundTruthConnection,
        string childTableSql,
        string childColumnSql,
        string parentTableSql,
        string parentColumnSql)
    {
        var childSample = await sampler.SampleAsync(
            new SampleRequest(childColumn, SamplingTier.ChildSample, TargetDistinctValues: 800, SketchSize: 128));
        var parentSample = await sampler.SampleAsync(
            new SampleRequest(parentColumn, SamplingTier.ParentFullRead, TargetDistinctValues: 800, SketchSize: 128));

        Assert.NotEmpty(childSample.DistinctValues);
        Assert.NotEmpty(parentSample.DistinctValues);

        var parentSet = new HashSet<string>(parentSample.DistinctValues, StringComparer.Ordinal);
        var estimatedIntersection = childSample.DistinctValues.Count(parentSet.Contains);
        var estimatedContainment = (double)estimatedIntersection / childSample.DistinctValues.Count;

        var (trueChildDistinct, trueParentDistinct, trueIntersection) = ContainmentGroundTruth.Compute(
            groundTruthConnection, childTableSql, childColumnSql, parentTableSql, parentColumnSql);

        Assert.True(trueChildDistinct > 0, "El seed debe producir valores no nulos en la hija.");
        var trueContainment = (double)trueIntersection / trueChildDistinct;

        var kPrime = childSample.DistinctValues.Count;
        var se = Math.Sqrt(trueContainment * (1 - trueContainment) / kPrime);
        var margin = Math.Max(0.08, 4 * se);

        Assert.True(
            Math.Abs(estimatedContainment - trueContainment) <= margin,
            $"Containment estimado {estimatedContainment:F3} (sobre {kPrime} distintos) se aleja del real " +
            $"{trueContainment:F3} más de lo que predice el diseño (margen {margin:F3} = 4×SE, SE={se:F4}).");

        // El padre es lectura completa (nivel 1): su distinct sampleado debe aproximar el real —
        // no hay muestreo de por medio en ese lado (§9.3, régimen normal).
        Assert.True(
            parentSample.DistinctValues.Count >= 0.9 * trueParentDistinct,
            $"El padre en ParentFullRead debería leer casi todos los {trueParentDistinct} valores " +
            $"distintos; leyó solo {parentSample.DistinctValues.Count}.");
    }
}
