using System.Security.Claims;
using SchemaScout.Domain.Identity;
using SchemaScout.Domain.Ports;
using SchemaScout.WebApi.Auditing;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.Validation;

namespace SchemaScout.WebApi.Modules.Auth;

/// <summary>Gestión de usuarios. Solo Admin: crear usuarios y credenciales de acceso es, en sí mismo, una operación sensible.</summary>
public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/users").WithTags("Users").RequireAuthorization(Policies.AdminOnly);

        group.MapPost("/", CreateAsync).WithValidation<CreateUserRequest>()
            .WithSummary("Crea un usuario nuevo con el rol indicado.");

        group.MapGet("/", ListAsync)
            .WithSummary("Lista todos los usuarios.");

        group.MapPatch("/{id:guid}/role", ChangeRoleAsync).WithValidation<ChangeUserRoleRequest>()
            .WithSummary("Cambia el rol de un usuario.");

        group.MapPost("/{id:guid}/deactivate", DeactivateAsync)
            .WithSummary("Desactiva un usuario: deja de poder autenticarse, pero el historial de auditoría lo sigue referenciando.");

        group.MapPost("/{id:guid}/reactivate", ReactivateAsync)
            .WithSummary("Reactiva un usuario previamente desactivado.");

        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateUserRequest request, IUserRepository users, IPasswordHasher hasher, IAuditLog auditLog,
        ClaimsPrincipal actor, TimeProvider clock, CancellationToken cancellationToken)
    {
        var user = AppUser.Create(Guid.NewGuid(), request.Username, hasher.Hash(request.Password), request.Role, clock.GetUtcNow());
        await users.AddAsync(user, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "user.create", "app_user", user.Id.ToString(),
            new { user.Username, Role = user.Role.ToString() }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Created($"/api/users/{user.Id}", UserResponse.From(user));
    }

    private static async Task<IResult> ListAsync(IUserRepository users, CancellationToken cancellationToken)
    {
        var all = await users.ListAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(all.Select(UserResponse.From));
    }

    private static async Task<IResult> ChangeRoleAsync(
        Guid id, ChangeUserRoleRequest request, IUserRepository users, IAuditLog auditLog, ClaimsPrincipal actor,
        CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return Results.NotFound();
        }

        var previousRole = user.Role.ToString();
        user.ChangeRole(request.Role);
        await users.SaveAsync(user, cancellationToken).ConfigureAwait(false);

        await auditLog.RecordAsync(actor, "user.change_role", "app_user", user.Id.ToString(),
            new { From = previousRole, To = user.Role.ToString() }, cancellationToken: cancellationToken).ConfigureAwait(false);

        return Results.Ok(UserResponse.From(user));
    }

    private static async Task<IResult> DeactivateAsync(
        Guid id, IUserRepository users, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return Results.NotFound();
        }

        user.Deactivate();
        await users.SaveAsync(user, cancellationToken).ConfigureAwait(false);
        await auditLog.RecordAsync(actor, "user.deactivate", "app_user", user.Id.ToString(), null, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(UserResponse.From(user));
    }

    private static async Task<IResult> ReactivateAsync(
        Guid id, IUserRepository users, IAuditLog auditLog, ClaimsPrincipal actor, CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return Results.NotFound();
        }

        user.Reactivate();
        await users.SaveAsync(user, cancellationToken).ConfigureAwait(false);
        await auditLog.RecordAsync(actor, "user.reactivate", "app_user", user.Id.ToString(), null, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(UserResponse.From(user));
    }
}
