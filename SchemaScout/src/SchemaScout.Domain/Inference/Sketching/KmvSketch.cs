namespace SchemaScout.Domain.Inference.Sketching;

/// <summary>
/// Firma KMV / bottom-k (ADR-004, enmienda §8.3): guarda los k hashes más pequeños. Soporta
/// estimación de distintos (n̂ = (k−1)/τₖ) y Jaccard por merge, sin retener valores crudos.
/// Se usa cuando el catálogo no expone cardinalidad; el containment se testea aparte por membresía.
/// </summary>
public sealed class KmvSketch
{
    private readonly int _k;
    private readonly SortedSet<ulong> _bottom = new();

    public KmvSketch(int k)
    {
        if (k < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(k), "k debe ser ≥ 2 para estimar distintos.");
        }

        _k = k;
    }

    public int Count => _bottom.Count;

    public void Add(ulong hash)
    {
        if (_bottom.Contains(hash))
        {
            return;
        }

        if (_bottom.Count < _k)
        {
            _bottom.Add(hash);
            return;
        }

        if (hash < _bottom.Max)
        {
            _bottom.Remove(_bottom.Max);
            _bottom.Add(hash);
        }
    }

    public static KmvSketch FromHashes(IEnumerable<ulong> hashes, int k)
    {
        var sketch = new KmvSketch(k);
        foreach (var h in hashes)
        {
            sketch.Add(h);
        }

        return sketch;
    }

    /// <summary>Estimador de valores distintos n̂ = (k−1)/τₖ; si aún no se llenó, el conteo exacto.</summary>
    public double EstimateDistinct()
    {
        if (_bottom.Count < _k)
        {
            return _bottom.Count;
        }

        var tauK = _bottom.Max / (double)ulong.MaxValue;
        if (tauK <= 0)
        {
            return _bottom.Count;
        }

        return (_k - 1) / tauK;
    }
}
