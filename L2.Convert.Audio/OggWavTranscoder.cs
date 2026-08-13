using System.Buffers.Binary;
using System.Text;
using NVorbis;

namespace L2.Convert.Audio;

/// <summary>
/// Decodes Ogg Vorbis to PCM WAV. Used for legacy Interlude music that Unity FSBTool
/// cannot import (old codebook setup <c>\x05vorbis\x13BCV</c> / Floor-0 era streams).
/// </summary>
public static class OggWavTranscoder
{
    /// <summary>
    /// True when the bitstream uses a Vorbis setup Unity's FSBTool fails to decode.
    /// Modern Interlude/voice files use codebook-count byte <c>0x29</c> after <c>\x05vorbis</c>;
    /// legacy music uses <c>0x13</c> / <c>0x11</c> etc. and must be WAV for Unity.
    /// </summary>
    public static bool NeedsUnityWavTranscode(ReadOnlySpan<byte> oggBytes)
    {
        int i = IndexOf(oggBytes, "\x05vorbis"u8);
        if (i < 0 || i + 10 >= oggBytes.Length)
            return true; // unknown layout — prefer WAV

        byte codebookCountMinus1 = oggBytes[i + 7];
        bool hasBcv = oggBytes[i + 8] == (byte)'B'
                      && oggBytes[i + 9] == (byte)'C'
                      && oggBytes[i + 10] == (byte)'V';

        // Empirically: FSBTool accepts 0x29+BCV; rejects 0x13/0x11+BCV.
        return !(hasBcv && codebookCountMinus1 == 0x29);
    }

    public static void TranscodeFileToWav(string oggPath, string wavPath)
    {
        using var reader = new VorbisReader(oggPath);
        string? dir = Path.GetDirectoryName(wavPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var fs = File.Create(wavPath);
        Span<byte> header = stackalloc byte[44];
        fs.Write(header);

        long dataBytes = 0;
        int channels = reader.Channels;
        int sampleRate = reader.SampleRate;
        var floatBuf = new float[channels * sampleRate]; // ~1s
        var pcmBuf = new byte[floatBuf.Length * sizeof(short)];

        int read;
        while ((read = reader.ReadSamples(floatBuf, 0, floatBuf.Length)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                short s = (short)Math.Clamp((int)(floatBuf[i] * 32767f), short.MinValue, short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(pcmBuf.AsSpan(i * 2, 2), s);
            }

            fs.Write(pcmBuf, 0, read * sizeof(short));
            dataBytes += read * sizeof(short);
        }

        WriteWavHeader(header, channels, sampleRate, dataBytes);
        fs.Position = 0;
        fs.Write(header);
    }

    public static void TranscodeBytesToWav(byte[] oggBytes, string wavPath)
    {
        string temp = Path.Combine(Path.GetTempPath(), "l2-ogg-" + Guid.NewGuid().ToString("N") + ".ogg");
        try
        {
            File.WriteAllBytes(temp, oggBytes);
            TranscodeFileToWav(temp, wavPath);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* ignore */ }
        }
    }

    private static void WriteWavHeader(Span<byte> header, int channels, int sampleRate, long dataBytes)
    {
        Encoding.ASCII.GetBytes("RIFF").CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], (int)(36 + dataBytes));
        Encoding.ASCII.GetBytes("WAVE").CopyTo(header[8..]);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(header[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        Encoding.ASCII.GetBytes("data").CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], (int)dataBytes);
    }

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack[i..].StartsWith(needle))
                return i;
        }

        return -1;
    }
}
