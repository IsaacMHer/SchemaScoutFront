namespace SchemaScout.WebApi.Modules.Common;

/// <summary>
/// Conversión al <see cref="DateTimeOffset"/> de los contratos JSON desde los <see cref="DateTime"/>
/// que entregan los rows de persistencia (Npgsql materializa <c>timestamptz</c> como DateTime con
/// Kind=Utc, y los rows de Dapper declaran ese tipo tal cual — ver <c>SnapshotSummaryRow</c>).
/// Centralizado para no depender del <see cref="DateTimeKind"/> en cada mapeo: el instante SIEMPRE
/// se interpreta como UTC, que es la semántica de <c>timestamptz</c>.
/// </summary>
internal static class UtcDateTimeExtensions
{
    public static DateTimeOffset AsUtcOffset(this DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static DateTimeOffset? AsUtcOffset(this DateTime? value) =>
        value is { } utc ? utc.AsUtcOffset() : null;
}
