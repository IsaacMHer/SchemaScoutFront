using Npgsql;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Construye el <see cref="NpgsqlDataSource"/> del metadata store PROPIO de SchemaScout — nunca
/// de una base del cliente, eso resuelve <c>ISecretStore</c>. Pensado como singleton de proceso:
/// un único pool para todos los repositorios.
/// </summary>
public static class NpgsqlDataSourceFactory
{
    public static NpgsqlDataSource Create(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new NpgsqlDataSourceBuilder(connectionString).Build();
    }
}
