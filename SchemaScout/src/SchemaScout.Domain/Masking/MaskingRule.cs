namespace SchemaScout.Domain.Masking;

/// <summary>
/// Regla de enmascarado sobre una columna concreta (§4.4 arquitectura). O hereda método y
/// formato de un <see cref="IdentityDomain"/>, o declara su propio método standalone — nunca
/// ninguno de los dos: una regla sin método resuelto sería passthrough silencioso, prohibido por
/// el modelo de tipos (§8).
/// </summary>
public sealed class MaskingRule
{
    private MaskingRule(
        Guid id,
        string schemaName,
        string tableName,
        string columnName,
        Guid? identityDomainId,
        MaskingMethod? method,
        string? paramsJson)
    {
        Id = id;
        SchemaName = schemaName;
        TableName = tableName;
        ColumnName = columnName;
        IdentityDomainId = identityDomainId;
        Method = method;
        ParamsJson = paramsJson;
    }

    public Guid Id { get; }
    public string SchemaName { get; }
    public string TableName { get; }
    public string ColumnName { get; }

    /// <summary>Dominio de identidad del que hereda método y formato; <c>null</c> si la regla es standalone.</summary>
    public Guid? IdentityDomainId { get; }

    /// <summary>Método propio, obligatorio cuando la regla es standalone; <c>null</c> si hereda del dominio.</summary>
    public MaskingMethod? Method { get; }

    /// <summary>Parámetros del método standalone, ya serializados (p.ej. valor fijo de redacción).</summary>
    public string? ParamsJson { get; }

    public bool IsStandalone => IdentityDomainId is null;

    public static MaskingRule ForIdentityDomain(Guid id, string schemaName, string tableName, string columnName, Guid identityDomainId) =>
        new(id, Require(schemaName), Require(tableName), Require(columnName), identityDomainId, null, null);

    public static MaskingRule Standalone(
        Guid id, string schemaName, string tableName, string columnName, MaskingMethod method, string? paramsJson = null) =>
        new(id, Require(schemaName), Require(tableName), Require(columnName), null, method, paramsJson);

    private static string Require(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value;
    }
}
