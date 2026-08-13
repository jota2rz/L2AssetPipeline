using System.Buffers.Binary;
using System.Text;

namespace L2.Core.IO;

public sealed class EndianBinaryReader : IDisposable
{
    private readonly BinaryReader _reader;

    public EndianBinaryReader(Stream stream, ByteOrder byteOrder = ByteOrder.LittleEndian, Encoding? encoding = null, bool leaveOpen = false)
    {
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        _reader = new BinaryReader(stream, encoding ?? Encoding.UTF8, leaveOpen);
        ByteOrder = byteOrder;
    }

    public ByteOrder ByteOrder { get; set; }

    public Stream BaseStream => _reader.BaseStream;

    public byte ReadByte() => _reader.ReadByte();

    public sbyte ReadSByte() => _reader.ReadSByte();

    public byte[] ReadBytes(int count) => _reader.ReadBytesExact(count);

    public short ReadInt16()
    {
        var buffer = _reader.ReadBytesExact(2);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadInt16LittleEndian(buffer)
            : BinaryPrimitives.ReadInt16BigEndian(buffer);
    }

    public ushort ReadUInt16()
    {
        var buffer = _reader.ReadBytesExact(2);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt16BigEndian(buffer);
    }

    public int ReadInt32()
    {
        var buffer = _reader.ReadBytesExact(4);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadInt32LittleEndian(buffer)
            : BinaryPrimitives.ReadInt32BigEndian(buffer);
    }

    public uint ReadUInt32()
    {
        var buffer = _reader.ReadBytesExact(4);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    public long ReadInt64()
    {
        var buffer = _reader.ReadBytesExact(8);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadInt64LittleEndian(buffer)
            : BinaryPrimitives.ReadInt64BigEndian(buffer);
    }

    public ulong ReadUInt64()
    {
        var buffer = _reader.ReadBytesExact(8);
        return ByteOrder == ByteOrder.LittleEndian
            ? BinaryPrimitives.ReadUInt64LittleEndian(buffer)
            : BinaryPrimitives.ReadUInt64BigEndian(buffer);
    }

    public float ReadSingle()
    {
        var bits = ReadUInt32();
        return BitConverter.Int32BitsToSingle(unchecked((int)bits));
    }

    public double ReadDouble()
    {
        var bits = ReadUInt64();
        return BitConverter.Int64BitsToDouble(unchecked((long)bits));
    }

    public string ReadNullTerminatedString(Encoding? encoding = null) => _reader.ReadNullTerminatedString(encoding);

    public void Dispose() => _reader.Dispose();
}