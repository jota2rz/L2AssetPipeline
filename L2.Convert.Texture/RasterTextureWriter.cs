using System;
using System.IO;
using Pfim;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using static L2.Convert.Texture.Ue2TextureReader;

namespace L2.Convert.Texture;

/// <summary>
/// Writes raster formats (TGA, PNG) from UE2 texture data.
/// TGA is the recommended Unity format — preserves RGBA channels with a
/// simple header, no decoder-dependent color ordering.
///
/// Color ordering: Pfim's DDS decoder outputs BGRA byte order regardless
/// of the ImageFormat enum. We always swap BGRA→RGBA after Pfim decode.
/// TGA writer then converts RGBA→BGRA for the file format.
/// P8 textures bypass Pfim entirely.
/// </summary>
internal static class RasterTextureWriter
{
    public static void Write(string outputPath, TextureInfo texture, TextureOutputFormat format)
    {
        DecodeToRgba(texture, out var rgba, out var width, out var height);

        switch (format)
        {
            case TextureOutputFormat.Tga:
                WriteTgaFile(outputPath, rgba, width, height);
                break;
            case TextureOutputFormat.Png:
                WritePngFile(outputPath, rgba, width, height);
                break;
            default:
                throw new NotSupportedException($"Raster writer does not support format '{format}'.");
        }
    }

    // ── TGA writer ──────────────────────────────────────────────

    /// <summary>
    /// Writes uncompressed 32-bit RGBA TGA (top-left origin).
    /// Input: RGBA byte order. Output: BGRA byte order (TGA native).
    /// </summary>
    private static void WriteTgaFile(string outputPath, byte[] rgba, int width, int height)
    {
        using var fs = File.Create(outputPath);
        using var bw = new BinaryWriter(fs);

        // 18-byte TGA header
        bw.Write((byte)0);   // ID length
        bw.Write((byte)0);   // color map type
        bw.Write((byte)2);   // image type (uncompressed true-color)
        bw.Write((ushort)0); // color map origin
        bw.Write((ushort)0); // color map length
        bw.Write((byte)0);   // color map depth
        bw.Write((ushort)0); // x origin
        bw.Write((ushort)0); // y origin
        bw.Write((ushort)width);
        bw.Write((ushort)height);
        bw.Write((byte)32);  // bits per pixel
        bw.Write((byte)0x28); // 8-bit alpha, top-left origin

        // TGA expects BGRA. Convert from our RGBA.
        for (var i = 0; i < rgba.Length; i += 4)
        {
            bw.Write(rgba[i + 2]); // B
            bw.Write(rgba[i + 1]); // G
            bw.Write(rgba[i + 0]); // R
            bw.Write(rgba[i + 3]); // A
        }
    }

    // ── PNG writer ──────────────────────────────────────────────

    private static void WritePngFile(string outputPath, byte[] rgba, int width, int height)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        image.SaveAsPng(outputPath);
    }

    // ── Decode pipeline ─────────────────────────────────────────

    /// <summary>
    /// Decodes texture mip 0 to RGBA pixel data.
    /// DXT/RGBA8: DDS → Pfim → BGRA→RGBA swap.
    /// P8: direct decode (bypasses Pfim).
    /// </summary>
    private static void DecodeToRgba(TextureInfo texture, out byte[] rgba, out int width, out int height)
    {
        // P8 bypasses Pfim entirely
        if (texture.Format == TextureFormat.P8 && texture.Mips.Count > 0)
        {
            DecodeP8Direct(texture, out rgba, out width, out height);
            return;
        }

        // G16 bypasses Pfim (Pfim doesn't support 16-bit single-channel DDS)
        if (texture.Format == TextureFormat.G16 && texture.Mips.Count > 0)
        {
            DecodeG16Direct(texture, out rgba, out width, out height);
            return;
        }

        // DXT and RGBA8: use Pfim via DDS roundtrip
        using var ddsStream = new MemoryStream();
        DdsWriter.Write(ddsStream, texture);
        ddsStream.Position = 0;

        Pfim.IImage image;
        try
        {
            image = Pfimage.FromStream(ddsStream);
        }
        catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Pfim decode failed for '{texture.Name}' (format {texture.Format}): {ex.Message}", ex);
        }

        width = image.Width;
        height = image.Height;
        int pixelCount = width * height;
        rgba = new byte[pixelCount * 4];

        // Pfim always outputs BGRA byte order (regardless of ImageFormat enum value).
        // Swap B↔R to get true RGBA.
        switch (image.Format)
        {
            case ImageFormat.Rgb24:
                ExpandBgr24ToRgba32(image.Data, rgba, pixelCount);
                break;
            default:
                CopyBgra32ToRgba32(image.Data, rgba, pixelCount);
                break;
        }
    }

    // ── P8 direct decode (no Pfim) ──────────────────────────────

    /// <summary>
    /// Direct RGBA expansion for P8 indexed textures.
    /// UE2 palette is serialized as RGBA (UColor.Deserialize reads R,G,B,A).
    /// When no palette is available, uses a grayscale ramp.
    /// </summary>
    private static void DecodeP8Direct(TextureInfo texture, out byte[] rgba, out int width, out int height)
    {
        var mip = texture.Mips[0];
        width = mip.USize;
        height = mip.VSize;
        int pixelCount = width * height;
        rgba = new byte[pixelCount * 4];

        bool hasPalette = texture.Palette != null && texture.Palette.Length >= 1024;

        for (int i = 0; i < pixelCount && i < mip.Data.Length; i++)
        {
            if (hasPalette)
            {
                int idx = mip.Data[i] * 4;
                if (idx + 3 < texture.Palette!.Length)
                {
                    // UE2 serialized palette: R, G, B, A
                    rgba[i * 4 + 0] = texture.Palette[idx + 0]; // R
                    rgba[i * 4 + 1] = texture.Palette[idx + 1]; // G
                    rgba[i * 4 + 2] = texture.Palette[idx + 2]; // B
                    rgba[i * 4 + 3] = texture.Palette[idx + 3]; // A
                }
            }
            else
            {
                byte v = mip.Data[i];
                rgba[i * 4 + 0] = v;
                rgba[i * 4 + 1] = v;
                rgba[i * 4 + 2] = v;
                rgba[i * 4 + 3] = 255;
            }
        }
    }

    // ── Pixel format helpers ────────────────────────────────────

    /// <summary>BGRA → RGBA swap (Pfim output correction).</summary>
    private static void CopyBgra32ToRgba32(byte[] src, byte[] dst, int pixels)
    {
        for (var i = 0; i < pixels; i++)
        {
            var s = i * 4;
            var d = i * 4;
            dst[d + 0] = src[s + 2]; // R ← B
            dst[d + 1] = src[s + 1]; // G ← G
            dst[d + 2] = src[s + 0]; // B ← R
            dst[d + 3] = src[s + 3]; // A ← A
        }
    }

    /// <summary>BGR24 → RGBA32 (expand + swap).</summary>
    private static void ExpandBgr24ToRgba32(byte[] src, byte[] dst, int pixels)
    {
        for (var i = 0; i < pixels; i++)
        {
            var s = i * 3;
            var d = i * 4;
            dst[d + 0] = src[s + 2]; // R ← B
            dst[d + 1] = src[s + 1]; // G ← G
            dst[d + 2] = src[s + 0]; // B ← R
            dst[d + 3] = 255;
        }
    }

    // ── G16 direct decode (no Pfim) ─────────────────────────────

    /// <summary>
    /// Decodes G16 (16-bit single-channel grayscale) directly to RGBA.
    /// G16 is used for terrain heightmaps and single-channel mask data.
    /// Each pixel is 2 bytes (little-endian uint16), normalized to 0-255.
    /// Output: grayscale RGBA (R=G=B=normalized value, A=255).
    /// </summary>
    private static void DecodeG16Direct(TextureInfo texture, out byte[] rgba, out int width, out int height)
    {
        var mip = texture.Mips[0];
        width = mip.USize;
        height = mip.VSize;
        int pixelCount = width * height;
        rgba = new byte[pixelCount * 4];

        // G16 data: each pixel is 2 bytes little-endian uint16.
        // Normalize to 8-bit by taking the high byte (>> 8).
        for (int i = 0; i < pixelCount && i * 2 + 1 < mip.Data.Length; i++)
        {
            ushort value = (ushort)(mip.Data[i * 2] | (mip.Data[i * 2 + 1] << 8));
            byte v = (byte)(value >> 8); // Keep high 8 bits for best precision
            rgba[i * 4 + 0] = v;
            rgba[i * 4 + 1] = v;
            rgba[i * 4 + 2] = v;
            rgba[i * 4 + 3] = 255;
        }
    }
}