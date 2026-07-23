using System.Globalization;
using System.Numerics;

namespace SchemaScout.Domain.Masking.Crypto;

/// <summary>
/// Dominio finito con biyección exacta a <c>[0, Size)</c> (rank/unrank). Es aritmética
/// determinista, no criptografía (§7.2): se testea exhaustivamente por dominio. Sobre él,
/// <see cref="DomainFpe"/> aplica FF1 sin conocer la gramática concreta.
/// </summary>
public interface IFiniteDomain
{
    BigInteger Size { get; }

    /// <summary>Índice canónico del valor en <c>[0, Size)</c>.</summary>
    /// <exception cref="FormatNotMaskableException">El valor no pertenece al dominio.</exception>
    BigInteger Rank(string value);

    /// <summary>Valor cuyo índice es <paramref name="index"/>. Inversa exacta de <see cref="Rank"/>.</summary>
    string Unrank(BigInteger index);
}

/// <summary>Cadena numérica de longitud fija (alfabeto 0-9). Rank = valor entero.</summary>
public sealed class NumericStringDomain : IFiniteDomain
{
    private readonly int _length;

    public NumericStringDomain(int length)
    {
        if (length < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        _length = length;
        Size = BigInteger.Pow(10, length);
    }

    public BigInteger Size { get; }

    public BigInteger Rank(string value)
    {
        if (value.Length != _length)
        {
            throw new FormatNotMaskableException(
                $"Se esperaba una cadena numérica de longitud {_length}.");
        }

        BigInteger acc = 0;
        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                throw new FormatNotMaskableException("Carácter no numérico en un dominio numérico.");
            }

            acc = acc * 10 + (ch - '0');
        }

        return acc;
    }

    public string Unrank(BigInteger index)
    {
        Span<char> chars = _length <= 128 ? stackalloc char[_length] : new char[_length];
        for (var idx = _length - 1; idx >= 0; idx--)
        {
            chars[idx] = (char)('0' + (int)(index % 10));
            index /= 10;
        }

        return new string(chars);
    }
}

/// <summary>Cadena de longitud fija sobre un único alfabeto. Rank = número en base |alfabeto|.</summary>
public sealed class FixedAlphabetDomain : IFiniteDomain
{
    private readonly int _length;
    private readonly string _alphabet;
    private readonly Dictionary<char, int> _index;

    public FixedAlphabetDomain(string alphabet, int length)
    {
        if (string.IsNullOrEmpty(alphabet) || length < 1)
        {
            throw new ArgumentException("Alfabeto vacío o longitud inválida.");
        }

        _alphabet = alphabet;
        _length = length;
        _index = new Dictionary<char, int>(alphabet.Length);
        for (var i = 0; i < alphabet.Length; i++)
        {
            if (!_index.TryAdd(alphabet[i], i))
            {
                throw new ArgumentException("El alfabeto no puede tener caracteres repetidos.", nameof(alphabet));
            }
        }

        Size = BigInteger.Pow(alphabet.Length, length);
    }

    public BigInteger Size { get; }

    public BigInteger Rank(string value)
    {
        if (value.Length != _length)
        {
            throw new FormatNotMaskableException($"Se esperaba longitud {_length}.");
        }

        BigInteger acc = 0;
        foreach (var ch in value)
        {
            if (!_index.TryGetValue(ch, out var digit))
            {
                throw new FormatNotMaskableException("Carácter fuera del alfabeto configurado.");
            }

            acc = acc * _alphabet.Length + digit;
        }

        return acc;
    }

    public string Unrank(BigInteger index)
    {
        var radix = _alphabet.Length;
        Span<char> chars = _length <= 128 ? stackalloc char[_length] : new char[_length];
        for (var idx = _length - 1; idx >= 0; idx--)
        {
            chars[idx] = _alphabet[(int)(index % radix)];
            index /= radix;
        }

        return new string(chars);
    }
}

/// <summary>
/// Cadena con alfabeto DISTINTO por posición (radix mixto). Modela la gramática por posición
/// de la CURP (vocal en pos. 2, consonantes en 14–16, catálogo de estados) de forma nativa.
/// </summary>
public sealed class PerPositionAlphabetDomain : IFiniteDomain
{
    private readonly IReadOnlyList<string> _alphabets;
    private readonly Dictionary<char, int>[] _indexes;

    public PerPositionAlphabetDomain(IReadOnlyList<string> alphabets)
    {
        if (alphabets.Count == 0)
        {
            throw new ArgumentException("Se requiere al menos una posición.", nameof(alphabets));
        }

        _alphabets = alphabets;
        _indexes = new Dictionary<char, int>[alphabets.Count];
        BigInteger size = 1;
        for (var pos = 0; pos < alphabets.Count; pos++)
        {
            var alphabet = alphabets[pos];
            if (string.IsNullOrEmpty(alphabet))
            {
                throw new ArgumentException("Alfabeto de posición vacío.", nameof(alphabets));
            }

            var map = new Dictionary<char, int>(alphabet.Length);
            for (var i = 0; i < alphabet.Length; i++)
            {
                if (!map.TryAdd(alphabet[i], i))
                {
                    throw new ArgumentException("Alfabeto de posición con repeticiones.", nameof(alphabets));
                }
            }

            _indexes[pos] = map;
            size *= alphabet.Length;
        }

        Size = size;
    }

    public BigInteger Size { get; }

    public BigInteger Rank(string value)
    {
        if (value.Length != _alphabets.Count)
        {
            throw new FormatNotMaskableException($"Se esperaba longitud {_alphabets.Count}.");
        }

        BigInteger acc = 0;
        for (var pos = 0; pos < value.Length; pos++)
        {
            if (!_indexes[pos].TryGetValue(value[pos], out var digit))
            {
                throw new FormatNotMaskableException($"Carácter inválido en la posición {pos}.");
            }

            acc = acc * _alphabets[pos].Length + digit;
        }

        return acc;
    }

    public string Unrank(BigInteger index)
    {
        var chars = new char[_alphabets.Count];
        for (var pos = _alphabets.Count - 1; pos >= 0; pos--)
        {
            var radix = _alphabets[pos].Length;
            chars[pos] = _alphabets[pos][(int)(index % radix)];
            index /= radix;
        }

        return new string(chars);
    }
}

/// <summary>
/// Rango de fechas válidas [Min, Max]. Rank = ordinal del día. El formato de E/S es
/// <c>yyMMdd</c> (fecha incrustada en RFC/CURP) preservando el siglo del valor de entrada:
/// la posición 17 de la CURP depende del siglo, así que no debe cambiar (§2.3, §6.3).
/// </summary>
public sealed class ValidDateDomain : IFiniteDomain
{
    private readonly DateOnly _min;
    private readonly DateOnly _max;

    public ValidDateDomain(DateOnly min, DateOnly max)
    {
        if (max < min)
        {
            throw new ArgumentException("Rango de fechas invertido.");
        }

        _min = min;
        _max = max;
        Size = (max.DayNumber - min.DayNumber) + 1;
    }

    public BigInteger Size { get; }

    /// <summary>Interpreta <c>yyMMdd</c> resolviendo el siglo por cercanía a <see cref="_max"/>.</summary>
    public DateOnly Parse(string yyMMdd)
    {
        if (yyMMdd.Length != 6 || !int.TryParse(yyMMdd, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            throw new FormatNotMaskableException("Fecha embebida con formato distinto de yyMMdd.");
        }

        var yy = int.Parse(yyMMdd.AsSpan(0, 2), CultureInfo.InvariantCulture);
        var mm = int.Parse(yyMMdd.AsSpan(2, 2), CultureInfo.InvariantCulture);
        var dd = int.Parse(yyMMdd.AsSpan(4, 2), CultureInfo.InvariantCulture);

        // Resolución de siglo: el año de 2 dígitos más reciente que no supere _max.
        var century = _max.Year / 100 * 100;
        var year = century + yy;
        if (year > _max.Year)
        {
            year -= 100;
        }

        if (mm is < 1 or > 12 || dd < 1 || dd > DateTime.DaysInMonth(year, mm))
        {
            throw new FormatNotMaskableException("Fecha embebida inexistente en el calendario.");
        }

        var date = new DateOnly(year, mm, dd);
        if (date < _min || date > _max)
        {
            throw new FormatNotMaskableException("Fecha embebida fuera del rango del dominio.");
        }

        return date;
    }

    public BigInteger Rank(string value) => Parse(value).DayNumber - _min.DayNumber;

    /// <summary>Rank a partir de una fecha ya parseada (para columnas de fecha sueltas).</summary>
    public BigInteger RankOf(DateOnly date)
    {
        if (date < _min || date > _max)
        {
            throw new FormatNotMaskableException("Fecha fuera del rango del dominio.");
        }

        return date.DayNumber - _min.DayNumber;
    }

    public DateOnly DateOf(BigInteger index) => _min.AddDays((int)index);

    public string Unrank(BigInteger index) => DateOf(index).ToString("yyMMdd", CultureInfo.InvariantCulture);
}
