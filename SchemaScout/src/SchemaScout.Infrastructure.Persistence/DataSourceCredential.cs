namespace SchemaScout.Infrastructure.Persistence;

/// <summary>
/// Credencial de una fuente, tal como se cifra con la Data Protection API antes de guardarse en
/// <c>data_source.secret_ref</c>. Host/puerto/base viven en claro como columnas propias — esto
/// solo cubre lo sensible. Puramente de infraestructura: el dominio no conoce esta forma, solo
/// <c>SecretReference</c> (el payload ya cifrado).
/// </summary>
public sealed record DataSourceCredential(string Username, string Password);
