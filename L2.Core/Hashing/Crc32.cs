namespace L2.Core.Hashing;

public sealed class Crc32
{
    private const uint Polynomial = 0xEDB88320u;
    private static readonly uint[] Table = BuildTable();

    private uint _state = 0xFFFFFFFFu;

    public void Append(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            var index = (_state ^ b) & 0xFF;
            _state = (_state >> 8) ^ Table[index];
        }
    }

    public uint GetCurrentHash() => _state ^ 0xFFFFFFFFu;

    public void Reset() => _state = 0xFFFFFFFFu;

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc32 = new Crc32();
        crc32.Append(data);
        return crc32.GetCurrentHash();
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var j = 0; j < 8; j++)
            {
                value = (value & 1) != 0
                    ? (value >> 1) ^ Polynomial
                    : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}