using System.Security.Cryptography;
using System.Text;
using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Hash canónico por objeto (ADR-001): excluye el nombre propio del objeto, así un renombre puro
/// conserva el hash y es detectable por <c>SchemaDiffService</c> (§7 arquitectura). Vive en la
/// capa de persistencia porque nada en el dominio modela hoy el concepto de hash — es una
/// necesidad de la representación en base de datos (detección de renombres vía SQL join), no una
/// invariante que <see cref="SchemaSnapshot"/> proteja en memoria.
/// </summary>
internal static class CanonicalHasher
{
    // Separadores de control (no imprimibles, códigos ASCII US/RS): no pueden aparecer en un
    // nombre de tipo, tipo nativo o expresión de default, así que el join es inyectivo sin
    // necesidad de escapar nada. Se construyen desde el código en vez de un literal de char para
    // que queden inequívocos en el fuente.
    private static readonly string FieldSeparator = Convert.ToChar(31).ToString();
    private static readonly string RecordSeparator = Convert.ToChar(30).ToString();

    /// <summary>Hash de la definición de columna: tipo, facetas, nullability, default — sin el nombre.</summary>
    public static byte[] HashColumn(ColumnDef column)
    {
        var type = column.Type;
        var canonical = string.Join(FieldSeparator,
            type.CanonicalType.ToString(),
            type.Native.Original,
            type.Policy.ToString(),
            FacetsSignature(type.Facets),
            type.MaxLength?.ToString() ?? string.Empty,
            type.Precision?.ToString() ?? string.Empty,
            type.Scale?.ToString() ?? string.Empty,
            type.IsNullable.ToString(),
            column.DefaultExpression ?? string.Empty,
            column.IsAutoIncrement.ToString(),
            column.IsComputed.ToString());

        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>Hash de la estructura de tabla: columnas (tipo + orden + hash) y PK — sin el nombre.</summary>
    public static byte[] HashTable(TableDef table, IReadOnlyDictionary<string, byte[]> columnHashesByName)
    {
        var columnsSignature = string.Join(RecordSeparator,
            table.Columns.OrderBy(c => c.Ordinal).Select(c => Convert.ToHexString(columnHashesByName[c.Name])));

        var pkSignature = table.PrimaryKey is null
            ? string.Empty
            : string.Join(',', table.PrimaryKey.Columns.OrderBy(c => c.Position).Select(c => c.ColumnName));

        var canonical = string.Join(FieldSeparator, table.Kind.ToString(), columnsSignature, pkSignature);
        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }

    /// <summary>
    /// Hash del snapshot completo (<c>schema_snapshot.content_hash</c>). A diferencia de los hashes
    /// por objeto, este SÍ incluye los nombres: no filtra renombres, solo resume "cambió algo".
    /// </summary>
    public static byte[] HashSnapshotContent(IEnumerable<(string QualifiedName, byte[] TableHash)> orderedTables)
    {
        var builder = new StringBuilder();
        foreach (var (name, hash) in orderedTables)
        {
            builder.Append(name).Append(FieldSeparator).Append(Convert.ToHexString(hash)).Append(RecordSeparator);
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    internal static string FacetsSignature(TypeFacets facets) => string.Join(FieldSeparator,
        facets.IsUnsigned.ToString(),
        facets.FixedScale?.ToString() ?? string.Empty,
        facets.IsMonetary.ToString(),
        string.Join(',', facets.EnumMembers),
        facets.ArrayElementType?.ToString() ?? string.Empty,
        facets.ArrayElementNativeType ?? string.Empty,
        facets.IsCaseInsensitive.ToString(),
        facets.CollationName ?? string.Empty,
        facets.IsUnboundedLength.ToString(),
        facets.IsEngineGenerated.ToString(),
        facets.UnderlyingNativeType ?? string.Empty);
}
