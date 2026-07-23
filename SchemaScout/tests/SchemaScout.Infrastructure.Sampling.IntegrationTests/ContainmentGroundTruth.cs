using System.Data.Common;

namespace SchemaScout.Infrastructure.Sampling.IntegrationTests;

/// <summary>
/// Containment/Jaccard reales, calculados con SQL directo (no muestreado) sobre el seed completo —
/// la base de comparación contra la que se valida la estimación del sampler bajo prueba. ANSI SQL
/// puro (COUNT DISTINCT + EXISTS): funciona igual en los tres motores.
/// </summary>
internal static class ContainmentGroundTruth
{
    public static (long ChildDistinct, long ParentDistinct, long Intersection) Compute(
        DbConnection connection, string childTable, string childColumn, string parentTable, string parentColumn)
    {
        var childDistinct = Scalar(connection,
            $"SELECT COUNT(DISTINCT {childColumn}) FROM {childTable} WHERE {childColumn} IS NOT NULL");

        var parentDistinct = Scalar(connection,
            $"SELECT COUNT(DISTINCT {parentColumn}) FROM {parentTable} WHERE {parentColumn} IS NOT NULL");

        var intersection = Scalar(connection, $"""
            SELECT COUNT(DISTINCT c.{childColumn}) FROM {childTable} c
            WHERE c.{childColumn} IS NOT NULL
              AND EXISTS (SELECT 1 FROM {parentTable} p WHERE p.{parentColumn} = c.{childColumn})
            """);

        return (childDistinct, parentDistinct, intersection);
    }

    private static long Scalar(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 60;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
