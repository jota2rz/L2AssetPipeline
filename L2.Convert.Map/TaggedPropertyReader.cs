using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// UE1/UE2 tagged property reader (FPropertyTag). Supports array-index retention for Skins[i].
/// </summary>
public sealed class TaggedPropertyReader
{
    private readonly byte[] _data;
    private int _pos;
    private readonly UnrealPackage _pkg;

    public const byte PropTypeByte = 1;
    public const byte PropTypeInt = 2;
    public const byte PropTypeBool = 3;
    public const byte PropTypeFloat = 4;
    public const byte PropTypeObject = 5;
    public const byte PropTypeName = 6;
    public const byte PropTypeArray = 9;
    public const byte PropTypeStruct = 10;

    private const int InfoTypeMask = 0x0F;
    private const int InfoSizeMask = 0x70;
    private const int InfoArrayMask = 0x80;

    public TaggedPropertyReader(byte[] data, UnrealPackage pkg, int startPos = 0)
    {
        _data = data;
        _pkg = pkg;
        _pos = startPos;
    }

    public int Position => _pos;

    public readonly record struct PropValue(byte Type, byte[] Value, int ArrayIndex, string? StructName);

    /// <summary>
    /// Reads until "None". Array elements are keyed as "Name[index]".
    /// Returns false on desync; props may still be partially filled.
    /// </summary>
    public bool ReadProperties(Dictionary<string, PropValue> props)
    {
        while (_pos < _data.Length)
        {
            int nameIdx = ReadCompactIndex();
            if (nameIdx < 0 || nameIdx >= _pkg.Names.Count)
                return false;

            string propName = _pkg.GetName(nameIdx);
            if (string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
                return true;

            if (_pos >= _data.Length) return false;
            byte infoB = _data[_pos++];
            byte ptype = (byte)(infoB & InfoTypeMask);
            int sizePack = infoB & InfoSizeMask;
            bool arrayOrBoolBit = (infoB & InfoArrayMask) != 0;

            string? structName = null;
            if (ptype == PropTypeStruct)
            {
                if (_pos >= _data.Length) return false;
                int sn = ReadCompactIndex();
                if (sn >= 0 && sn < _pkg.Names.Count)
                    structName = _pkg.GetName(sn);
            }

            int size = DeserializePackedSize(sizePack);
            if (size < 0 || _pos + size > _data.Length) return false;

            if (ptype == PropTypeBool)
            {
                props[propName] = new PropValue(ptype, arrayOrBoolBit ? new byte[] { 1 } : Array.Empty<byte>(), -1, null);
                _pos += size;
                continue;
            }

            int arrayIndex = -1;
            if (arrayOrBoolBit)
                arrayIndex = ReadUe1ArrayIndex();

            byte[] value = new byte[size];
            Array.Copy(_data, _pos, value, 0, size);
            _pos += size;

            string key = arrayIndex >= 0 ? $"{propName}[{arrayIndex}]" : propName;
            props[key] = new PropValue(ptype, value, arrayIndex, structName);
        }

        return false;
    }

    public int ReadCompactIndex()
    {
        if (_pos >= _data.Length) return -1;
        int v = 0;
        byte b0 = _data[_pos++];
        if ((b0 & 0x40) != 0)
        {
            if (_pos >= _data.Length) return -1;
            byte b1 = _data[_pos++];
            if ((b1 & 0x80) != 0)
            {
                if (_pos >= _data.Length) return -1;
                byte b2 = _data[_pos++];
                if ((b2 & 0x80) != 0)
                {
                    if (_pos >= _data.Length) return -1;
                    byte b3 = _data[_pos++];
                    if ((b3 & 0x80) != 0)
                    {
                        if (_pos >= _data.Length) return -1;
                        byte b4 = _data[_pos++];
                        v = b4;
                    }
                    v = (v << 7) | (b3 & 0x7F);
                }
                v = (v << 7) | (b2 & 0x7F);
            }
            v = (v << 7) | (b1 & 0x7F);
        }
        v = (v << 6) | (b0 & 0x3F);
        return (b0 & 0x80) != 0 ? -v : v;
    }

    private int ReadUe1ArrayIndex()
    {
        if (_pos >= _data.Length) return 0;
        byte b = _data[_pos++];
        if (b < 128)
            return b;

        if (_pos >= _data.Length) return 0;
        byte b2 = _data[_pos++];
        if ((b & 0x40) != 0)
        {
            if (_pos + 1 >= _data.Length) return 0;
            byte b3 = _data[_pos++];
            byte b4 = _data[_pos++];
            return ((b << 24) | (b2 << 16) | (b3 << 8) | b4) & 0x3FFFFF;
        }

        return ((b << 8) | b2) & 0x3FFF;
    }

    private int DeserializePackedSize(int sizePack) => sizePack switch
    {
        0x00 => 1,
        0x10 => 2,
        0x20 => 4,
        0x30 => 12,
        0x40 => 16,
        0x50 => ReadByte(),
        0x60 => ReadPackedUInt16Size(),
        0x70 => ReadInt32(),
        _ => -1,
    };

    private byte ReadByte()
    {
        if (_pos >= _data.Length) return 0;
        return _data[_pos++];
    }

    private int ReadPackedUInt16Size()
    {
        if (_pos + 2 > _data.Length) return -1;
        int v = BitConverter.ToUInt16(_data, _pos);
        _pos += 2;
        return v;
    }

    private int ReadInt32()
    {
        if (_pos + 4 > _data.Length) return 0;
        int val = BitConverter.ToInt32(_data, _pos);
        _pos += 4;
        return val;
    }
}
