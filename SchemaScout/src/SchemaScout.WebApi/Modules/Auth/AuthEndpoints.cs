using System.Security.Claims;
using SchemaScout.Domain.Identity;
using SchemaScout.Domain.Ports;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.Auth;

/// <summary>Login y bootstrap del primer Admin. Sin IdP externo: self-hosted, un solo tenant (§WebApi).</summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/bootstrap", BootstrapAsync)
            .WithValidation<BootstrapAdminRequest>()
            .AllowAnonymous()
            .WithSummary("Crea el primer usuario Admin. Solo funciona si todavía no existe ningún usuario.");

        group.MapPost("/login", LoginAsync)
            .WithValidation<LoginRequest>()
            .AllowAnonymous()
            .WithSummary("Emite un JWT para un usuario activo.");

        group.MapGet("/me", GetCurrentUserAsync)
            .RequireAuthorization(Policies.AnyRole)
            .WithSummary("Identidad del usuario autenticado, tal como viaja en el JWT actual.");

        return app;
    }

    private static async Task<IResult> GetCurrentUserAsync(
        ClaimsPrincipal principal, IUserRepository users, CancellationToken cancellationToken)
    {
        var username = principal.Identity?.Name;
        if (username is null)
        {
            return Results.Unauthorized();
        }

        var user = await users.FindByUsernameAsync(username, cancellationToken).ConfigureAwait(false);
        return user is null ? Results.Unauthorized() : Results.Ok(CurrentUserResponse.From(user));
    }

    private static async Task<IResult> BootstrapAsync(
        BootstrapAdminRequest request, IUserRepository users, IPasswordHasher hasher, JwtTokenService tokens,
        IAuditLog auditLog, TimeProvider clock, CancellationToken cancellationToken)
    {
        // Ventana de carrera aceptada a propósito: solo importa en los primeros segundos tras el
        // despliegue, antes de que el operador termine el setup inicial — no vale la pena un lock
        // de base de datos para ese caso raro.
        if (await users.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return Results.Conflict(new { error = "Ya existe al menos un usuario: el bootstrap solo aplica en el primer arranque." });
        }

        var user = AppUser.Create(Guid.NewGuid(), request.Username, hasher.Hash(request.Password), UserRole.Admin, clock.GetUtcNow());
        await users.AddAsync(user, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(new AuditEntry(user.Username, user.Role.ToString(), "user.bootstrap", "app_user", user.Id.ToString(), null),
            cancellationToken).ConfigureAwait(false);

        var token = tokens.IssueToken(user);
        return Results.Created($"/api/users/{user.Id}", LoginResponse.From(user, token));
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request, IUserRepository users, IPasswordHasher hasher, JwtTokenService tokens,
        CancellationToken cancellationToken)
    {
        var user = await users.FindByUsernameAsync(request.Username, cancellationToken).ConfigureAwait(false);

        // Mismo mensaje para "no existe", "inactivo" y "contraseña incorrecta": no se filtra cuál de
        // los tres fue (evita enumeración de usernames).
        if (user is null || !user.IsActive || !hasher.Verify(request.Password, user.PasswordHash))
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Credenciales inválidas");
        }

        return Results.Ok(LoginResponse.From(user, tokens.IssueToken(user)));
    }
}
