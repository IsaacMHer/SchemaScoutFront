using SchemaScout.Domain.DataSources;
using SchemaScout.Domain.Ports;
using SchemaScout.Domain.TypeSystem;

namespace SchemaScout.WebApi.Modules.DataSources;

/// <summary>Body de registro. La credencial nunca se persiste en claro (se cifra con <c>DataProtectionSecretStore.Protect</c>) ni se registra en logs o audit_log.</summary>
public sealed record RegisterDataSourceRequest(
    string Name, DatabaseEngine Engine, string Host, int Port, string DatabaseName, string Username, string Password);

public sealed record RotateSecretRequest(string Username, string Password);

public sealed record DataSourceResponse(
    Guid Id, string Name, string Engine, string Host, int Port, string DatabaseName,
    string Status, DateTimeOffset? VerifiedAt, DateTimeOffset CreatedAt)
{
    public static DataSourceResponse From(DataSource source) => new(
        source.Id, source.Name, source.Engine.ToString(), source.Connection.Host, source.Connection.Port,
        source.Connection.DatabaseName, source.Status.ToString(), source.VerifiedAt, source.CreatedAt);
}

public sealed record VerifyDataSourceResponse(
    DataSourceResponse DataSource, string EngineVersionDescription, bool CanSampleWithoutFullScan,
    bool ExposesCatalogCardinality, bool ExposesStableObjectIds, string ReadOnlyGuarantee)
{
    public static VerifyDataSourceResponse From(DataSource source, EngineCapabilities capabilities) => new(
        DataSourceResponse.From(source), capabilities.EngineVersionDescription, capabilities.CanSampleWithoutFullScan,
        capabilities.ExposesCatalogCardinality, capabilities.ExposesStableObjectIds, capabilities.ReadOnlyGuarantee.ToString());
}
