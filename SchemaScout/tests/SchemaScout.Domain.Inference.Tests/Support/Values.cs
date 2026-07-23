using System.Globalization;

namespace SchemaScout.Domain.Inference.Tests.Support;

/// <summary>Generadores deterministas de valores para los datasets sintéticos.</summary>
public static class Values
{
    /// <summary>Códigos de texto distintos: <c>{prefix}000000..{prefix}00000{n-1}</c>.</summary>
    public static string[] Codes(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => $"{prefix}{i:D6}").ToArray();

    /// <summary>Enteros consecutivos <c>from..from+count-1</c> como texto (parsean a long).</summary>
    public static string[] Ints(int from, int count) =>
        Enumerable.Range(from, count).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
}
