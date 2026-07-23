using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.TypeMapping;

/// <summary>
/// Normalización de tipos de SQL Server 2016+. Los nombres corresponden a
/// <c>sys.types.name</c> / <c>information_schema.columns.data_type</c>.
/// </summary>
public sealed class SqlServerTypeMapper : TypeMapperBase
{
    private const string DeprecatedLobNote =
        "Tipo obsoleto desde SQL Server 2005 (sustituido por (n)varchar(max)/varbinary(max)); se normaliza igual que su reemplazo.";

    private const string SpatialNote =
        "Tipo CLR espacial: representación binaria con SRID; enmascararla produce valores no representables. Exige Redact o regla dedicada.";

    private static readonly TypeMappingEntry[] Table =
    [
        // --- Numéricos exactos ---
        new("bigint",   CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int",      CanonicalDataType.Integer, MappingPolicy.Exact),
        new("smallint", CanonicalDataType.Integer, MappingPolicy.Exact),
        new("tinyint",  CanonicalDataType.Integer, MappingPolicy.Exact),
        new("decimal",  CanonicalDataType.Decimal, MappingPolicy.Exact),
        new("numeric",  CanonicalDataType.Decimal, MappingPolicy.Exact),

        // --- Monetarios ---
        new("money", CanonicalDataType.Decimal, MappingPolicy.LossyDocumented,
            "MONEY tiene escala fija de 4 y acepta símbolos de moneda en entrada; se normaliza a Decimal(19,4) " +
            "y el encoder canónico emite el decimal sin símbolo ni separadores de millar."),
        new("smallmoney", CanonicalDataType.Decimal, MappingPolicy.LossyDocumented,
            "SMALLMONEY tiene escala fija de 4 y rango propio; se normaliza a Decimal(10,4) sin símbolo."),

        // --- Numéricos aproximados ---
        new("float", CanonicalDataType.Float, MappingPolicy.LossyDocumented,
            "Punto flotante binario: la representación textual no es estable. No apto para dominio de identidad."),
        new("real",  CanonicalDataType.Float, MappingPolicy.LossyDocumented,
            "Punto flotante binario de 24 bits: la representación textual no es estable. No apto para dominio de identidad."),

        // --- Booleano ---
        new("bit", CanonicalDataType.Boolean, MappingPolicy.Exact),

        // --- Texto ---
        new("char",  CanonicalDataType.Text, MappingPolicy.LossyDocumented,
            "CHAR rellena con espacios a la derecha: el encoder canónico debe hacer trim o el determinismo se rompe."),
        new("nchar", CanonicalDataType.Text, MappingPolicy.LossyDocumented,
            "NCHAR rellena con espacios a la derecha: el encoder canónico debe hacer trim o el determinismo se rompe."),
        new("varchar",  CanonicalDataType.Text, MappingPolicy.Exact),
        new("nvarchar", CanonicalDataType.Text, MappingPolicy.Exact),
        new("text",     CanonicalDataType.Text, MappingPolicy.LossyDocumented, DeprecatedLobNote),
        new("ntext",    CanonicalDataType.Text, MappingPolicy.LossyDocumented, DeprecatedLobNote),
        new("sysname",  CanonicalDataType.Text, MappingPolicy.Exact),

        // --- Binarios ---
        new("binary",    CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contenido opaco: no admite FPE. Exige Redact o token determinista."),
        new("varbinary", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contenido opaco: no admite FPE. Exige Redact o token determinista."),
        new("image",     CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule, DeprecatedLobNote),

        // --- Temporales ---
        new("date",           CanonicalDataType.Date,           MappingPolicy.Exact),
        new("time",           CanonicalDataType.Time,           MappingPolicy.Exact),
        new("datetime2",      CanonicalDataType.DateTime,       MappingPolicy.Exact),
        new("datetimeoffset", CanonicalDataType.DateTimeOffset, MappingPolicy.Exact),
        new("datetime",       CanonicalDataType.DateTime,       MappingPolicy.LossyDocumented,
            "DATETIME redondea a incrementos de 3,33 ms: un round-trip por el canónico puede no ser idéntico."),
        new("smalldatetime",  CanonicalDataType.DateTime,       MappingPolicy.LossyDocumented,
            "SMALLDATETIME tiene precisión de minuto y redondea los segundos."),

        // --- Identificadores ---
        new("uniqueidentifier", CanonicalDataType.Uuid, MappingPolicy.Exact),

        // --- Estructurados ---
        new("xml", CanonicalDataType.Xml, MappingPolicy.RequiresExplicitMaskingRule,
            "Documento estructurado (posiblemente con schema collection asociada): enmascarar la cadena " +
            "destruye el XML. Exige regla por nodo o Redact."),

        // --- Espaciales ---
        new("geometry",  CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("geography", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),

        // --- Generados por el motor ---
        new("timestamp", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "En SQL Server TIMESTAMP es sinónimo de ROWVERSION (contador binario), no un tipo temporal. " +
            "Lo genera el motor: no debe enmascararse ni insertarse en el destino."),
        new("rowversion", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contador binario generado por el motor: no debe enmascararse ni insertarse en el destino."),

        // --- Sin equivalente canónico ---
        new("sql_variant", CanonicalDataType.Unsupported, MappingPolicy.Unsupported,
            "El tipo real varía por fila: no existe tipo canónico ni dominio de valores estable. Exige Redact."),
        new("hierarchyid", CanonicalDataType.Unsupported, MappingPolicy.Unsupported,
            "Tipo CLR cuya representación codifica una posición en el árbol: enmascararlo rompe el orden jerárquico.")
    ];

    private static readonly string[] EngineGeneratedTypes = ["timestamp", "rowversion"];

    public SqlServerTypeMapper() : base(Table) { }

    public override DatabaseEngine Engine => DatabaseEngine.SqlServer;

    protected override TypeDescriptor Refine(NativeTypeSpec native, TypeMappingEntry entry, TypeDescriptor descriptor)
    {
        descriptor = WithFacets(descriptor, f => f with
        {
            IsCaseInsensitive = IsCaseInsensitiveCollation(native.CollationName),
            // sys.columns reporta max_length = -1 para las variantes (max), y los tipos LOB
            // obsoletos tampoco tienen longitud acotada.
            IsUnboundedLength = native.MaxLength == -1 || entry.NativeTypeName is "text" or "ntext" or "image",
            IsEngineGenerated = EngineGeneratedTypes.Contains(entry.NativeTypeName, StringComparer.Ordinal),
            UnderlyingNativeType = entry.NativeTypeName == "sysname" ? "nvarchar(128)" : f.UnderlyingNativeType
        });

        if (entry.NativeTypeName is "money" or "smallmoney")
        {
            descriptor = descriptor with
            {
                Scale = 4,
                Precision = descriptor.Precision ?? (entry.NativeTypeName == "money" ? 19 : 10),
                Facets = descriptor.Facets with { IsMonetary = true, FixedScale = 4 }
            };
        }

        if (descriptor.Facets.IsUnboundedLength)
        {
            descriptor = descriptor with { MaxLength = null };
        }

        return descriptor;
    }

    private static bool IsCaseInsensitiveCollation(string? collation) =>
        collation?.Contains("_CI", StringComparison.OrdinalIgnoreCase) == true;
}
