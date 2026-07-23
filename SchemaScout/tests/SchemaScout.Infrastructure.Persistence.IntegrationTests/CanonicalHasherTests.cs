using SchemaScout.Domain.Model;
using SchemaScout.Domain.TypeSystem;
using SchemaScout.Infrastructure.Persistence;
using Xunit;

namespace SchemaScout.Infrastructure.Persistence.IntegrationTests;

/// <summary>
/// Prueban ADR-001 directamente (sin Docker): el hash canónico excluye el nombre propio del
/// objeto pero sí refleja cualquier cambio estructural.
/// </summary>
public sealed class CanonicalHasherTests
{
    [Fact]
    public void HashColumn_is_deterministic()
    {
        var a = Column("email", CanonicalDataType.Text, maxLength: 255);
        var b = Column("email", CanonicalDataType.Text, maxLength: 255);

        Assert.Equal(CanonicalHasher.HashColumn(a), CanonicalHasher.HashColumn(b));
    }

    [Fact]
    public void HashColumn_excludes_the_column_name()
    {
        var a = Column("email", CanonicalDataType.Text, maxLength: 255);
        var b = Column("correo", CanonicalDataType.Text, maxLength: 255);

        // Distinto nombre, misma estructura: mismo hash — habilita la detección de renombres.
        Assert.Equal(CanonicalHasher.HashColumn(a), CanonicalHasher.HashColumn(b));
    }

    [Fact]
    public void HashColumn_changes_when_the_type_changes()
    {
        var text = Column("value", CanonicalDataType.Text, maxLength: 255);
        var integer = Column("value", CanonicalDataType.Integer, maxLength: null);

        Assert.NotEqual(CanonicalHasher.HashColumn(text), CanonicalHasher.HashColumn(integer));
    }

    [Fact]
    public void HashColumn_changes_when_the_default_expression_changes()
    {
        var withDefault = Column("status", CanonicalDataType.Text, maxLength: 20) with { DefaultExpression = "'active'" };
        var withoutDefault = Column("status", CanonicalDataType.Text, maxLength: 20);

        Assert.NotEqual(CanonicalHasher.HashColumn(withDefault), CanonicalHasher.HashColumn(withoutDefault));
    }

    [Fact]
    public void HashTable_excludes_the_table_name_but_reflects_column_structure()
    {
        var column = Column("id", CanonicalDataType.Integer, maxLength: null);
        var columnHashes = new Dictionary<string, byte[]> { [column.Name] = CanonicalHasher.HashColumn(column) };

        var customers = Table("customers", column);
        var clientes = Table("clientes", column);

        Assert.Equal(CanonicalHasher.HashTable(customers, columnHashes), CanonicalHasher.HashTable(clientes, columnHashes));
    }

    [Fact]
    public void HashTable_changes_when_the_primary_key_changes()
    {
        var column = Column("id", CanonicalDataType.Integer, maxLength: null);
        var columnHashes = new Dictionary<string, byte[]> { [column.Name] = CanonicalHasher.HashColumn(column) };

        var withoutPk = Table("customers", column);
        var withPk = withoutPk with
        {
            PrimaryKey = new IndexDef
            {
                Name = "pk_customers",
                IsPrimaryKey = true,
                IsUnique = true,
                Columns = [new IndexColumn("id", 1, false)]
            }
        };

        Assert.NotEqual(CanonicalHasher.HashTable(withoutPk, columnHashes), CanonicalHasher.HashTable(withPk, columnHashes));
    }

    private static ColumnDef Column(string name, CanonicalDataType type, int? maxLength) => new()
    {
        Name = name,
        Ordinal = 1,
        Type = new TypeDescriptor
        {
            CanonicalType = type,
            Native = new NativeTypeSpec { TypeName = type.ToString().ToLowerInvariant() },
            Policy = MappingPolicy.Exact,
            MaxLength = maxLength,
            IsNullable = true
        }
    };

    private static TableDef Table(string name, params ColumnDef[] columns) => new()
    {
        Name = new QualifiedTableName("public", name),
        Kind = TableKind.Table,
        Columns = columns
    };
}
