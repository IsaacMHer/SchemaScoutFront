using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SchemaScout.Domain.Inference.Sketching;

/// <summary>
/// Hashea valores canónicos a enteros de 64 bits con HMAC (ADR-004): la comparación de
/// superposición trabaja sobre firmas, nunca sobre valores crudos, y nada crudo se retiene más
/// allá del run. La clave se deriva de la semilla del run, de modo que hija y padre se hashean con
/// la MISMA clave y los valores iguales colisionan igual (equality-preserving).
/// </summary>
public sealed class ValueHasher
{
    private readonly byte[] _key;

    public ValueHasher(int seed)
    {
        // Clave de 32 bytes derivada de la semilla: el mismo seed ⇒ el mismo hashing ⇒ run reproducible.
        _key = new byte[32];
        var seedBytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(seedBytes, seed);
        using var kdf = new HMACSHA256(seedBytes);
        var material = kdf.ComputeHash(Encoding.UTF8.GetBytes("schemascout-inference-value-hash"));
        Array.Copy(material, _key, 32);
    }

    public ulong Hash(string canonicalValue)
    {
        Span<byte> mac = stackalloc byte[32];
        var bytes = Encoding.UTF8.GetBytes(canonicalValue);
        HMACSHA256.HashData(_key, bytes, mac);
        return BinaryPrimitives.ReadUInt64LittleEndian(mac);
    }

    public HashSet<ulong> HashDistinct(IEnumerable<string> values)
    {
        var set = new HashSet<ulong>();
        foreach (var v in values)
        {
            set.Add(Hash(v));
        }

        return set;
    }
}
