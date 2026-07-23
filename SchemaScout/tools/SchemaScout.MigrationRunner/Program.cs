using SchemaScout.Infrastructure.Persistence.Migrations;

// =================================================================================================
// Aplica db/metadata-store.sql (vía DbUp, empotrado en SchemaScout.Infrastructure.Persistence) al
// metadata store. Crea la base si no existe. Idempotente: los scripts ya aplicados no se repiten.
// =================================================================================================

var connectionString = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
    ?? Environment.GetEnvironmentVariable("SCHEMASCOUT_METADATA_CONNECTION");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine(
        """
        Uso:
          dotnet run --project tools/SchemaScout.MigrationRunner -- "<connection string>"

        La cadena de conexión también puede venir de la variable de entorno
        SCHEMASCOUT_METADATA_CONNECTION.
        """);
    return 1;
}

try
{
    DatabaseMigrator.Migrate(connectionString);
    Console.WriteLine("Metadata store al día.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Migración fallida: {ex.Message}");
    return 1;
}
