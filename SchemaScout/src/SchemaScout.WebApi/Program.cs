using System.Text;
using System.Text.Json.Serialization;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using SchemaScout.Domain.Inference.Pipeline;
using SchemaScout.Domain.Masking.Execution;
using SchemaScout.Domain.Orchestration;
using SchemaScout.Domain.Ports;
using SchemaScout.Infrastructure.Introspection;
using SchemaScout.Infrastructure.Masking;
using SchemaScout.Infrastructure.MaskingExecution;
using SchemaScout.Infrastructure.Orchestration;
using SchemaScout.Infrastructure.Persistence;
using SchemaScout.Infrastructure.Sampling;
using SchemaScout.WebApi;
using SchemaScout.WebApi.Auth;
using SchemaScout.WebApi.ErrorHandling;
using SchemaScout.WebApi.Modules.AnalysisJobs;
using SchemaScout.WebApi.Modules.Auth;
using SchemaScout.WebApi.Modules.DataSources;
using SchemaScout.WebApi.Modules.Inference;
using SchemaScout.WebApi.Modules.MaskedTargets;
using SchemaScout.WebApi.Modules.MaskingPolicies;
using SchemaScout.WebApi.Modules.MaskingRuns;
using SchemaScout.WebApi.Modules.Snapshots;

var builder = WebApplication.CreateBuilder(args);

var metadataConnectionString = builder.Configuration.GetConnectionString("MetadataStore")
    ?? throw new InvalidOperationException(
        "Falta ConnectionStrings:MetadataStore. El esquema se aplica con `dotnet run --project tools/SchemaScout.MigrationRunner`.");
var keyRingPath = builder.Configuration["DataProtection:KeyRingPath"] ?? "./keys/dataprotection";
var masterKeyPath = builder.Configuration["Masking:MasterKeyPath"] ?? "./keys/master.key.protected";

const string CorsPolicyName = "FrontendPolicy";

builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsPolicyName, policy =>
    {
        policy.WithOrigins(
                "http://localhost:5000",
                "http://localhost:3000",
                "http://localhost:5173",
                "http://localhost:4200",
                "http://localhost:8080",
                "http://localhost:36808",      // Flutter web en desarrollo
                "https://api-contpaqi.binteapi.com"
              )
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials(); // solo si usas cookies; con JWT en header normalmente NO se necesita
    });
});

builder.Services.AddSchemaScoutPersistence(metadataConnectionString, new DirectoryInfo(keyRingPath));
builder.Services.AddSchemaScoutIntrospection();
builder.Services.AddSchemaScoutOrchestration();

// AddSchemaScoutOrchestration() documenta explícitamente que el host debe registrar por su cuenta
// los puertos que FullAnalysisOrchestrator necesita más allá de persistencia/introspección.
// IColumnSamplerFactory ya tiene adaptador real (docs/inference-engine.md §9): reutiliza
// ISecretStore/IDataSourceRepository registrados por AddSchemaScoutPersistence, el mismo patrón
// de conexión de solo lectura que la introspección de la Fase 1.
builder.Services.AddSingleton<IRelationshipInferenceEngine, InferencePipeline>();
builder.Services.AddSchemaScoutSampling();

// IPolicyRepository (registrado por AddSchemaScoutPersistence) necesita IMasterKeyProvider.
builder.Services.AddSingleton<IMasterKeyProvider>(_ =>
{
    var provider = new DpapiMasterKeyProvider(masterKeyPath);
    provider.EnsureInitialized();
    return provider;
});

// ADR-014: proveedores de masking + catálogo + encoder canónico + fábrica de IKeyVault, y el motor
// de ejecución (dialectos por motor, factories de reader/sink, cola, cancelación, worker).
builder.Services.AddSchemaScoutMasking();
builder.Services.AddSchemaScoutMaskingExecution();

builder.Services.AddSingleton<IAnalysisProgressPublisher, SignalRAnalysisProgressPublisher>();
builder.Services.AddSingleton<IMaskingRunProgressPublisher, SignalRMaskingRunProgressPublisher>();
builder.Services.AddSignalR();

// --- Auth: JWT self-hosted, un solo tenant, con roles Admin/Analyst/ReadOnly ---
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.AddSingleton<JwtTokenService>();

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                string.IsNullOrWhiteSpace(jwtOptions.SigningKey)
                    ? throw new InvalidOperationException("Falta Jwt:SigningKey.")
                    : jwtOptions.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });
builder.Services.AddSchemaScoutAuthorization();

// --- Validación (FluentValidation) ---
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

// --- Errores RFC 7807 ---
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// --- OpenAPI ---
builder.Services.AddSchemaScoutOpenApi();

// Enums como string en JSON (engine, roles, MaskingMethod, ValueDomainKind...): más legible en la
// API pública que el índice numérico, y evita que el cliente tenga que conocer el orden del enum.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var app = builder.Build();

app.UseExceptionHandler();

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors(CorsPolicyName);

app.UseAuthentication();
app.UseAuthorization();

app.MapHub<AnalysisProgressHub>("/hubs/analysis-progress");
app.MapHub<MaskingRunProgressHub>("/hubs/masking-run-progress");

app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapDataSourceEndpoints();
app.MapAnalysisJobEndpoints();
app.MapSnapshotEndpoints();
app.MapInferenceEndpoints();
app.MapMaskingPolicyEndpoints();
app.MapMaskedTargetEndpoints();
app.MapMaskingRunEndpoints();

app.Run();
