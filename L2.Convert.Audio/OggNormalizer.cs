using System.Text;

namespace L2.Convert.Audio;

/// <summary>
/// Lineage 2 OGG normalizer. Interlude music/voice files often replace the first Ogg page
/// capture pattern <c>OggS</c> with <c>L2SD</c> (CRC still valid for <c>OggS</c>).
/// Restoring the four-byte magic yields a standard Ogg Vorbis bitstream.
/// Already-valid <c>OggS</c> files are copied unchanged.
/// </summary>
public static class OggNormalizer
{
    private static readonly byte[] L2SdMagic = Encoding.ASCII.GetBytes("L2SD");
    private static readonly byte[] OggSMagic = Encoding.ASCII.GetBytes("OggS");

    public enum NormalizeKind
    {
        AlreadyValid,
        L2SdRestored,
        NotOgg,
    }

    public readonly record struct NormalizeResult(NormalizeKind Kind, byte[] Data);

    /// <summary>
    /// Returns normalized OGG bytes. Does not mutate <paramref name="input"/>.
    /// </summary>
    public static NormalizeResult Normalize(ReadOnlySpan<byte> input)
    {
        if (input.Length < 4)
            return new NormalizeResult(NormalizeKind.NotOgg, input.ToArray());

        if (input.StartsWith(OggSMagic))
            return new NormalizeResult(NormalizeKind.AlreadyValid, input.ToArray());

        if (input.StartsWith(L2SdMagic))
        {
            byte[] copy = input.ToArray();
            OggSMagic.CopyTo(copy.AsSpan(0, 4));
            return new NormalizeResult(NormalizeKind.L2SdRestored, copy);
        }

        return new NormalizeResult(NormalizeKind.NotOgg, input.ToArray());
    }

    /// <summary>
    /// Normalize a file in-place to <paramref name="outputPath"/>.
    /// Returns false if the file is not recognizable as OGG/L2SD.
    /// </summary>
    public static bool TryNormalizeFile(string inputPath, string outputPath, bool overwrite, out NormalizeKind kind)
    {
        kind = NormalizeKind.NotOgg;
        byte[] raw = File.ReadAllBytes(inputPath);
        var result = Normalize(raw);
        kind = result.Kind;

        if (kind == NormalizeKind.NotOgg)
            return false;

        if (!overwrite && File.Exists(outputPath))
            return true;

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(outputPath, result.Data);
        return true;
    }
}
