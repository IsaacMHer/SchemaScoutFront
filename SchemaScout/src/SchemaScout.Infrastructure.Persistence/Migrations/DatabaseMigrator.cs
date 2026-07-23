using System.Reflection;
using DbUp;
using DbUp.Engine;

namespace SchemaScout.Infrastructure.Persistence.Migrations;

/// <summary>
/// Aplica los scripts de <c>Migrations/Scripts</c> (empotrados en el ensamblado) al metadata
/// store con DbUp: <c>db/metadata-store.sql</c> es la única fuente de verdad del DDL — este
/// runner no reescribe el esquema como código, solo lo despliega en orden y registra qué scripts
/// ya corrieron (tabla <c>SchemaVersions</c>, creada por DbUp).
/// </summary>
public static class DatabaseMigrator
{
    /// <summary>Crea la base si no existe y aplica los scripts pendientes.</summary>
    /// <exception cref="InvalidOperationException">Algún script falló al aplicarse.</exception>
    public static void Migrate(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        EnsureDatabase.For.PostgresqlDatabase(connectionString);

        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(Assembly.GetExecutingAssembly())
            .LogToConsole()
            .Build();

        DatabaseUpgradeResult result = upgrader.PerformUpgrade();

        if (!result.Successful)
        {
            throw new InvalidOperationException(
                $"La migración del metadata store falló en el script '{result.ErrorScript?.Name}'.", result.Error);
        }
    }
}
