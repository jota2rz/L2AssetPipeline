using System;
using System.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// A read-only stream wrapper that applies position-based XOR decryption.
/// The key for each byte at index i is: (((i>>12)&0xF ^ (i>>8)&0xF) << 4) | (((i>>4)&0xF ^ i&0xF)).
/// </summary>
public sealed class PositionalXorDecryptStream : Stream
{
    private readonly Stream _inner;
    private readonly long _decryptStart;
    private readonly long _decryptLength;
    private readonly long _decryptEnd;

    public PositionalXorDecryptStream(Stream inner, long decryptStart, long decryptLength)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _decryptStart = decryptStart;
        _decryptLength = decryptLength;
        _decryptEnd = decryptStart + decryptLength;
    }

    public static byte GetKey(int index)
    {
        int d1 = index & 0xF;
        int d2 = (index >> 4) & 0xF;
        int d3 = (index >> 8) & 0xF;
        int d4 = (index >> 12) & 0xF;
        return (byte)(((d2 ^ d4) << 4) | (d1 ^ d3));
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _decryptLength;

    public override long Position
    {
        get => _inner.Position - _decryptStart;
        set => _inner.Position = _decryptStart + value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        long pos = _inner.Position;
        long remaining = _decryptEnd - pos;
        if (remaining <= 0)
            return 0;

        int toRead = (int)Math.Min(count, remaining);
        int bytesRead = _inner.Read(buffer, offset, toRead);

        for (int i = 0; i < bytesRead; i++)
        {
            int index = (int)(pos - _decryptStart) + i;
            buffer[offset + i] ^= GetKey(index);
        }

        return bytesRead;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long newPos = origin switch
        {
            SeekOrigin.Begin => _decryptStart + offset,
            SeekOrigin.Current => _inner.Position + offset,
            SeekOrigin.End => _decryptEnd + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (newPos < _decryptStart) newPos = _decryptStart;
        if (newPos > _decryptEnd) newPos = _decryptEnd;

        _inner.Position = newPos;
        return newPos - _decryptStart;
    }

    public override void Flush() => _inner.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner?.Dispose();
        base.Dispose(disposing);
    }
}