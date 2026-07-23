namespace SchemaScout.WebApi.Auth;

/// <summary>Config de emisión/validación de JWT (sección <c>Jwt</c> de appsettings). Self-hosted: no hay IdP externo.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "SchemaScout";
    public string Audience { get; set; } = "SchemaScout";

    /// <summary>Clave simétrica HMAC-SHA256. Debe reemplazarse en despliegue (appsettings trae un placeholder).</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenLifetimeMinutes { get; set; } = 60;
}
