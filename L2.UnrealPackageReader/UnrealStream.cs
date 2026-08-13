using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using L2.Core.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// Binary reader for Unreal Engine 2 package files.
/// Provides compact index reading, string deserialization, name references, and object index reading.
/// </summary>
public sealed class UnrealStream : IDisposable
{
    private readonly EndianBinaryReader _reader;

    public UnrealStream(Stream stream, ByteOrder byteOrder = ByteOrder.LittleEndian)
    {
        _reader = new EndianBinaryReader(stream, byteOrder);
    }

    /// <summary>Gets the underlying stream position.</summary>
    public long Position
    {
        get => _reader.BaseStream.Position;
        set => _reader.BaseStream.Position = value;
    }

    /// <summary>Gets the underlying stream length.</summary>
    public long Length => _reader.BaseStream.Length;

    /// <summary>Gets whether the stream is in big-endian mode.</summary>
    public bool BigEndianCode => _reader.ByteOrder == ByteOrder.BigEndian;

    // ---- Primitive reads ----

    public byte ReadByte() => _reader.ReadByte();
    public byte[] ReadBytes(int count) => _reader.ReadBytes(count);

    public short ReadInt16()
    {
        var buffer = _reader.ReadBytes(2);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToInt16(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(buffer);
    }

    public ushort ReadUInt16()
    {
        var buffer = _reader.ReadBytes(2);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToUInt16(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(buffer);
    }

    public int ReadInt32()
    {
        var buffer = _reader.ReadBytes(4);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToInt32(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(buffer);
    }

    public uint ReadUInt32()
    {
        var buffer = _reader.ReadBytes(4);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToUInt32(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    public long ReadInt64()
    {
        var buffer = _reader.ReadBytes(8);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToInt64(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(buffer);
    }

    public ulong ReadUInt64()
    {
        var buffer = _reader.ReadBytes(8);
        return _reader.ByteOrder == ByteOrder.LittleEndian
            ? BitConverter.ToUInt64(buffer, 0)
            : System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(buffer);
    }

    public float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());

    public void Seek(long offset, SeekOrigin origin) => _reader.BaseStream.Seek(offset, origin);
    public void Skip(int bytes) => _reader.BaseStream.Seek(bytes, SeekOrigin.Current);

    // ---- Compact Index ----

    /// <summary>
    /// Reads a compact 1-5 byte signed integer index.
    /// Byte 0: bit 7=sign, bit 6=continuation, bits 0-5=data[0:5].
    /// Bytes 1-4: bit 7=continuation, bits 0-6=data[7n+6:7n].
    /// </summary>
    public int ReadCompactIndex()
    {
        int index = 0;

        byte b0 = ReadByte();
        if ((b0 & 0x40) != 0)
        {
            byte b1 = ReadByte();
            if ((b1 & 0x80) != 0)
            {
                byte b2 = ReadByte();
                if ((b2 & 0x80) != 0)
                {
                    byte b3 = ReadByte();
                    if ((b3 & 0x80) != 0)
                    {
                        byte b4 = ReadByte();
                        index = b4;
                    }
                    index = (index << 7) | (b3 & 0x7F);
                }
                index = (index << 7) | (b2 & 0x7F);
            }
            index = (index << 7) | (b1 & 0x7F);
        }

        index = (index << 6) | (b0 & 0x3F);

        if ((b0 & 0x80) != 0)
        {
            index *= -1;
        }

        return index;
    }

    /// <summary>
    /// Reads an index: compact index for version &lt; 178, int32 otherwise.
    /// </summary>
    public int ReadIndex(uint version)
    {
        return version >= (uint)PackageObjectLegacyVersion.CompactIndexDeprecated
            ? ReadInt32()
            : ReadCompactIndex();
    }

    // ---- Strings ----

    /// <summary>
    /// Reads a length-prefixed string. Positive length = ANSI, negative length = Unicode.
    /// Length includes the null terminator.
    /// </summary>
    public string ReadString(uint version)
    {
        int length = ReadIndex(version);
        return ReadStringFromLength(length);
    }

    /// <summary>
    /// Reads a string from a known length value.
    /// </summary>
    private string ReadStringFromLength(int length)
    {
        if (length == 0)
            return string.Empty;

        if (length > 0) // ANSI
        {
            byte[] chars = ReadBytes(length);
            int strLen = chars.Length;
            // Strip null terminator
            if (strLen > 0 && chars[strLen - 1] == 0)
                strLen--;
            return Encoding.ASCII.GetString(chars, 0, strLen);
        }
        else // Unicode (negative length)
        {
            int charCount = -length;
            byte[] chars = ReadBytes(charCount * 2);
            int strLen = charCount;
            // Strip null terminator (two bytes)
            if (strLen > 0 && chars[chars.Length - 2] == 0 && chars[chars.Length - 1] == 0)
                strLen--;
            return Encoding.Unicode.GetString(chars, 0, strLen * 2);
        }
    }

    /// <summary>
    /// Reads a null-terminated ANSI string (used for name table in UE1/UE2 before v64).
    /// </summary>
    public string ReadAnsiNullTerminatedString()
    {
        var bytes = new List<byte>();
        while (true)
        {
            byte b = ReadByte();
            if (b == 0)
                break;
            bytes.Add(b);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    // ---- Name References ----

    /// <summary>
    /// Reads a name reference (compact index + optional number).
    /// </summary>
    public NameReference ReadNameReference(uint version)
    {
        int index = ReadIndex(version);
        int number = -1;

        if (version >= (uint)PackageObjectLegacyVersion.NumberAddedToName)
        {
            number = ReadInt32() - 1; // -1 means "no number"
        }

        return new NameReference(index, number);
    }

    // ---- Object Index ----

    /// <summary>
    /// Reads an object index. For imports, this is always int32 (not compact!).
    /// </summary>
    public int ReadObjectIndexAsInt32()
    {
        return ReadInt32(); // Always 32-bit for import/export tables
    }

    /// <summary>
    /// Reads an object index using the appropriate encoding for the version.
    /// </summary>
    public ObjectIndex ReadObjectIndex(uint version)
    {
        return new ObjectIndex(ReadIndex(version));
    }

    // ---- GUID ----

    public byte[] ReadGuid()
    {
        return ReadBytes(16);
    }

    public void Dispose()
    {
        _reader?.Dispose();
    }
}