using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.MaskedTargets;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador de <see cref="IMaskedTargetSecretStore"/> (ADR-014 §A). Puerto DISTINTO de
/// <see cref="ISecretStore"/> a propósito, aunque la mecánica de protección sea la misma
/// (Data Protection API): el compilador nunca deja resolver un <c>MaskedTargetRef</c> donde se
/// espera un <c>DataSourceRef"</c> ni viceversa — mitigación estructural #1 de ADR-014.
/// </summary>
public sealed class MaskedTargetSecretStore : IMaskedTargetSecretStore
{
    /// <summary>Propósito DISTINTO del de <see cref="DataProtectionSecretStore.Purpose"/>: aunque cifren con la misma API, las claves derivadas nunca se cruzan.</summary>
    public const string Purpose = "SchemaScout.MaskedTargetSecrets.v1";

    private readonly IDataProtector _protector;
    private readonly IMaskedTargetRepository _targets;

    public MaskedTargetSecretStore(IDataProtectionProvider provider, IMaskedTargetRepository targets)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector(Purpose);
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
    }

    /// <summary>Cifra una credencial para guardarla en <c>masked_target.secret_ref</c>. Nunca se persiste en claro.</summary>
    public string Protect(DataSourceCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var json = JsonSerializer.Serialize(credential);
        return _protector.Protect(json);
    }

    public async Task<ResolvedTargetConnection> ResolveAsync(MaskedTargetRef target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        var registered = await _targets.GetAsync(target.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"El destino {target.Id} no está registrado.");

        DataSourceCredential credential;
        try
        {
            var json = _protector.Unprotect(registered.Secret.Protected);
            credential = JsonSerializer.Deserialize<DataSourceCredential>(json)
                ?? throw new InvalidOperationException("El secreto protegido no contiene una credencial válida.");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new InvalidOperationException($"No se pudo descifrar el secreto del destino {target.Id}.", ex);
        }

        var connectionString = BuildConnectionString(registered.Engine, registered.Connection, credential);
        return new ResolvedTargetConnection(registered.Engine, connectionString);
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
