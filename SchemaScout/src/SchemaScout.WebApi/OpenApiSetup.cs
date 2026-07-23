using Microsoft.OpenApi.Models;

namespace SchemaScout.WebApi;

/// <summary>Swagger/OpenAPI para minimal APIs, con el esquema Bearer para que "Authorize" en la UI funcione contra los endpoints protegidos.</summary>
public static class OpenApiSetup
{
    public static IServiceCollection AddSchemaScoutOpenApi(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "SchemaScout API",
                Version = "v1",
                Description = "Ingeniería inversa y enmascaramiento de bases de datos legacy (self-hosted)."
            });

            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "JWT emitido por POST /api/auth/login."
            });

            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
                    Array.Empty<string>()
                }
            });

            var xmlPath = Path.Combine(AppContext.BaseDirectory, "SchemaScout.WebApi.xml");
            if (File.Exists(xmlPath))
            {
                options.IncludeXmlComments(xmlPath);
            }
        });

        return services;
    }
}
