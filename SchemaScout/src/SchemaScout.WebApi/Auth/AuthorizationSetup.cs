namespace SchemaScout.WebApi.Auth;

/// <summary>Nombres de rol, en el mismo texto que <see cref="SchemaScout.Domain.Identity.UserRole"/> serializa en el claim.</summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string Analyst = "Analyst";
    public const string ReadOnly = "ReadOnly";
}

/// <summary>
/// Políticas por operación, no por endpoint: cada ruta declara qué necesita ("cualquiera puede
/// leer", "Analista o Admin puede mutar", "solo Admin toca usuarios/credenciales"), nunca una
/// lista de roles ad-hoc repetida en cada minimal API.
/// </summary>
public static class Policies
{
    /// <summary>Cualquier usuario autenticado, incluido ReadOnly: todos los GET.</summary>
    public const string AnyRole = "AnyRole";

    /// <summary>Admin o Analyst: mutaciones sobre fuentes, análisis, hipótesis y políticas de masking.</summary>
    public const string Write = "Write";

    /// <summary>Solo Admin: gestión de usuarios, rotación/retiro de credenciales de fuentes.</summary>
    public const string AdminOnly = "AdminOnly";
}

public static class AuthorizationSetup
{
    public static IServiceCollection AddSchemaScoutAuthorization(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.AnyRole, p => p.RequireRole(Roles.Admin, Roles.Analyst, Roles.ReadOnly))
            .AddPolicy(Policies.Write, p => p.RequireRole(Roles.Admin, Roles.Analyst))
            .AddPolicy(Policies.AdminOnly, p => p.RequireRole(Roles.Admin));

        return services;
    }
}
