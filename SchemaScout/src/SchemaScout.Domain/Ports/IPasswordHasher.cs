namespace SchemaScout.Domain.Ports;

/// <summary>
/// Hashing de contraseñas de usuarios de la aplicación (distinto de todo el subsistema de
/// masking: no hay material criptográfico compartido ni contrato de determinismo aquí).
/// </summary>
public interface IPasswordHasher
{
    string Hash(string password);

    bool Verify(string password, string hash);
}
