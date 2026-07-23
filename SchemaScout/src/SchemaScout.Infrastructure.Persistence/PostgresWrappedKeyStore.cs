using Dapper;
using Npgsql;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Masking;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Adaptador Postgres de <see cref="IWrappedKeyStore"/> sobre <c>crypto_key</c>. La tabla no
/// tiene columnas separadas para nonce/ciphertext/tag como <see cref="WrappedDomainKey"/>: se
/// concatenan en un único blob — Nonce(12) || Ciphertext(32) || Tag(16), 60 bytes — y se separan
/// de vuelta al leer. <c>identity_domain.key_id</c> es el FK a la fila <c>crypto_key</c> vigente
/// de ese dominio, así que <see cref="Find"/> hace join (identity_domain, crypto_key) por
/// (IdentityDomainId, SchemeVersion) — <c>crypto_key</c> en sí no conoce el dominio ni la
/// versión, solo el material.
/// </summary>
public sealed class PostgresWrappedKeyStore(NpgsqlDataSource dataSource) : IWrappedKeyStore
{
    /// <summary>
    /// Síncrono porque <c>IKeyVault.Resolve</c> lo es (camino caliente del enmascarado, §5.1):
    /// bloquea sobre la llamada async. Concesión al contrato existente, no una elección de este
    /// adaptador — se prefiere <see cref="FindAsync"/> en cualquier código nuevo que pueda usarlo.
    /// </summary>
    public WrappedDomainKey? Find(KeyReference reference) =>
        FindAsync(reference, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<WrappedDomainKey?> FindAsync(KeyReference reference, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ck.id AS "KeyId", ck.encrypted_key AS "EncryptedKey",
                   ck.key_check_value AS "KeyCheckValue", ck.status AS "Status"
            FROM identity_domain id
            JOIN crypto_key ck ON ck.id = id.key_id
            WHERE id.id = @IdentityDomainId AND id.scheme_version = @KeyVersion
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<CryptoKeyRow>(
            new CommandDefinition(sql, new { reference.IdentityDomainId, reference.KeyVersion }, cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        // Una clave destruida (DestroyAsync) tiene encrypted_key vacío a propósito: Split()
        // lanzaría por longitud incorrecta. IWrappedKeyStore.Find debe devolver un
        // WrappedDomainKey con IsDestroyed = true (LocalKeyVault lo traduce a
        // KeyUnavailableException), no propagar una excepción de formato.
        if (row.Status == "retired")
        {
            return new WrappedDomainKey
            {
                IdentityDomainId = reference.IdentityDomainId,
                KeyVersion = reference.KeyVersion,
                KeyId = row.KeyId,
                Nonce = [],
                Ciphertext = [],
                Tag = [],
                KeyCheckValue = row.KeyCheckValue,
                IsDestroyed = true
            };
        }

        var (nonce, ciphertext, tag) = WrappedKeyCodec.Split(row.EncryptedKey);

        return new WrappedDomainKey
        {
            IdentityDomainId = reference.IdentityDomainId,
            KeyVersion = reference.KeyVersion,
            KeyId = row.KeyId,
            Nonce = nonce,
            Ciphertext = ciphertext,
            Tag = tag,
            KeyCheckValue = row.KeyCheckValue,
            IsDestroyed = false
        };
    }

    /// <summary>
    /// Inserta la fila <c>crypto_key</c>. No toca <c>identity_domain</c>: engancharla al
    /// <c>key_id</c> nuevo es responsabilidad de quien inserta el dominio (<c>PolicyRepository</c>),
    /// porque el orden de FKs lo exige (<c>identity_domain.key_id</c> es NOT NULL).
    /// </summary>
    public async Task StoreAsync(WrappedDomainKey key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        const string sql = """
            INSERT INTO crypto_key (id, purpose, algorithm, encrypted_key, key_check_value, status)
            VALUES (@Id, 'masking', 'aes256-gcm', @EncryptedKey, @KeyCheckValue, 'active')
            """;

        var encryptedKey = WrappedKeyCodec.Combine(key.Nonce, key.Ciphertext, key.Tag);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new { Id = key.KeyId, EncryptedKey = encryptedKey, key.KeyCheckValue },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// Crypto-shredding (§5.4): destruye el material irreversiblemente. El CHECK de <c>crypto_key.status</c>
    /// solo admite 'active'/'retired' (sin un tercer valor 'destroyed'), así que la destrucción real es
    /// borrar el contenido — <c>encrypted_key</c>/<c>key_check_value</c> quedan vacíos — y marcar 'retired'.
    /// </summary>
    public async Task DestroyAsync(KeyReference reference, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE crypto_key ck
            SET encrypted_key = '\x'::bytea, key_check_value = '\x'::bytea, status = 'retired'
            FROM identity_domain id
            WHERE ck.id = id.key_id AND id.id = @IdentityDomainId AND id.scheme_version = @KeyVersion
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            sql, new { reference.IdentityDomainId, reference.KeyVersion }, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    private sealed class CryptoKeyRow
    {
        public Guid KeyId { get; init; }
        public byte[] EncryptedKey { get; init; } = [];
        public byte[] KeyCheckValue { get; init; } = [];
        public string Status { get; init; } = string.Empty;
    }
}
