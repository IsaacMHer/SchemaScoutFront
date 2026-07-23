using SchemaScout.Domain.Inference.Scoring;
using SchemaScout.Domain.Inference.Signals;
using SchemaScout.Domain.Inference.Sketching;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;
using Xunit;

namespace SchemaScout.Domain.Inference.Tests;

/// <summary>Tests unitarios de cada señal por separado (son sustituibles y testeables en aislamiento).</summary>
public sealed class SignalTests
{
    private static readonly ValueHasher Hasher = new(42);
    private static readonly ScoringCalibration Cal = ScoringCalibration.V1;

    private static ValueSignalInput BuildValueInput(
        IEnumerable<string> childValues,
        IEnumerable<string> parentValues,
        CanonicalDataType childType,
        long? childMin = null,
        long? childMax = null,
        long? parentMin = null,
        long? parentMax = null,
        int sketchSize = 512)
    {
        var childHashes = Hasher.HashDistinct(childValues);
        var parentHashes = Hasher.HashDistinct(parentValues);
        var chance = new ChanceContainmentInputs(childType, childMin, childMax, parentMin, parentMax, parentHashes.Count);
        return new ValueSignalInput(
            childHashes, parentHashes, childHashes.Count, parentHashes.Count,
            parentHashes.Count, sketchSize, chance,
            new SampleProvenance(SamplingTier.ParentFullRead, parentHashes.Count, 0));
    }

    [Fact]
    public void Full_containment_on_non_dense_domain_gives_strong_positive_llr()
    {
        var child = Enumerable.Range(0, 150).Select(i => $"k{i:D6}").ToArray();
        var parent = Enumerable.Range(0, 300).Select(i => $"k{i:D6}").ToArray();

        var evidence = new ValueOverlapSignal().Evaluate(
            BuildValueInput(child, parent, CanonicalDataType.Text), Cal);

        Assert.Equal(1.0, evidence.ContainmentPoint, precision: 6);
        Assert.True(evidence.ContainmentLlr >= 4.0);
        Assert.True(evidence.ChanceContainment < 0.1);
        Assert.False(evidence.IsHardNegative(Cal.FullEvidenceDistinct));
    }

    [Fact]
    public void No_overlap_yields_hard_negative_evidence()
    {
        var child = Enumerable.Range(0, 100).Select(i => $"x{i:D6}").ToArray();
        var parent = Enumerable.Range(0, 300).Select(i => $"y{i:D6}").ToArray();

        var evidence = new ValueOverlapSignal().Evaluate(
            BuildValueInput(child, parent, CanonicalDataType.Text), Cal);

        Assert.Equal(0.0, evidence.ContainmentPoint, precision: 6);
        Assert.True(evidence.ContainmentLlr <= -4.0);
        Assert.True(evidence.IsHardNegative(Cal.FullEvidenceDistinct));
    }

    [Fact]
    public void Dense_integer_containment_is_discounted_to_zero_by_chance()
    {
        // Hija 1..5 contenida en padre denso 1..5000: containment 1.0 pero p₀ ≈ 1.
        var child = Enumerable.Range(1, 5).Select(i => i.ToString()).ToArray();
        var parent = Enumerable.Range(1, 5000).Select(i => i.ToString()).ToArray();

        var evidence = new ValueOverlapSignal().Evaluate(
            BuildValueInput(child, parent, CanonicalDataType.Integer,
                childMin: 1, childMax: 5, parentMin: 1, parentMax: 5000), Cal);

        Assert.Equal(1.0, evidence.ContainmentPoint, precision: 6);
        Assert.True(evidence.ChanceContainment >= 0.9);
        Assert.Equal(0.0, evidence.ContainmentLlr, precision: 6);
        Assert.Equal(0.0, evidence.CoverageLlr, precision: 6);
    }

    [Fact]
    public void Cardinality_gate_fires_when_child_has_more_distinct_than_parent()
    {
        var evidence = new CardinalitySignal().Evaluate(
            new CardinalitySignalInput(ChildDistinct: 1000, ParentDistinct: 100, ChildRows: 1000, ParentRows: 100, ChildIsUnique: false));

        Assert.True(evidence.IsGateFailure);
        Assert.True(evidence.CardinalityImpossible);
        Assert.Equal(-4.0, evidence.Llr, precision: 6);
    }

    [Fact]
    public void Cardinality_status_profile_is_penalized()
    {
        var evidence = new CardinalitySignal().Evaluate(
            new CardinalitySignalInput(ChildDistinct: 5, ParentDistinct: 5000, ChildRows: 9000, ParentRows: 5000, ChildIsUnique: false));

        Assert.False(evidence.IsGateFailure);
        // encaje +1, multiplicidad +0.5, perfil status -1 → +0.5
        Assert.Equal(0.5, evidence.Llr, precision: 6);
    }

    [Theory]
    [InlineData(CanonicalDataType.Integer, CanonicalDataType.Uuid, false)]  // imposibilidad física
    [InlineData(CanonicalDataType.Date, CanonicalDataType.Text, false)]
    [InlineData(CanonicalDataType.Uuid, CanonicalDataType.Uuid, true)]
    [InlineData(CanonicalDataType.Integer, CanonicalDataType.Integer, true)]
    public void Type_gate_rejects_impossible_joins(CanonicalDataType child, CanonicalDataType parent, bool compatible)
    {
        var evidence = new TypeCompatibilitySignal().Evaluate(
            new TypeSignalInput(Type(child), Type(parent)));

        Assert.Equal(compatible, evidence.Compatible);
        Assert.Equal(!compatible, evidence.IsGateFailure);
    }

    [Fact]
    public void Text_storing_a_number_is_compatible_with_documented_loss()
    {
        var evidence = new TypeCompatibilitySignal().Evaluate(
            new TypeSignalInput(Type(CanonicalDataType.Text), Type(CanonicalDataType.Integer)));

        Assert.True(evidence.Compatible);
        Assert.True(evidence.Lossy);
        Assert.Equal(-0.5, evidence.Llr, precision: 6);
    }

    private static TypeDescriptor Type(CanonicalDataType type) => new()
    {
        CanonicalType = type,
        Native = new NativeTypeSpec { TypeName = type.ToString().ToLowerInvariant() },
        Policy = MappingPolicy.Exact,
        IsNullable = true
    };
}
