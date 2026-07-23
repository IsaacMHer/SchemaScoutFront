using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.TypeMapping;

/// <summary>
/// Normalización de tipos de PostgreSQL 12+. La tabla acepta tanto los nombres internos de
/// <c>pg_type</c> (int4, timestamptz, _int4) como los de <c>information_schema</c>
/// ('integer', 'timestamp with time zone', 'ARRAY'), porque ambos aparecen según la consulta
/// de catálogo que use el introspector.
/// </summary>
public sealed class PostgreSqlTypeMapper : TypeMapperBase
{
    private const string GeometricNote =
        "Tipo geométrico nativo: la representación textual codifica coordenadas; enmascararla produce valores no válidos. Exige Redact o regla dedicada.";

    private const string RangeNote =
        "Rango con límites y exclusividad: enmascarar la cadena rompe la relación orden/inclusión. Exige regla dedicada; excluido de la inferencia.";

    private const string NetworkNote =
        "Dirección de red con formato estructurado y máscara: exige regla dedicada que preserve la validez del formato.";

    private static readonly TypeMappingEntry[] Table =
    [
        // --- Numéricos exactos ---
        new("smallint", CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int2",     CanonicalDataType.Integer, MappingPolicy.Exact),
        new("integer",  CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int",      CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int4",     CanonicalDataType.Integer, MappingPolicy.Exact),
        new("bigint",   CanonicalDataType.Integer, MappingPolicy.Exact),
        new("int8",     CanonicalDataType.Integer, MappingPolicy.Exact),
        new("decimal",  CanonicalDataType.Decimal, MappingPolicy.Exact),
        new("numeric",  CanonicalDataType.Decimal, MappingPolicy.Exact),

        // --- Numéricos aproximados ---
        new("real",             CanonicalDataType.Float, MappingPolicy.LossyDocumented, FloatNote),
        new("float4",           CanonicalDataType.Float, MappingPolicy.LossyDocumented, FloatNote),
        new("double precision", CanonicalDataType.Float, MappingPolicy.LossyDocumented, FloatNote),
        new("float8",           CanonicalDataType.Float, MappingPolicy.LossyDocumented, FloatNote),

        // --- Monetario ---
        new("money", CanonicalDataType.Decimal, MappingPolicy.LossyDocumented,
            "La escala y el formato de salida de MONEY dependen de lc_monetary de la sesión: el valor leído " +
            "no es portable. Se normaliza a Decimal y el encoder canónico emite el decimal sin símbolo."),

        // --- Booleano ---
        new("boolean", CanonicalDataType.Boolean, MappingPolicy.Exact),
        new("bool",    CanonicalDataType.Boolean, MappingPolicy.Exact),

        // --- Texto ---
        new("character",         CanonicalDataType.Text, MappingPolicy.LossyDocumented, BlankPaddedNote),
        new("bpchar",            CanonicalDataType.Text, MappingPolicy.LossyDocumented, BlankPaddedNote),
        new("char",              CanonicalDataType.Text, MappingPolicy.LossyDocumented, BlankPaddedNote),
        new("character varying", CanonicalDataType.Text, MappingPolicy.Exact),
        new("varchar",           CanonicalDataType.Text, MappingPolicy.Exact),
        new("text",              CanonicalDataType.Text, MappingPolicy.Exact),
        new("name",              CanonicalDataType.Text, MappingPolicy.Exact),
        new("citext",            CanonicalDataType.Text, MappingPolicy.Exact),

        // --- Binario ---
        new("bytea", CanonicalDataType.Binary, MappingPolicy.RequiresExplicitMaskingRule,
            "Contenido opaco: no admite FPE. Exige Redact o token determinista."),

        // --- Temporales ---
        new("date",                        CanonicalDataType.Date,           MappingPolicy.Exact),
        new("time",                        CanonicalDataType.Time,           MappingPolicy.Exact),
        new("time without time zone",      CanonicalDataType.Time,           MappingPolicy.Exact),
        new("timestamp",                   CanonicalDataType.DateTime,       MappingPolicy.Exact),
        new("timestamp without time zone", CanonicalDataType.DateTime,       MappingPolicy.Exact),
        new("timestamptz",                 CanonicalDataType.DateTimeOffset, MappingPolicy.Exact),
        new("timestamp with time zone",    CanonicalDataType.DateTimeOffset, MappingPolicy.Exact),
        new("interval",                    CanonicalDataType.Interval,       MappingPolicy.Exact),
        new("timetz",                      CanonicalDataType.Time,           MappingPolicy.LossyDocumented, TimeTzNote),
        new("time with time zone",         CanonicalDataType.Time,           MappingPolicy.LossyDocumented, TimeTzNote),

        // --- Identificadores ---
        new("uuid", CanonicalDataType.Uuid, MappingPolicy.Exact),

        // --- Estructurados ---
        new("json",  CanonicalDataType.Json, MappingPolicy.RequiresExplicitMaskingRule, JsonNote),
        new("jsonb", CanonicalDataType.Json, MappingPolicy.RequiresExplicitMaskingRule, JsonNote),
        new("xml",   CanonicalDataType.Xml,  MappingPolicy.RequiresExplicitMaskingRule,
            "Documento estructurado: enmascarar la cadena completa destruye el XML. Exige regla por nodo o Redact."),

        // --- Red ---
        new("inet",     CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule, NetworkNote),
        new("cidr",     CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule, NetworkNote),
        new("macaddr",  CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule, NetworkNote),
        new("macaddr8", CanonicalDataType.Network, MappingPolicy.RequiresExplicitMaskingRule, NetworkNote),

        // --- Bits ---
        new("bit",         CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule, BitNote),
        new("bit varying", CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule, BitNote),
        new("varbit",      CanonicalDataType.BitString, MappingPolicy.RequiresExplicitMaskingRule, BitNote),

        // --- Geométricos nativos y PostGIS ---
        new("point",     CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("line",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("lseg",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("box",       CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("path",      CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("polygon",   CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("circle",    CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("geometry",  CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),
        new("geography", CanonicalDataType.Spatial, MappingPolicy.RequiresExplicitMaskingRule, GeometricNote),

        // --- Rangos ---
        new("int4range",  CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),
        new("int8range",  CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),
        new("numrange",   CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),
        new("tsrange",    CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),
        new("tstzrange",  CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),
        new("daterange",  CanonicalDataType.Range, MappingPolicy.RequiresExplicitMaskingRule, RangeNote),

        // --- Colecciones y compuestos ---
        new("array", CanonicalDataType.Array, MappingPolicy.RequiresExplicitMaskingRule,
            "Colección: el masking opera por elemento con el dominio de identidad del elemento. " +
            "Excluido de la inferencia de relaciones en v1 (architecture.md §8)."),
        new("record", CanonicalDataType.Composite, MappingPolicy.RequiresExplicitMaskingRule, CompositeNote),
        new("user-defined", CanonicalDataType.Composite, MappingPolicy.RequiresExplicitMaskingRule, CompositeNote),

        // --- Identificadores del sistema ---
        new("oid", CanonicalDataType.Integer, MappingPolicy.LossyDocumented, SystemIdNote),
        new("xid", CanonicalDataType.Integer, MappingPolicy.LossyDocumented, SystemIdNote),

        // --- Sin equivalente canónico ---
        new("tsvector", CanonicalDataType.Unsupported, MappingPolicy.Unsupported, DerivedSearchNote),
        new("tsquery",  CanonicalDataType.Unsupported, MappingPolicy.Unsupported, DerivedSearchNote)
    ];

    private const string FloatNote =
        "Punto flotante binario: la representación textual no es estable. No apto para dominio de identidad.";

    private const string BlankPaddedNote =
        "CHARACTER rellena con espacios a la derecha: el encoder canónico debe hacer trim o el determinismo se rompe.";

    private const string TimeTzNote =
        "TIMETZ almacena un offset sin fecha (desaconsejado por la propia documentación de PostgreSQL): el offset se pierde al normalizar a Time.";

    private const string JsonNote =
        "Documento estructurado: enmascarar la cadena completa destruye el JSON. Exige regla por campo o Redact.";

    private const string BitNote =
        "Cadena de bits sin representación textual canónica; exige regla explícita.";

    private const string CompositeNote =
        "Tipo compuesto definido por el usuario: sin dominio de valores plano. Exige descomponer por atributo o Redact.";

    private const string SystemIdNote =
        "Identificador interno del motor: no es un dato de negocio y no debe enmascararse ni insertarse en el destino.";

    private const string DerivedSearchNote =
        "Valor derivado de otras columnas (índice de búsqueda de texto): enmascararlo lo desincroniza del origen. " +
        "Debe regenerarse en el destino, no copiarse.";

    private static readonly string[] SystemIdentifierTypes = ["oid", "xid"];

    public PostgreSqlTypeMapper() : base(Table) { }

    public override DatabaseEngine Engine => DatabaseEngine.PostgreSql;

    /// <summary>
    /// Resuelve lo que la tabla no cubre por nombre: arrays en notación de pg_type (<c>_int4</c>)
    /// y dominios de usuario, que se normalizan por su tipo base.
    /// </summary>
    protected override TypeDescriptor? ResolveUnknown(NativeTypeSpec native, string normalizedName)
    {
        if (normalizedName.StartsWith('_') && normalizedName.Length > 1)
        {
            return BuildArrayDescriptor(native, normalizedName[1..]);
        }

        // Los enums de usuario llegan desde pg_catalog con su propio typname (no como
        // 'USER-DEFINED', que es la forma de information_schema): la señal es que el catálogo
        // trajo los miembros declarados.
        if (native.EnumMembers.Count > 0)
        {
            return new TypeDescriptor
            {
                CanonicalType = CanonicalDataType.Enumeration,
                Native = native,
                Policy = MappingPolicy.Exact,
                IsNullable = native.IsNullable,
                Facets = new TypeFacets
                {
                    EnumMembers = native.EnumMembers,
                    CollationName = native.CollationName
                }
            };
        }

        if (!string.IsNullOrWhiteSpace(native.UnderlyingTypeName))
        {
            var basis = Map(new NativeTypeSpec
            {
                TypeName = native.UnderlyingTypeName,
                IsNullable = native.IsNullable,
                MaxLength = native.MaxLength,
                Precision = native.Precision,
                Scale = native.Scale,
                CollationName = native.CollationName
            });

            return basis with
            {
                Native = native,
                PolicyNote = $"Dominio de usuario '{native.TypeName}' normalizado por su tipo base " +
                             $"'{native.UnderlyingTypeName}'. Las restricciones CHECK del dominio no se " +
                             "reflejan en el canónico: el valor enmascarado puede violarlas." +
                             (basis.PolicyNote is null ? string.Empty : $" [Base] {basis.PolicyNote}"),
                Policy = basis.Policy == MappingPolicy.Exact ? MappingPolicy.LossyDocumented : basis.Policy,
                Facets = basis.Facets with { UnderlyingNativeType = native.UnderlyingTypeName }
            };
        }

        return null;
    }

    protected override TypeDescriptor Refine(NativeTypeSpec native, TypeMappingEntry entry, TypeDescriptor descriptor)
    {
        descriptor = WithFacets(descriptor, f => f with
        {
            IsCaseInsensitive = entry.NativeTypeName == "citext" || IsCaseInsensitiveCollation(native.CollationName),
            IsUnboundedLength = entry.NativeTypeName == "text" || (IsVariableLengthText(entry) && native.MaxLength is null),
            IsEngineGenerated = SystemIdentifierTypes.Contains(entry.NativeTypeName, StringComparer.Ordinal),
            EnumMembers = native.EnumMembers
        });

        if (entry.NativeTypeName == "money")
        {
            descriptor = descriptor with { Facets = descriptor.Facets with { IsMonetary = true } };
        }

        if (entry.NativeTypeName == "array" && !string.IsNullOrWhiteSpace(native.ElementTypeName))
        {
            return BuildArrayDescriptor(native, native.ElementTypeName);
        }

        // Un tipo definido por el usuario con miembros declarados es un enum de PostgreSQL;
        // sin miembros, es un compuesto y se queda como tal.
        if (entry.NativeTypeName == "user-defined" && native.EnumMembers.Count > 0)
        {
            return descriptor with
            {
                CanonicalType = CanonicalDataType.Enumeration,
                Policy = MappingPolicy.Exact,
                PolicyNote = null
            };
        }

        return descriptor;
    }

    private TypeDescriptor BuildArrayDescriptor(NativeTypeSpec native, string elementTypeName)
    {
        var element = Map(new NativeTypeSpec { TypeName = elementTypeName, IsNullable = true });
        var arrayEntry = Table.Single(e => e.NativeTypeName == "array");

        return new TypeDescriptor
        {
            CanonicalType = CanonicalDataType.Array,
            Native = native,
            Policy = MappingPolicy.RequiresExplicitMaskingRule,
            PolicyNote = arrayEntry.Note,
            IsNullable = native.IsNullable,
            MaxLength = native.MaxLength,
            Facets = new TypeFacets
            {
                ArrayElementType = element.CanonicalType,
                ArrayElementNativeType = elementTypeName,
                CollationName = native.CollationName,
                IsCaseInsensitive = IsCaseInsensitiveCollation(native.CollationName)
            }
        };
    }

    private static bool IsVariableLengthText(TypeMappingEntry entry) =>
        entry.NativeTypeName is "varchar" or "character varying";

    private static bool IsCaseInsensitiveCollation(string? collation) =>
        collation is not null &&
        (collation.Contains("_ci", StringComparison.OrdinalIgnoreCase) ||
         collation.EndsWith("-ci", StringComparison.OrdinalIgnoreCase));
}
