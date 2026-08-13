using System;
using System.Collections.Generic;
using System.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.Texture;

/// <summary>
/// Reads UE2 serialized texture objects from package exports.
/// </summary>
public sealed class Ue2TextureReader
{
    public enum TextureFormat : byte
    {
        P8 = 0, RGBA7 = 1, RGB16 = 2, DXT1 = 3,
        RGB8 = 4, RGBA8 = 5, NODATA = 6, DXT3 = 7,
        DXT5 = 8, L8 = 9, G16 = 10, RRRGGGBBB = 11,
    }

    public sealed class MipMap
    {
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public int USize { get; set; }
        public int VSize { get; set; }
        public byte UBits { get; set; }
        public byte VBits { get; set; }
    }

    public sealed class TextureInfo
    {
        public string Name { get; set; } = "";
        public TextureFormat Format { get; set; }
        public int USize { get; set; }
        public int VSize { get; set; }
        public int UClampMode { get; set; }
        public int VClampMode { get; set; }
        public List<MipMap> Mips { get; set; } = new();
        public byte[]? Palette { get; set; }
        /// <summary>Resolved package-local object path for the next AnimNext frame.</summary>
        public string? AnimNext { get; set; }
        public float MinFrameRate { get; set; }
        public float MaxFrameRate { get; set; }
        public byte PrimeCount { get; set; }
        public bool HasMipPixels => Mips.Count > 0 && Mips[0].Data.Length > 0;
    }

    private const byte InfoTypeMask = 0x0F;
    private const byte InfoSizeMask = 0x70;
    private const byte InfoArrayMask = 0x80;
    private const byte PropTypeStruct = 10;
    private const byte PropTypeBool = 3;
    private const byte PropTypeByte = 1;
    private const byte PropTypeFloat = 2;
    private const byte PropTypeObject = 5;

    private readonly UnrealPackage _pkg;

    public Ue2TextureReader(UnrealPackage package) { _pkg = package; }

    public TextureInfo? ReadTexture(ExportTableEntry export)
    {
        var name = _pkg.GetName(export.ObjectNameIndex);
        var className = _pkg.ResolveObjectIndex(export.ClassIndex);

        if (!className.Contains("Texture", StringComparison.OrdinalIgnoreCase) &&
            !className.Contains("LightMap", StringComparison.OrdinalIgnoreCase) &&
            !className.Contains("ShadowMap", StringComparison.OrdinalIgnoreCase))
            return null;

        var data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var info = new TextureInfo { Name = name };
        var r = new BinReader(data);
        // The "None" sentinel is the name table entry with text "None" (index 2 for default.utx).
        // We find it by using _pkg.GetName() comparisons.
        while (true)
        {
            int nameIdx = r.ReadCompactIndex();
            if (nameIdx >= 0 && nameIdx < _pkg.Names.Count &&
                string.Equals(_pkg.Names[nameIdx].Name, "None", StringComparison.OrdinalIgnoreCase))
                break;

            string propName = _pkg.GetName(nameIdx);
            byte infoB = r.ReadByte();
            byte ptype = (byte)(infoB & InfoTypeMask);

            // Struct property: skip struct name reference
            if (ptype == PropTypeStruct)
                r.ReadCompactIndex();

            int size = DeserializePackedSize(r, infoB & InfoSizeMask);

            // Bool value encoded in info byte
            if (ptype == PropTypeBool)
                continue;

            // Array index
            if ((infoB & InfoArrayMask) != 0)
                ReadArrayIndex(r);

            long valPos = r.Position;
            switch (propName)
            {
                case "Format":
                    info.Format = (TextureFormat)r.ReadByte();
                    break;
                case "USize":
                    info.USize = r.ReadInt32();
                    break;
                case "VSize":
                    info.VSize = r.ReadInt32();
                    break;
                case "UClamp":
                case "UClampMode":
                    info.UClampMode = r.ReadInt32();
                    break;
                case "VClamp":
                case "VClampMode":
                    info.VClampMode = r.ReadInt32();
                    break;
                case "AnimNext":
                    if (ptype == PropTypeObject)
                    {
                        int pos = (int)valPos;
                        int idx = ReadCompactIndexAt(data, ref pos);
                        if (idx != 0)
                        {
                            string path = _pkg.ResolveObjectIndex(new ObjectIndex(idx));
                            if (!string.IsNullOrEmpty(path)
                                && !path.Equals("None", StringComparison.OrdinalIgnoreCase))
                                info.AnimNext = path;
                        }
                    }
                    break;
                case "MinFrameRate":
                    if (ptype == PropTypeFloat && size >= 4)
                        info.MinFrameRate = BitConverter.ToSingle(data, (int)valPos);
                    break;
                case "MaxFrameRate":
                    if (ptype == PropTypeFloat && size >= 4)
                        info.MaxFrameRate = BitConverter.ToSingle(data, (int)valPos);
                    break;
                case "PrimeCount":
                    if (ptype == PropTypeByte && size >= 1)
                        info.PrimeCount = data[(int)valPos];
                    break;
            }

            r.Position = (int)(valPos + size);
        }

        // Lineage2 UMaterial native extras sit between tagged props and UTexture::Mips.
        // Port of UEViewer UnMaterial2.h UMaterial::Serialize (GAME_Lineage2).
        SkipLineage2MaterialExtras(r, _pkg.Summary.Version, _pkg.Summary.LicenseeVersion);

        // After properties (+ L2 material extras), read mipmaps.
        // Pass the export's SerialOffset because mip skipOffsets are absolute file positions.
        ReadMipMaps(r, info, export.SerialOffset);
        return info;
    }

    private static int ReadCompactIndexAt(byte[] d, ref int pos)
    {
        if (pos >= d.Length) return 0;
        int v = 0;
        byte b0 = d[pos++];
        if ((b0 & 0x40) != 0)
        {
            if (pos >= d.Length) return 0;
            byte b1 = d[pos++];
            if ((b1 & 0x80) != 0)
            {
                if (pos >= d.Length) return 0;
                byte b2 = d[pos++];
                if ((b2 & 0x80) != 0)
                {
                    if (pos >= d.Length) return 0;
                    byte b3 = d[pos++];
                    if ((b3 & 0x80) != 0)
                    {
                        if (pos >= d.Length) return 0;
                        byte b4 = d[pos++];
                        v = b4;
                    }
                    v = (v << 7) | (b3 & 0x7F);
                }
                v = (v << 7) | (b2 & 0x7F);
            }
            v = (v << 7) | (b1 & 0x7F);
        }
        v = (v << 6) | (b0 & 0x3F);
        return (b0 & 0x80) != 0 ? -v : v;
    }

    /// <summary>
    /// Skips Lineage2-specific UMaterial fields serialized after the property None sentinel.
    /// Without this, licensee ≥30 packages (e.g. aden_village_t, giran_village_t, L2Font)
    /// leave a ~1KB blob before the mip array and every texture looks like "zero mips".
    /// </summary>
    private static void SkipLineage2MaterialExtras(BinReader r, uint version, ushort licenseeVersion)
    {
        if (version < 123)
            return;

        // Reserved int (licensee 16..36)
        if (licenseeVersion >= 16 && licenseeVersion < 37)
            r.ReadInt32();

        // Pre-37 material/shader info blob (licensee 30..36)
        if (licenseeVersion >= 30 && licenseeVersion < 37)
        {
            if (licenseeVersion >= 33 && licenseeVersion < 36)
                r.ReadByte(); // MaterialInfo

            // TextureTranform, MAX_SAMPLER_NUM, MAX_TEXMAT_NUM, MAX_PASS_NUM, TwoPassRenderState, AlphaRef
            r.ReadByte();
            r.ReadByte();
            r.ReadByte();
            r.ReadByte();
            r.ReadByte();
            r.ReadByte();

            r.ReadInt32(); // SrcBlend
            r.ReadInt32(); // DestBlend
            r.ReadInt32(); // OverriddenFogColor

            // matTexMatrix[8] — each: b1, optional b2, then 126 padding bytes
            for (int i = 0; i < 8; i++)
            {
                r.ReadByte();
                if (licenseeVersion < 36)
                    r.ReadByte();
                r.Position += 126;
            }

            // FC_Color1/2 as 8 bytes in odd order, then 3 ints
            r.Position += 8;
            r.ReadInt32();
            r.ReadInt32();
            r.ReadInt32();

            for (int i = 0; i < 16; i++)
                SkipFString(r);

            SkipFString(r); // ShaderCode
        }

        // ShaderProperty + ShaderCode (licensee ≥37) — not needed for Interlude corpus yet
        if (licenseeVersion >= 37)
        {
            // Best-effort: leave unhandled; Interlude UTX tops out at licensee 30.
        }

        // MaterialCodeVersion as two uint16 (licensee ≥31)
        if (licenseeVersion >= 31)
        {
            r.ReadUInt16();
            r.ReadUInt16();
        }
    }

    private static void SkipFString(BinReader r)
    {
        int length = r.ReadCompactIndex();
        if (length > 0)
            r.Position += length;          // ANSI incl. null
        else if (length < 0)
            r.Position += (-length) * 2;   // UTF-16 incl. null
    }

    private static int DeserializePackedSize(BinReader r, int sizePack) => sizePack switch
    {
        0x00 => 1, 0x10 => 2, 0x20 => 4, 0x30 => 12, 0x40 => 16,
        0x50 => r.ReadByte(),
        0x60 => r.ReadUInt16(),
        0x70 => r.ReadInt32(),
        _ => throw new InvalidDataException($"Bad sizePack: 0x{sizePack:X2}")
    };

    private static void ReadArrayIndex(BinReader r)
    {
        byte b = r.ReadByte();
        if ((b & 0xC0) == 0xC0) { r.Position += 1; }       // 2-byte index
        else if ((b & 0x80) != 0) { r.Position += 3; }      // 4-byte index
        // else single-byte index, already consumed
    }

    private static void ReadMipMaps(BinReader r, TextureInfo info, int exportOffset)
    {
        // TArray<FMipmap>: compact-index count, then each FMipmap =
        // TLazyArray (SkipPos int32 + TArray bytes) + USize + VSize + UBits + VBits.
        // Legacy fallback: some older paths left a zero int before count; if the first
        // count reads 0, retry after +4 (harmless when Lineage2 extras already skipped).
        int sentinelEnd = r.Position;
        if (sentinelEnd >= r.Length) return;

        int count = r.ReadCompactIndex();

        if (count == 0 && sentinelEnd + 4 < r.Length)
        {
            r.Position = sentinelEnd + 4;
            count = r.ReadCompactIndex();
        }

        if (count <= 0 || count > 16) return;

        for (int i = 0; i < count; i++)
        {
            if (r.Position + 4 > r.Length) break;
            int skipOffset = r.ReadInt32();
            int elemCount = r.ReadCompactIndex();
            if (elemCount < 0 || elemCount > 50_000_000) break;
            if (r.Position + elemCount > r.Length) break;

            byte[] data = r.ReadBytes(elemCount);

            // Prefer SkipPos when it lands inside this export; otherwise USize follows data.
            int relativeSkip = skipOffset - exportOffset;
            if (relativeSkip >= 0 && relativeSkip + 10 <= r.Length)
                r.Position = relativeSkip;
            else if (r.Position + 10 > r.Length)
                break;

            if (r.Position + 10 > r.Length) break;

            info.Mips.Add(new MipMap
            {
                Data = data,
                USize = r.ReadInt32(),
                VSize = r.ReadInt32(),
                UBits = r.ReadByte(),
                VBits = r.ReadByte(),
            });
        }
    }
}

/// <summary>Minimal binary reader over a byte array.</summary>
internal sealed class BinReader
{
    private readonly byte[] _d;
    private int _p;
    public int Position { get => _p; set => _p = Math.Clamp(value, 0, _d.Length); }
    public int Length => _d.Length;
    public BinReader(byte[] data) { _d = data; _p = 0; }

    public byte ReadByte() => _d[_p++];
    public byte[] ReadBytes(int n) { var r = new byte[n]; Array.Copy(_d, _p, r, 0, n); _p += n; return r; }

    public int ReadCompactIndex()
    {
        int v = 0;
        byte b0 = ReadByte();
        if ((b0 & 0x40) != 0)
        {
            byte b1 = ReadByte();
            if ((b1 & 0x80) != 0)
            {
                byte b2 = ReadByte();
                if ((b2 & 0x80) != 0)
                {
                    byte b3 = ReadByte();
                    if ((b3 & 0x80) != 0) { byte b4 = ReadByte(); v = b4; }
                    v = (v << 7) | (b3 & 0x7F);
                }
                v = (v << 7) | (b2 & 0x7F);
            }
            v = (v << 7) | (b1 & 0x7F);
        }
        v = (v << 6) | (b0 & 0x3F);
        return (b0 & 0x80) != 0 ? -v : v;
    }

    public int ReadInt32() { var b = ReadBytes(4); return BitConverter.ToInt32(b, 0); }
    public ushort ReadUInt16() { var b = ReadBytes(2); return BitConverter.ToUInt16(b, 0); }
}
