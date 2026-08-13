using System.Text;

namespace L2.Core.IO;

public static class BinaryReaderExtensions
{
    public static byte[] ReadBytesExact(this BinaryReader reader, int count)
    {
        if (reader is null)
        {
            throw new ArgumentNullException(nameof(reader));
        }

        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count)
        {
            throw new EndOfStreamException($"Expected {count} bytes but read {bytes.Length}.");
        }

        return bytes;
    }

    public static string ReadNullTerminatedString(this BinaryReader reader, Encoding? encoding = null)
    {
        if (reader is null)
        {
            throw new ArgumentNullException(nameof(reader));
        }

        encoding ??= Encoding.ASCII;
        using var buffer = new MemoryStream();
        while (true)
        {
            var value = reader.ReadByte();
            if (value == 0)
            {
                break;
            }

            buffer.WriteByte(value);
        }

        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}