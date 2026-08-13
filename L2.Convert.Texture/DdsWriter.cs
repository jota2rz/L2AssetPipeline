using System;
using System.IO;
using static L2.Convert.Texture.Ue2TextureReader;

namespace L2.Convert.Texture;

/// <summary>
/// Writes DDS (DirectDraw Surface) files from UE2 texture data.
/// Supports DXT1, DXT3, DXT5, RGBA8, and P8 (paletted, converted to RGBA32).
/// </summary>
public static class DdsWriter
{
    // DDS pixel format flags
    private const uint DDPF_FOURCC = 0x00000004;
    private const uint DDPF_RGB = 0x00000040;
    private const uint DDPF_RGBA = 0x00000041;
    private const uint DDPF_ALPHAPIXELS = 0x00000001;

    // DDS header flags
    private const uint DDSD_CAPS = 0x00000001;
    private const uint DDSD_HEIGHT = 0x00000002;
    private const uint DDSD_WIDTH = 0x00000004;
    private const uint DDSD_PITCH = 0x00000008;
    private const uint DDSD_PIXELFORMAT = 0x00001000;
    private const uint DDSD_MIPMAPCOUNT = 0x00020000;
    private const uint DDSD_LINEARSIZE = 0x00080000;

    // DDS caps
    private const uint DDSCAPS_TEXTURE = 0x00001000;
    private const uint DDSCAPS_MIPMAP = 0x00400008;
    private const uint DDSCAPS_COMPLEX = 0x00000008;

    /// <summary>Writes a DDS file from the parsed texture info.</summary>
    public static void Write(string outputPath, TextureInfo texture)
    {
        using var fs = File.Create(outputPath);
        Write(fs, texture);
    }

    /// <summary>Writes a DDS payload to a stream from the parsed texture info.</summary>
    public static void Write(Stream output, TextureInfo texture)
    {
        using var bw = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);

        // DDS magic
        bw.Write(0x20534444u); // "DDS "

        // DDS_HEADER (124 bytes)
        WriteHeader(bw, texture);

        // Pixel data (mipmaps)
        WritePixelData(bw, texture);
    }

    private static void WriteHeader(BinaryWriter bw, TextureInfo tex)
    {
        int mipCount = tex.Mips.Count;
        int width = tex.Mips.Count > 0 ? tex.Mips[0].USize : tex.USize;
        int height = tex.Mips.Count > 0 ? tex.Mips[0].VSize : tex.VSize;

        bool isCompressed = tex.Format is TextureFormat.DXT1 or TextureFormat.DXT3 or TextureFormat.DXT5;
        bool needsPaletteExpand = tex.Format == TextureFormat.P8;

        // If P8, we'll expand to RGBA8 - compute output dimensions from first mip
        if (needsPaletteExpand && tex.Mips.Count > 0)
        {
            width = tex.Mips[0].USize;
            height = tex.Mips[0].VSize;
        }

        int pitchOrLinearSize;
        if (isCompressed)
        {
            // Linear size for compressed textures
            pitchOrLinearSize = ComputeCompressedSize(width, height, tex.Format);
        }
        else
        {
            pitchOrLinearSize = width * 4; // RGBA8 pitch
        }

        // dwSize
        bw.Write(124u);

        // dwFlags
        uint flags = DDSD_CAPS | DDSD_HEIGHT | DDSD_WIDTH | DDSD_PIXELFORMAT;
        if (isCompressed)
            flags |= DDSD_LINEARSIZE;
        else
            flags |= DDSD_PITCH;
        if (mipCount > 1)
            flags |= DDSD_MIPMAPCOUNT;
        bw.Write(flags);

        // dwHeight, dwWidth
        bw.Write((uint)height);
        bw.Write((uint)width);

        // dwPitchOrLinearSize
        bw.Write((uint)pitchOrLinearSize);

        // dwDepth
        bw.Write(0u);

        // dwMipMapCount
        bw.Write((uint)(mipCount > 1 ? mipCount : 1));

        // dwReserved1[11]
        for (int i = 0; i < 11; i++)
            bw.Write(0u);

        // DDS_PIXELFORMAT (32 bytes)
        WritePixelFormat(bw, tex, isCompressed);

        // dwCaps
        uint caps = DDSCAPS_TEXTURE;
        if (mipCount > 1)
            caps |= DDSCAPS_COMPLEX | DDSCAPS_MIPMAP;
        bw.Write(caps);

        // dwCaps2-4
        bw.Write(0u); // dwCaps2
        bw.Write(0u); // dwCaps3
        bw.Write(0u); // dwCaps4

        // dwReserved2
        bw.Write(0u);
    }

    private static void WritePixelFormat(BinaryWriter bw, TextureInfo tex, bool isCompressed)
    {
        // dwSize
        bw.Write(32u);

        if (isCompressed)
        {
            // Compressed: use FOURCC
            bw.Write(DDPF_FOURCC); // dwFlags
            bw.Write(GetFourCC(tex.Format)); // dwFourCC
            bw.Write(0u); // dwRGBBitCount
            bw.Write(0u); // dwRBitMask
            bw.Write(0u); // dwGBitMask
            bw.Write(0u); // dwBBitMask
            bw.Write(0u); // dwABitMask
        }
        else
        {
            // Uncompressed RGBA8
            bw.Write(DDPF_RGBA); // dwFlags
            bw.Write(0u); // dwFourCC
            bw.Write(32u); // dwRGBBitCount
            bw.Write(0x000000FFu); // dwRBitMask
            bw.Write(0x0000FF00u); // dwGBitMask
            bw.Write(0x00FF0000u); // dwBBitMask
            bw.Write(0xFF000000u); // dwABitMask
        }
    }

    private static uint GetFourCC(TextureFormat format) => format switch
    {
        TextureFormat.DXT1 => 0x31545844u, // "DXT1"
        TextureFormat.DXT3 => 0x33545844u, // "DXT3"
        TextureFormat.DXT5 => 0x35545844u, // "DXT5"
        _ => 0u
    };

    private static void WritePixelData(BinaryWriter bw, TextureInfo tex)
    {
        if (tex.Format == TextureFormat.P8)
        {
            WriteP8PixelData(bw, tex);
            return;
        }

        // For compressed and uncompressed formats, write mip data directly
        foreach (var mip in tex.Mips)
        {
            bw.Write(mip.Data);
        }
    }

    private static void WriteP8PixelData(BinaryWriter bw, TextureInfo tex)
    {
        // P8 indexed textures need palette expansion to RGBA32.
        // When no palette is available, use a grayscale ramp (index i → RGB(i,i,i)).
        foreach (var mip in tex.Mips)
        {
            int pixelCount = mip.Data.Length;
            var rgba = new byte[pixelCount * 4];
            if (tex.Palette != null && tex.Palette.Length >= 1024)
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    int paletteIdx = mip.Data[i] * 4;
                    if (paletteIdx + 3 < tex.Palette.Length)
                    {
                        rgba[i * 4 + 0] = tex.Palette[paletteIdx + 2]; // R
                        rgba[i * 4 + 1] = tex.Palette[paletteIdx + 1]; // G
                        rgba[i * 4 + 2] = tex.Palette[paletteIdx + 0]; // B
                        rgba[i * 4 + 3] = tex.Palette[paletteIdx + 3]; // A
                    }
                }
            }
            else
            {
                // No palette — use grayscale fallback
                for (int i = 0; i < pixelCount; i++)
                {
                    byte v = mip.Data[i];
                    rgba[i * 4 + 0] = v;
                    rgba[i * 4 + 1] = v;
                    rgba[i * 4 + 2] = v;
                    rgba[i * 4 + 3] = 255;
                }
            }
            bw.Write(rgba);
        }
    }

    private static int ComputeCompressedSize(int width, int height, TextureFormat format)
    {
        int blockSize = format switch
        {
            TextureFormat.DXT1 => 8,
            TextureFormat.DXT3 => 16,
            TextureFormat.DXT5 => 16,
            _ => 16
        };
        int blocksWide = Math.Max(1, (width + 3) / 4);
        int blocksHigh = Math.Max(1, (height + 3) / 4);
        return blocksWide * blocksHigh * blockSize;
    }
}