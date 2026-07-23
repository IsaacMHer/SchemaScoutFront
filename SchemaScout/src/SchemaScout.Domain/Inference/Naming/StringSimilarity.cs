namespace SchemaScout.Domain.Inference.Naming;

/// <summary>
/// Jaro-Winkler por token, para absorber abreviaturas no cubiertas por el diccionario (§1.5.5).
/// La métrica de strings es lo de menos; el trabajo está en la normalización previa.
/// </summary>
public static class StringSimilarity
{
    public static double JaroWinkler(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0)
        {
            return 1.0;
        }

        var jaro = Jaro(a, b);

        // Bonus de prefijo común (hasta 4 chars), factor estándar 0.1.
        var prefix = 0;
        var max = Math.Min(4, Math.Min(a.Length, b.Length));
        while (prefix < max && a[prefix] == b[prefix])
        {
            prefix++;
        }

        return jaro + prefix * 0.1 * (1 - jaro);
    }

    private static double Jaro(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0.0;
        }

        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return 1.0;
        }

        var matchDistance = Math.Max(0, Math.Max(a.Length, b.Length) / 2 - 1);
        var aMatches = new bool[a.Length];
        var bMatches = new bool[b.Length];

        var matches = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var start = Math.Max(0, i - matchDistance);
            var end = Math.Min(i + matchDistance + 1, b.Length);
            for (var j = start; j < end; j++)
            {
                if (bMatches[j] || a[i] != b[j])
                {
                    continue;
                }

                aMatches[i] = true;
                bMatches[j] = true;
                matches++;
                break;
            }
        }

        if (matches == 0)
        {
            return 0.0;
        }

        double transpositions = 0;
        var k = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (!aMatches[i])
            {
                continue;
            }

            while (!bMatches[k])
            {
                k++;
            }

            if (a[i] != b[k])
            {
                transpositions++;
            }

            k++;
        }

        transpositions /= 2;
        var m = (double)matches;
        return (m / a.Length + m / b.Length + (m - transpositions) / m) / 3.0;
    }
}
