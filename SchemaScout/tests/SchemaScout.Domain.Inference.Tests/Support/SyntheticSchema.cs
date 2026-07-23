using SchemaScout.Domain.Model;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Domain.Inference.Tests.Support;

/// <summary>
/// Construye a la vez un <see cref="SchemaSnapshot"/> y los datos por columna que consume el
/// <see cref="InMemoryColumnSampler"/>. Permite escribir datasets sintéticos legibles para cada
/// escenario del motor de inferencia.
/// </summary>
public sealed class SyntheticSchema
{
    private readonly List<TableDef> _tables = new();
    private readonly Dictionary<ColumnRef, ColumnData> _data = new();

    public TableBuilder Table(string name, long rowCount, string schema = "dbo") =>
        new(this, schema, name, rowCount);

    public (SchemaSnapshot Snapshot, InMemoryColumnSampler Sampler) Build()
    {
        var snapshot = SchemaSnapshot.Create(
            Guid.NewGuid(), "test-engine 1.0", DateTimeOffset.UnixEpoch,
            _tables, Array.Empty<DeclaredForeignKey>(), Array.Empty<CatalogGap>());

        return (snapshot, new InMemoryColumnSampler(_data));
    }

    internal void Add(TableDef table, IEnumerable<(ColumnRef Ref, ColumnData Data)> data)
    {
        _tables.Add(table);
        foreach (var (reference, columnData) in data)
        {
            _data[reference] = columnData;
        }
    }

    internal static TypeDescriptor Descriptor(CanonicalDataType type, int? scale, bool unbounded) => new()
    {
        CanonicalType = type,
        Native = new NativeTypeSpec { TypeName = type.ToString().ToLowerInvariant() },
        Policy = MappingPolicy.Exact,
        Scale = scale,
        IsNullable = true,
        Facets = unbounded ? new TypeFacets { IsUnboundedLength = true } : TypeFacets.None
    };

    public sealed class TableBuilder
    {
        private readonly SyntheticSchema _owner;
        private readonly string _schema;
        private readonly string _name;
        private readonly long _rowCount;
        private readonly List<ColumnDef> _columns = new();
        private readonly List<(ColumnRef, ColumnData)> _data = new();
        private IndexDef? _primaryKey;
        private readonly List<IndexDef> _indexes = new();

        internal TableBuilder(SyntheticSchema owner, string schema, string name, long rowCount)
        {
            _owner = owner;
            _schema = schema;
            _name = name;
            _rowCount = rowCount;
        }

        public TableBuilder Column(
            string name,
            CanonicalDataType type,
            IEnumerable<string> values,
            bool primaryKey = false,
            bool unique = false,
            bool autoIncrement = false,
            int nullCount = 0,
            int? scale = null,
            bool unbounded = false)
        {
            var ordinal = _columns.Count + 1;
            _columns.Add(new ColumnDef
            {
                Name = name,
                Ordinal = ordinal,
                Type = Descriptor(type, scale, unbounded),
                IsAutoIncrement = autoIncrement
            });

            var reference = new ColumnRef(_schema, _name, name);
            _data.Add((reference, new ColumnData(values.ToArray(), nullCount)));

            if (primaryKey)
            {
                _primaryKey = new IndexDef
                {
                    Name = $"pk_{_name}",
                    Columns = [new IndexColumn(name, 1, false)],
                    IsUnique = true,
                    IsPrimaryKey = true
                };
            }
            else if (unique)
            {
                _indexes.Add(new IndexDef
                {
                    Name = $"ux_{_name}_{name}",
                    Columns = [new IndexColumn(name, 1, false)],
                    IsUnique = true
                });
            }

            return this;
        }

        public SyntheticSchema Add()
        {
            var table = new TableDef
            {
                Name = new QualifiedTableName(_schema, _name),
                Kind = TableKind.Table,
                Columns = _columns,
                RowCountEstimate = _rowCount,
                PrimaryKey = _primaryKey,
                Indexes = _indexes
            };

            _owner.Add(table, _data);
            return _owner;
        }
    }
}

/// <summary>Valores no nulos de una columna (con posibles repeticiones) y su conteo de nulos.</summary>
internal sealed record ColumnData(IReadOnlyList<string> Values, int NullCount)
{
    public long ObservedRows => Values.Count + NullCount;
}

/// <summary>
/// Sampler en memoria: sustituye a la infraestructura de muestreo (aún no implementada) para poder
/// testear el motor de forma aislada con datasets sintéticos, exactamente el caso de uso de la
/// <see cref="IColumnSamplerFactory"/> inyectada (§4.2c revisión v2).
/// </summary>
public sealed class InMemoryColumnSampler : IColumnSampler, IColumnSamplerFactory
{
    private readonly IReadOnlyDictionary<ColumnRef, ColumnData> _data;

    public int SampleCallCount { get; private set; }

    internal InMemoryColumnSampler(IReadOnlyDictionary<ColumnRef, ColumnData> data) => _data = data;

    public IColumnSampler Create(SchemaSnapshot snapshot) => this;

    public Task<ColumnValueSample> SampleAsync(SampleRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SampleCallCount++;

        if (!_data.TryGetValue(request.Column, out var data))
        {
            return Task.FromResult(ColumnValueSample.Empty(request.Column, request.Tier));
        }

        var distinct = data.Values.Distinct(StringComparer.Ordinal).ToArray();
        var lowPower = request.Tier == SamplingTier.ParentDegraded;
        var provenance = new SampleProvenance(
            request.Tier, data.ObservedRows, data.NullCount / (double)Math.Max(1, data.ObservedRows),
            LowPower: lowPower);

        return Task.FromResult(new ColumnValueSample(
            request.Column, distinct, data.ObservedRows, data.NullCount, provenance));
    }
}
