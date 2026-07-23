using Dapper;
using Npgsql;
using SchemaScout.Domain;
using SchemaScout.Domain.Identity;
using SchemaScout.Domain.Ports;

namespace SchemaScout.Infrastructure.Persistence;

/// <summary>Adaptador Dapper de <see cref="IUserRepository"/> sobre la tabla <c>app_user</c>.</summary>
public sealed class UserRepository(NpgsqlDataSource dataSource) : IUserRepository
{
    private const string SelectColumns = """
        id AS "Id", username AS "Username", password_hash AS "PasswordHash", role AS "Role",
        is_active AS "IsActive", created_at AS "CreatedAt"
        """;

    public async Task AddAsync(AppUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        const string sql = """
            INSERT INTO app_user (id, username, password_hash, role, is_active, created_at)
            VALUES (@Id, @Username, @PasswordHash, @Role, @IsActive, @CreatedAt)
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(user), cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainConflictException($"Ya existe un usuario con el username '{user.Username}'.", ex);
        }
    }

    public async Task SaveAsync(AppUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        const string sql = """
            UPDATE app_user SET password_hash = @PasswordHash, role = @Role, is_active = @IsActive
            WHERE id = @Id
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.ExecuteAsync(new CommandDefinition(sql, ToParameters(user), cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        if (rows == 0)
        {
            throw new KeyNotFoundException($"El usuario {user.Id} no está registrado.");
        }
    }

    public async Task<AppUser?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM app_user WHERE id = @Id";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<UserRow>(
            new CommandDefinition(sql, new { Id = id }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<AppUser?> FindByUsernameAsync(string username, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        var sql = $"SELECT {SelectColumns} FROM app_user WHERE username = @Username";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<UserRow>(
            new CommandDefinition(sql, new { Username = username }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : Rehydrate(row);
    }

    public async Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken cancellationToken = default)
    {
        var sql = $"SELECT {SelectColumns} FROM app_user ORDER BY username";

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<UserRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(Rehydrate).ToList();
    }

    public async Task<bool> AnyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<bool>(
            new CommandDefinition("SELECT EXISTS(SELECT 1 FROM app_user)", cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    private static object ToParameters(AppUser user) => new
    {
        user.Id,
        user.Username,
        user.PasswordHash,
        Role = ToRoleString(user.Role),
        user.IsActive,
        user.CreatedAt
    };

    private static AppUser Rehydrate(UserRow row) =>
        AppUser.Rehydrate(row.Id, row.Username, row.PasswordHash, ToRole(row.Role), row.IsActive, row.CreatedAt);

    private static string ToRoleString(UserRole role) => role switch
    {
        UserRole.Admin => "admin",
        UserRole.Analyst => "analyst",
        UserRole.ReadOnly => "readonly",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null)
    };

    private static UserRole ToRole(string role) => role switch
    {
        "admin" => UserRole.Admin,
        "analyst" => UserRole.Analyst,
        "readonly" => UserRole.ReadOnly,
        _ => throw new InvalidOperationException($"role desconocido en app_user: '{role}'.")
    };

    private sealed class UserRow
    {
        public Guid Id { get; init; }
        public string Username { get; init; } = string.Empty;
        public string PasswordHash { get; init; } = string.Empty;
        public string Role { get; init; } = string.Empty;
        public bool IsActive { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
    }
}
