using System;
using System.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// A read-only stream wrapper that applies XOR decryption to the underlying stream.
/// Only a specific segment of the file (after header, before tail) is decrypted.
/// </summary>
public sealed class XorDecryptStream : Stream
{
    private readonly Stream _inner;
    private readonly byte _xorKey;
    private readonly long _decryptStart;   // inclusive
    private readonly long _decryptEnd;     // exclusive
    private readonly long _decryptLength;

    public XorDecryptStream(Stream inner, byte xorKey, long decryptStart, long decryptLength)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _xorKey = xorKey;
        _decryptStart = decryptStart;
        _decryptLength = decryptLength;
        _decryptEnd = decryptStart + decryptLength;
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

        // Apply XOR
        for (int i = 0; i < bytesRead; i++)
        {
            buffer[offset + i] ^= _xorKey;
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

        if (newPos < _decryptStart)
            newPos = _decryptStart;
        if (newPos > _decryptEnd)
            newPos = _decryptEnd;

        _inner.Position = newPos;
        return newPos - _decryptStart;
    }

    public override void Flush() => _inner.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _inner?.Dispose();
        base.Dispose(disposing);
    }
}