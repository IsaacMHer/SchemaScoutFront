using System.Globalization;

namespace SchemaScout.Infrastructure.Sampling;

/// <summary>
/// Forma canónica de un valor leído de la fuente (docs/inference-engine.md §9.5). Cada dialecto ya
/// pide a la base que devuelva el valor como texto (Postgres <c>::text</c>, SQL Server
/// <c>CONVERT(nvarchar(max), …)</c>, MySQL <c>CAST(… AS CHAR)</c>): eso basta para que dos valores
/// iguales en la MISMA columna produzcan el mismo texto, que es todo lo que exige la comparación
/// por HMAC del motor (equality-preserving, ADR-004) — un run nunca compara texto entre motores
/// distintos, así que no hace falta una normalización de formato entre dialectos. Este helper es la
/// red de seguridad para los casos en que el valor llega como tipo CLR nativo en vez de texto
/// (sondas por rango de MySQL, que no castean para no perder el tipo numérico de la PK al filtrar).
/// </summary>
internal static class ValueCanonicalizer
{
    public static string Canonicalize(object value) => value switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        byte or sbyte or short or ushort or int or uint or long =>
            Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        ulong ul => ul.ToString(CultureInfo.InvariantCulture),
        decimal dec => dec.ToString(CultureInfo.InvariantCulture),
        float f => ((decimal)f).ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToString(),
        byte[] bytes => Convert.ToHexString(bytes),
        _ => value.ToString() ?? string.Empty
    };
}
