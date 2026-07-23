using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador de <see cref="ISecretStore"/>. La credencial de cada fuente se cifra en reposo con
/// la Data Protection API (<see cref="IDataProtectionProvider"/>) — nunca queda en texto plano
/// en <c>data_source.secret_ref</c>. Distinta de la DPAPI de Windows que usa
/// <c>Infrastructure.Masking/DpapiMasterKeyProvider</c> para la master key de enmascarado: esta
/// es multiplataforma y protege un secreto distinto (credenciales de fuentes del cliente, no la
/// clave de dominio).
/// </summary>
public sealed class DataProtectionSecretStore : ISecretStore
{
    /// <summary>
    /// Cadena de propósito de la Data Protection API: cambia la clave derivada de forma
    /// determinista. Subir la versión invalida (a propósito) los secretos protegidos con la
    /// versión anterior — un cambio explícito, nunca implícito.
    /// </summary>
    public const string Purpose = "SchemaScout.DataSourceSecrets.v1";

    private readonly IDataProtector _protector;
    private readonly IDataSourceRepository _dataSources;

    public DataProtectionSecretStore(IDataProtectionProvider provider, IDataSourceRepository dataSources)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector(Purpose);
        _dataSources = dataSources ?? throw new ArgumentNullException(nameof(dataSources));
    }

    /// <summary>Cifra una credencial para guardarla en <c>data_source.secret_ref</c>. Nunca se persiste en claro.</summary>
    public string Protect(DataSourceCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var json = JsonSerializer.Serialize(credential);
        return _protector.Protect(json);
    }

    public async Task<ResolvedConnection> ResolveAsync(DataSourceRef dataSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        var source = await _dataSources.GetAsync(dataSource.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"La fuente {dataSource.Id} no está registrada.");

        DataSourceCredential credential;
        try
        {
            var json = _protector.Unprotect(source.Secret.Protected);
            credential = JsonSerializer.Deserialize<DataSourceCredential>(json)
                ?? throw new InvalidOperationException("El secreto protegido no contiene una credencial válida.");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // El mensaje nunca incluye el payload protegido ni material de clave.
            throw new InvalidOperationException($"No se pudo descifrar el secreto de la fuente {dataSource.Id}.", ex);
        }

        var connectionString = BuildConnectionString(source.Engine, source.Connection, credential);
        return new ResolvedConnection(source.Engine, connectionString);
    }

    private static string BuildConnectionString(DatabaseEngine engine, ConnectionDescriptor connection, DataSourceCredential credential) =>
        engine switch
        {
            DatabaseEngine.PostgreSql => new NpgsqlConnectionStringBuilder
            {
                Host = connection.Host,
                Port = connection.Port,
                Database = connection.DatabaseName,
                Username = credential.Username,
                Password = credential.Password
            }.ConnectionString,

            DatabaseEngine.SqlServer => new SqlConnectionStringBuilder
            {
                DataSource = $"{connection.Host},{connection.Port}",
                InitialCatalog = connection.DatabaseName,
                UserID = credential.Username,
                Password = credential.Password,
                TrustServerCertificate = true
            }.ConnectionString,

            DatabaseEngine.MySql => new MySqlConnectionStringBuilder
            {
                Server = connection.Host,
                Port = (uint)connection.Port,
                Database = connection.DatabaseName,
                UserID = credential.Username,
                Password = credential.Password
            }.ConnectionString,

            _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null)
        };
}
