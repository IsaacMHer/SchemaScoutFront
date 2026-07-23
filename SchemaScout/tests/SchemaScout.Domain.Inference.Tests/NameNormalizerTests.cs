using SchemaScout.Domain.Inference.Naming;
using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Inference.Signals;
using Xunit;

namespace SchemaScout.Domain.Inference.Tests;

public sealed class NameNormalizerTests
{
    private readonly NameNormalizer _normalizer = new();

    [Theory]
    [InlineData("idClienteFact", new[] { "cliente", "factura" })]
    [InlineData("cliente_id", new[] { "cliente" })]
    [InlineData("CVE_PROVEEDOR", new[] { "proveedor" })]
    [InlineData("nCliente", new[] { "cliente" })]
    [InlineData("clientes", new[] { "cliente" })]
    public void Normalizes_conventions_abbreviations_and_plurals(string input, string[] expected)
    {
        var result = _normalizer.Normalize(input);
        Assert.Equal(expected, result.Tokens);
    }

    [Fact]
    public void Remembers_key_marker_when_stripping_prefix_or_suffix()
    {
        Assert.True(_normalizer.Normalize("cliente_id").HadKeyMarker);
        Assert.True(_normalizer.Normalize("idCliente").HadKeyMarker);
        Assert.False(_normalizer.Normalize("nombre").HadKeyMarker);
    }

    [Fact]
    public void Folds_accents()
    {
        var result = _normalizer.Normalize("dirección");
        Assert.Equal(new[] { "direccion" }, result.Tokens);
    }

    [Fact]
    public void Generic_only_child_never_gets_positive_name_credit()
    {
        var signal = new NameSimilaritySignal(_normalizer);
        // "id" a secas se parece a todos los padres por igual: no debe puntuar a favor (§1.5.6).
        var evidence = signal.Evaluate(new NameSignalInput("id", "cliente", "id"), ScoringCalibration.V1);

        Assert.True(evidence.ChildIsGenericOnly);
        Assert.True(evidence.Llr <= 0.0);
    }

    [Fact]
    public void Exact_convention_match_scores_high()
    {
        var signal = new NameSimilaritySignal(_normalizer);
        var evidence = signal.Evaluate(new NameSignalInput("cliente_id", "cliente", "id"), ScoringCalibration.V1);

        Assert.True(evidence.Similarity >= 0.95);
        Assert.Equal(2.5, evidence.Llr, precision: 6);
    }

    [Fact]
    public void Unrelated_names_do_not_score_positive()
    {
        var signal = new NameSimilaritySignal(_normalizer);
        var evidence = signal.Evaluate(new NameSignalInput("f_ref_07", "cat_maestro", "clave"), ScoringCalibration.V1);

        Assert.True(evidence.Llr <= 0.0, $"LLR fue {evidence.Llr} con S={evidence.Similarity}");
    }
}
