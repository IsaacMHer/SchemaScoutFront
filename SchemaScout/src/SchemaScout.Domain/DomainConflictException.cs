namespace SchemaScout.Domain;

/// <summary>
/// Conflicto entre la operación solicitada y el estado actual del dominio: invariantes de agregado
/// (job ya terminal, política fuera de Draft, hipótesis ya revisada, fuente retirada...) o unicidad
/// de nombres al registrar. Deriva de <see cref="InvalidOperationException"/> para conservar la
/// semántica de los catch existentes, pero es el ÚNICO tipo que la WebApi traduce a 409 Conflict:
/// una <see cref="InvalidOperationException"/> cualquiera (p. ej. un fallo de materialización de
/// Dapper) es un error de programación y debe terminar en 500 sin filtrar detalle interno
/// (ver <c>GlobalExceptionHandler</c>).
/// </summary>
public sealed class DomainConflictException : InvalidOperationException
{
    public DomainConflictException(string message) : base(message)
    {
    }

    public DomainConflictException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
