using System;
using System.Collections.Generic;
using L2.UnrealPackageReader;

namespace L2.Convert.MaterialMeta;

/// <summary>
/// Reads UE1/UE2 tagged properties (UModel FPropertyTag / UELib DeserializeTagUE1).
/// Info byte: bits 0-3 type, 4-6 size pack, bit 7 array index OR bool value.
/// </summary>
public sealed class TaggedPropertyReader
{
    private readonly byte[] _data;
    private int _pos;
    private readonly UnrealPackage _pkg;

    // UELib PropertyType / UModel NAME_* for UE1-UE2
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

    public TaggedPropertyReader(byte[] data, UnrealPackage pkg)
    {
        _data = data;
        _pkg = pkg;
        _pos = 0;
    }

    public int Position => _pos;

    /// <summary>
    /// Reads tagged properties until "None". Returns false if the stream desynced;
    /// props may still contain successfully read entries.
    /// </summary>
    public bool ReadProperties(Dictionary<string, (byte Type, byte[] Value)> props)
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

            if (ptype == PropTypeStruct)
            {
                if (_pos >= _data.Length) return false;
                ReadCompactIndex(); // struct type name
            }

            int size = DeserializePackedSize(sizePack);
            if (size < 0 || _pos + size > _data.Length) return false;

            // BoolProperty: bit7 is the value; DataSize is usually 0
            if (ptype == PropTypeBool)
            {
                props[propName] = (ptype, arrayOrBoolBit ? new byte[] { 1 } : Array.Empty<byte>());
                _pos += size;
                continue;
            }

            int arrayIndex = 0;
            if (arrayOrBoolBit)
                arrayIndex = ReadUe1ArrayIndex();

            byte[] value = new byte[size];
            Array.Copy(_data, _pos, value, 0, size);
            _pos += size;
            // Fixed arrays (e.g. UCubemap.Faces[6]) overwrite if keyed by name only —
            // callers that need indices use ReadPropertiesIndexed.
            props[propName] = (ptype, value);
            _ = arrayIndex;
        }

        return false;
    }

    /// <summary>
    /// Like <see cref="ReadProperties"/> but keeps UE1 array indices (UCubemap.Faces[i]).
    /// </summary>
    public bool ReadPropertiesIndexed(
        List<(string Name, int ArrayIndex, byte Type, byte[] Value)> props)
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

            if (ptype == PropTypeStruct)
            {
                if (_pos >= _data.Length) return false;
                ReadCompactIndex();
            }

            int size = DeserializePackedSize(sizePack);
            if (size < 0 || _pos + size > _data.Length) return false;

            if (ptype == PropTypeBool)
            {
                props.Add((propName, 0, ptype, arrayOrBoolBit ? new byte[] { 1 } : Array.Empty<byte>()));
                _pos += size;
                continue;
            }

            int arrayIndex = 0;
            if (arrayOrBoolBit)
                arrayIndex = ReadUe1ArrayIndex();

            byte[] value = new byte[size];
            Array.Copy(_data, _pos, value, 0, size);
            _pos += size;
            props.Add((propName, arrayIndex, ptype, value));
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

    public int ReadIndex() => ReadCompactIndex();

    public int ReadInt32()
    {
        if (_pos + 4 > _data.Length) return 0;
        int val = BitConverter.ToInt32(_data, _pos);
        _pos += 4;
        return val;
    }

    public float ReadSingle()
    {
        if (_pos + 4 > _data.Length) return 0;
        float val = BitConverter.ToSingle(_data, _pos);
        _pos += 4;
        return val;
    }

    public byte ReadByte()
    {
        if (_pos >= _data.Length) return 0;
        return _data[_pos++];
    }

    public ObjectIndex ReadObjectIndex() => new(ReadCompactIndex());

    public (float R, float G, float B, float A) ReadColor()
    {
        if (_pos + 4 > _data.Length) return (0, 0, 0, 1);
        byte b = _data[_pos++];
        byte g = _data[_pos++];
        byte r = _data[_pos++];
        byte a = _data[_pos++];
        return (r / 255f, g / 255f, b / 255f, a / 255f);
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
        0x00 => 1, // UModel / UELib
        0x10 => 2,
        0x20 => 4,
        0x30 => 12,
        0x40 => 16,
        0x50 => ReadByte(),
        0x60 => ReadPackedUInt16Size(),
        0x70 => ReadInt32(),
        _ => -1,
    };

    private int ReadPackedUInt16Size()
    {
        if (_pos + 2 > _data.Length) return -1;
        int v = BitConverter.ToUInt16(_data, _pos);
        _pos += 2;
        return v;
    }
}
