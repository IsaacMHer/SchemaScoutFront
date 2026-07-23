using SchemaScout.Domain.Identity;
using SchemaScout.WebApi.Auth;

namespace SchemaScout.WebApi.Modules.Auth;

public sealed record BootstrapAdminRequest(string Username, string Password);

public sealed record LoginRequest(string Username, string Password);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, string Username, string Role)
{
    public static LoginResponse From(AppUser user, IssuedToken token) =>
        new(token.AccessToken, token.ExpiresAt, user.Username, user.Role.ToString());
}

public sealed record CurrentUserResponse(Guid Id, string Username, string Role)
{
    public static CurrentUserResponse From(AppUser user) => new(user.Id, user.Username, user.Role.ToString());
}

public sealed record CreateUserRequest(string Username, string Password, UserRole Role);

public sealed record ChangeUserRoleRequest(UserRole Role);

public sealed record UserResponse(Guid Id, string Username, string Role, bool IsActive, DateTimeOffset CreatedAt)
{
    public static UserResponse From(AppUser user) => new(user.Id, user.Username, user.Role.ToString(), user.IsActive, user.CreatedAt);
}
