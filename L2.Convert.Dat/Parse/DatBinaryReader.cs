using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace L2.Convert.Dat.Parse;

/// <summary>
/// Little-endian DAT binary reader (L2ClientDat ByteReader semantics).
/// </summary>
public sealed class DatBinaryReader
{
    private static readonly Encoding Cp1252 = Encoding.GetEncoding(1252);
    private readonly byte[] _data;
    private int _pos;

    public DatBinaryReader(byte[] data)
    {
        _data = data;
        _pos = 0;
    }

    public int Position => _pos;
    public int Length => _data.Length;
    public int Remaining => _data.Length - _pos;

    public byte ReadUChar()
    {
        Ensure(1);
        return _data[_pos++];
    }

    public int ReadUByte() => ReadUChar();

    public short ReadShort()
    {
        Ensure(2);
        short v = BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(_pos));
        _pos += 2;
        return v;
    }

    public int ReadUShort() => ReadShort() & 0xFFFF;

    public int ReadInt()
    {
        Ensure(4);
        int v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos));
        _pos += 4;
        return v;
    }

    public int ReadUInt() => ReadInt();

    public long ReadLong()
    {
        Ensure(8);
        long v = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(_pos));
        _pos += 8;
        return v;
    }

    public float ReadFloat()
    {
        Ensure(4);
        float v = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(_pos));
        _pos += 4;
        return v;
    }

    public double ReadDouble()
    {
        Ensure(8);
        double v = BinaryPrimitives.ReadDoubleLittleEndian(_data.AsSpan(_pos));
        _pos += 8;
        return v;
    }

    public int ReadCompactInt()
    {
        int output = 0;
        bool signed = false;
        for (int i = 0; i < 5; i++)
        {
            int x = ReadUByte();
            if (i == 0)
            {
                signed = (x & 0x80) != 0;
                output |= x & 0x3F;
                if ((x & 0x40) == 0)
                    break;
            }
            else if (i == 4)
            {
                output |= (x & 0x1F) << 27;
            }
            else
            {
                output |= (x & 0x7F) << (6 + (i - 1) * 7);
                if ((x & 0x80) == 0)
                    break;
            }
        }

        return signed ? -output : output;
    }

    public string ReadUnicode()
    {
        int size = ReadInt();
        if (size <= 0)
            return "";
        if (size > 1_000_000)
            throw new InvalidDataException($"UNICODE size too large: {size}");
        Ensure(size);
        string s = Encoding.Unicode.GetString(_data, _pos, size);
        _pos += size;
        return s.TrimEnd('\0');
    }

    public string ReadAscf()
    {
        int len = ReadCompactInt();
        if (len == 0)
            return "";

        int size = len > 0 ? len : -2 * len;
        if (size > 1_000_000)
            throw new InvalidDataException($"ASCF size too large: {size}");
        Ensure(size);
        string s;
        if (len > 0)
        {
            int trim = 1; // trailing NUL
            s = Cp1252.GetString(_data, _pos, Math.Max(0, size - trim));
        }
        else
        {
            s = Encoding.Unicode.GetString(_data, _pos, Math.Max(0, size - 2)).TrimEnd('\0');
        }
        _pos += size;
        return s.Replace("\r\n", "\\r\\n", StringComparison.Ordinal);
    }

    public string ReadRgb()
    {
        byte r = ReadUChar(), g = ReadUChar(), b = ReadUChar();
        return $"{r:X2}{g:X2}{b:X2}";
    }

    public string ReadRgba()
    {
        byte a = ReadUChar();
        return $"{a:X2}{ReadRgb()}";
    }

    public string ReadHexByte() => ReadUByte().ToString("X2", CultureInfo.InvariantCulture);

    private void Ensure(int n)
    {
        if (_pos + n > _data.Length)
            throw new EndOfStreamException($"Need {n} bytes at pos {_pos}, remaining {Remaining}.");
    }
}
