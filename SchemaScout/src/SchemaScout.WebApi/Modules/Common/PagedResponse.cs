namespace SchemaScout.WebApi.Modules.Common;

/// <summary>Envoltorio de paginación compartido: ningún listado (tablas, hipótesis) devuelve todo de una vez por defecto (riesgo R9, §5 arquitectura).</summary>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

/// <summary>Parámetros de paginación comunes a los endpoints de listado.</summary>
public static class Paging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 500;

    public static (int Page, int PageSize) Normalize(int? page, int? pageSize) =>
        (Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize));
}
