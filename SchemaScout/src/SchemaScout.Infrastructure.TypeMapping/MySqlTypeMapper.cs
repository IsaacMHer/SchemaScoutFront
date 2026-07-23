using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.TypeMapping;

/// <summary>
/// Normalización de tipos de MySQL 5.7 / 8.x. Los nombres corresponden a
/// <c>information_schema.columns.data_type</c> (sin longitud ni modificadores).
/// </summary>
public sealed class MySqlTypeMapper : TypeMapperBase
{
    private static readonly TypeMappingEntry[] Table =
    [
        // --- Numéricos exactos ---
        new("tinyint",    CanonicalDataType.Integer, MappingPolicy.Exact),
        new("smallint",   CanonicalDataType.Integer, MappingPolicy.Exact),
        new("mediumint",  CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int",        CanonicalDataType.Integer, MappingPolicy.Exact),
        new("integer",    CanonicalDataType.Integer, MappingPolicy.Exact),
        new("bigint",     CanonicalDataType.Integer, MappingPolicy.Exact),
        new("decimal",    CanonicalDataType.Decimal, MappingPolicy.Exact),
        new("numeric",    CanonicalDataType.Decimal, MappingPolicy.Exact),
        new("dec",        CanonicalDataType.Decimal, MappingPolicy.Exact),
        new("fixed",      CanonicalDataType.Decimal, MappingPolicy.Exact),

        // --- Numéricos aproximados ---
        new("float",  CanonicalDataType.Float, MappingPolicy.LossyDocumented,
            "Punto flotante binario: la representación textual no es estable entre motores. No apto para dominio de identidad."),
        new("double", CanonicalDataType.Float, MappingPolicy.LossyDocumented,
            "Punto flotante binario: la representación textual no es estable entre motores. No apto para dominio de identidad."),
        new("real",   CanonicalDataType.Float, MappingPolicy.LossyDocumented,
            "Alias de double (o de float con REAL_AS_FLOAT). Punto flotante: no apto para dominio de identidad."),

        // --- Booleano y bits ---
        new("boolean", CanonicalDataType.Boolean, MappingPolicy.Exact),
        new("bool",    CanonicalDataType.Boolean, MappingPolicy.Exact),
        new("bit",     CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule,
            "Cadena de bits sin representación textual canónica; exige regla explícita."),

        // --- Texto ---
        new("char",       CanonicalDataType.Text, MappingPolicy.LossyDocumented,
            "CHAR rellena con espacios a la derecha: el encoder canónico debe hacer trim o el determinismo se rompe."),
        new("varchar",    CanonicalDataType.Text, MappingPolicy.Exact),
        new("tinytext",   CanonicalDataType.Text, MappingPolicy.Exact),
        new("text",       CanonicalDataType.Text, MappingPolicy.Exact),
        new("mediumtext", CanonicalDataType.Text, MappingPolicy.Exact),
        new("longtext",   CanonicalDataType.Text, MappingPolicy.Exact),

        // --- Binarios ---
        new("binary",     CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contenido opaco: no admite FPE. Exige Redact o token determinista."),
        new("varbinary",  CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contenido opaco: no admite FPE. Exige Redact o token determinista."),
        new("tinyblob",   CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "BLOB: contenido opaco y potencialmente grande. Exige regla explícita; excluido del muestreo."),
        new("blob",       CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "BLOB: contenido opaco y potencialmente grande. Exige regla explícita; excluido del muestreo."),
        new("mediumblob", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "BLOB: contenido opaco y potencialmente grande. Exige regla explícita; excluido del muestreo."),
        new("longblob",   CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "BLOB: contenido opaco y potencialmente grande. Exige regla explícita; excluido del muestreo."),

        // --- Temporales ---
        new("date",      CanonicalDataType.Date,     MappingPolicy.Exact),
        new("datetime",  CanonicalDataType.DateTime, MappingPolicy.Exact),
        new("time",      CanonicalDataType.Time,     MappingPolicy.LossyDocumented,
            "MySQL TIME admite rango -838:59:59..838:59:59 (duración, no hora del día); el canónico Time no lo cubre entero."),
        new("timestamp", CanonicalDataType.DateTime, MappingPolicy.LossyDocumented,
            "TIMESTAMP se convierte a UTC según time_zone de sesión: el instante leído depende de la sesión de captura."),
        new("year",      CanonicalDataType.Integer,  MappingPolicy.LossyDocumented,
            "YEAR es un entero con semántica y rango propios (1901-2155); se pierde al normalizar a Integer."),

        // --- Dominios finitos ---
        new("enum", CanonicalDataType.Enumeration, MappingPolicy.Exact),
        new("set",  CanonicalDataType.Set, MappingPolicy.LossyDocumented,
            "SET es un subconjunto de miembros serializado como CSV: el masking debe operar sobre el conjunto, no sobre la cadena."),

        // --- Estructurados ---
        new("json", CanonicalDataType.Json, MappingPolicy.RequiresExplicitMaskingRule,
            "Documento estructurado: enmascarar la cadena completa destruye el JSON. Exige regla por campo o Redact."),

        // --- Espaciales ---
        new("geometry",           CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("point",              CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("linestring",         CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("polygon",            CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("multipoint",         CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("multilinestring",    CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("multipolygon",       CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote),
        new("geometrycollection", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, SpatialNote)
    ];

    private const string SpatialNote =
        "Geometría con SRID y validez topológica: enmascararla produce valores no representables. Exige Redact o regla dedicada.";

    private static readonly string[] UnboundedTextOrBinaryTypes =
        ["tinytext", "text", "mediumtext", "longtext", "tinyblob", "blob", "mediumblob", "longblob"];

    public MySqlTypeMapper() : base(Table) { }

    public override DatabaseEngine Engine => DatabaseEngine.MySql;

    /// <summary>Descarta longitud y los modificadores 'unsigned' / 'zerofill' de la declaración.</summary>
    protected override string NormalizeTypeName(string typeName)
    {
        var name = base.NormalizeTypeName(typeName);
        name = name.Replace(" unsigned", string.Empty).Replace(" zerofill", string.Empty);
        return name.Trim();
    }

    protected override TypeDescriptor Refine(NativeTypeSpec native, TypeMappingEntry entry, TypeDescriptor descriptor)
    {
        var isUnsigned = native.IsUnsigned || DeclarationContains(native, "unsigned");

        descriptor = WithFacets(descriptor, f => f with
        {
            IsUnsigned = isUnsigned,
            IsCaseInsensitive = IsCaseInsensitiveCollation(native.CollationName),
            IsUnboundedLength = UnboundedTextOrBinaryTypes.Contains(entry.NativeTypeName, StringComparer.Ordinal),
            EnumMembers = native.EnumMembers
        });

        // BOOL y BOOLEAN son alias de TINYINT(1): sin la declaración cruda no hay forma de
        // distinguirlos, así que la política es tratar tinyint(1) como booleano y decirlo.
        if (entry.NativeTypeName == "tinyint" && DeclarationContains(native, "(1)"))
        {
            return descriptor with
            {
                CanonicalType = CanonicalDataType.Boolean,
                Policy = MappingPolicy.LossyDocumented,
                PolicyNote = "TINYINT(1) es indistinguible de BOOL en MySQL: se normaliza a Boolean. " +
                             "Un TINYINT(1) usado como entero pequeño pierde ese matiz."
            };
        }

        return descriptor;
    }

    private static bool DeclarationContains(NativeTypeSpec native, string fragment) =>
        native.RawDeclaration?.Contains(fragment, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsCaseInsensitiveCollation(string? collation) =>
        collation?.EndsWith("_ci", StringComparison.OrdinalIgnoreCase) == true;
}
