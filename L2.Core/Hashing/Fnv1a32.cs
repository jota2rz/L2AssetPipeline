using System.Text;

namespace L2.Core.Hashing;

public static class Fnv1a32
{
    private const uint OffsetBasis = 2166136261;
    private const uint Prime = 16777619;

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var hash = OffsetBasis;
        foreach (var b in data)
        {
            hash ^= b;
            hash *= Prime;
        }

        return hash;
    }

    public static uint Compute(string value, Encoding? encoding = null)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        encoding ??= Encoding.UTF8;
        return Compute(encoding.GetBytes(value));
    }
}