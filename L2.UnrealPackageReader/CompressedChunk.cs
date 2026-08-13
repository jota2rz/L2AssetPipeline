namespace L2.UnrealPackageReader;

/// <summary>
/// A compressed chunk within the package.
/// </summary>
public sealed class CompressedChunk
{
    /// <summary>Uncompressed offset in the file.</summary>
    public int UncompressedOffset { get; set; }

    /// <summary>Compressed offset in the file.</summary>
    public int CompressedOffset { get; set; }

    /// <summary>Uncompressed size in bytes.</summary>
    public int UncompressedSize { get; set; }

    /// <summary>Compressed size in bytes.</summary>
    public int CompressedSize { get; set; }

    public override string ToString() =>
        $"UncompOffset={UncompressedOffset}, CompOffset={CompressedOffset}, UncompSize={UncompressedSize}, CompSize={CompressedSize}";
}