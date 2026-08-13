using System;
using System.IO;
using System.Text;

namespace L2.UnrealPackageReader;

/// <summary>
/// Detects and handles L2 file encryption (protocols 111, 120, 121, 211, 212, 411-414).
/// Interlude client assets use protocol 121: XOR with filename-derived key.
/// </summary>
public static class L2Crypto
{
    /// <summary>Size of the L2 header (14 Unicode characters = 28 bytes).</summary>
    public const int HeaderSize = 28;

    /// <summary>Size of the L2 tail in bytes.</summary>
    public const int TailSize = 20;

    /// <summary>L2 header prefix.</summary>
    public const string HeaderPrefix = "Lineage2Ver";

    /// <summary>
    /// Attempts to detect if a file is L2-encrypted by checking the header.
    /// Returns the protocol number if detected, or 0 if not an L2 file.
    /// </summary>
    public static int DetectProtocol(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        if (fs.Length < HeaderSize)
            return 0;

        byte[] headerBytes = new byte[HeaderSize];
        int read = fs.Read(headerBytes, 0, HeaderSize);
        if (read < HeaderSize)
            return 0;

        string header = Encoding.Unicode.GetString(headerBytes, 0, HeaderSize);

        if (header.StartsWith(HeaderPrefix, StringComparison.Ordinal) &&
            int.TryParse(header.AsSpan(HeaderPrefix.Length), out int protocol))
        {
            return protocol;
        }

        return 0;
    }

    /// <summary>
    /// Computes the XOR key for protocol 121 (filename-based XOR).
    /// Key is (sum of ASCII values of lowercase filename) &amp; 0xFF.
    /// </summary>
    public static byte GetFilenameXorKey(string filePath)
    {
        string name = Path.GetFileName(filePath).ToLowerInvariant();
        int acc = 0;
        foreach (char c in name)
            acc += (int)c;
        return (byte)(acc & 0xFF);
    }

    /// <summary>
    /// Opens a decrypted stream. For simple XOR protocols (111, 120, 121),
    /// decrypts the entire body into a MemoryStream for full seeking support.
    /// </summary>
    public static Stream OpenDecrypted(string filePath, int protocol)
    {
        var fs = File.OpenRead(filePath);

        if (protocol == 0)
            return fs;

        long bodyStart = HeaderSize;
        long bodyLen = fs.Length - HeaderSize - TailSize;

        // Simple XOR protocols: decrypt the whole body into memory for seekable access
        if (protocol == 121 || protocol == 111 || protocol == 120)
        {
            byte[] body = new byte[bodyLen];
            fs.Seek(bodyStart, SeekOrigin.Begin);
            int read = fs.Read(body, 0, (int)bodyLen);
            fs.Dispose();

            if (read != bodyLen)
                throw new InvalidDataException($"Short read: expected {bodyLen} bytes, got {read}");

            if (protocol == 121)
            {
                byte key = GetFilenameXorKey(filePath);
                Console.WriteLine($"  L2 Crypto: Protocol {protocol}, XOR key 0x{key:X2}, body {bodyLen} bytes");
                for (int i = 0; i < body.Length; i++)
                    body[i] ^= key;
            }
            else if (protocol == 111)
            {
                Console.WriteLine($"  L2 Crypto: Protocol {protocol}, XOR key 0xAC, body {bodyLen} bytes");
                for (int i = 0; i < body.Length; i++)
                    body[i] ^= 0xAC;
            }
            else if (protocol == 120)
            {
                Console.WriteLine($"  L2 Crypto: Protocol {protocol} (positional XOR), body {bodyLen} bytes");
                for (int i = 0; i < body.Length; i++)
                    body[i] ^= PositionalXorDecryptStream.GetKey(i);
            }

            return new MemoryStream(body, 0, body.Length, false);
        }

        // For unsupported protocols
        throw new NotSupportedException($"L2 encryption protocol {protocol} is not yet supported.");
    }
}