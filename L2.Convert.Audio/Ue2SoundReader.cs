using L2.UnrealPackageReader;

namespace L2.Convert.Audio;

/// <summary>
/// Reads UE2 <c>USound</c> exports: tagged props → FileType (FName) → TLazyArray&lt;byte&gt; raw audio.
/// Interlude UAX stores RIFF WAVE payloads with FileType <c>WAV</c>.
/// </summary>
public sealed class Ue2SoundReader
{
    public sealed class SoundInfo
    {
        public string Name { get; init; } = "";
        public string FileType { get; init; } = "";
        public byte[] Data { get; init; } = Array.Empty<byte>();
    }

    private readonly UnrealPackage _pkg;

    public Ue2SoundReader(UnrealPackage package) => _pkg = package;

    public SoundInfo? ReadSound(ExportTableEntry export)
    {
        string className = _pkg.ResolveObjectIndex(export.ClassIndex);
        if (!IsSoundClass(className))
            return null;

        string name = _pkg.GetName(export.ObjectNameIndex);
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0)
            return null;

        var r = new BinReader(data);
        SkipTaggedProperties(r);

        if (r.Position >= r.Length)
            return null;

        int fileTypeIdx = r.ReadCompactIndex();
        string fileType = _pkg.GetName(fileTypeIdx);

        // TLazyArray<byte>: absolute SkipPos + TArray (count + bytes)
        if (r.Position + 4 > r.Length)
            return null;

        r.ReadInt32(); // SkipPos (absolute file offset past this array)
        int elemCount = r.ReadCompactIndex();
        if (elemCount <= 0 || r.Position + elemCount > r.Length)
            return null;

        byte[] raw = r.ReadBytes(elemCount);
        return new SoundInfo
        {
            Name = name,
            FileType = fileType,
            Data = raw,
        };
    }

    private static bool IsSoundClass(string className)
    {
        // Class is often an import: "Sound (Import[0])"
        int paren = className.IndexOf(' ', StringComparison.Ordinal);
        string bare = paren > 0 ? className[..paren] : className;
        return bare.Equals("Sound", StringComparison.OrdinalIgnoreCase)
               || bare.Equals("Music", StringComparison.OrdinalIgnoreCase);
    }

    private void SkipTaggedProperties(BinReader r)
    {
        const byte infoTypeMask = 0x0F;
        const byte infoSizeMask = 0x70;
        const byte infoArrayMask = 0x80;
        const byte propTypeStruct = 10;
        const byte propTypeBool = 3;

        while (r.Position < r.Length)
        {
            int nameIdx = r.ReadCompactIndex();
            if (nameIdx >= 0 && nameIdx < _pkg.Names.Count
                && string.Equals(_pkg.Names[nameIdx].Name, "None", StringComparison.OrdinalIgnoreCase))
                return;

            if (r.Position >= r.Length)
                return;

            byte infoB = r.ReadByte();
            byte ptype = (byte)(infoB & infoTypeMask);

            if (ptype == propTypeStruct)
                r.ReadCompactIndex();

            int size = DeserializePackedSize(r, infoB & infoSizeMask);

            if (ptype == propTypeBool)
                continue;

            if ((infoB & infoArrayMask) != 0)
                ReadArrayIndex(r);

            r.Position += size;
        }
    }

    private static int DeserializePackedSize(BinReader r, int sizePack) => sizePack switch
    {
        0x00 => 1,
        0x10 => 2,
        0x20 => 4,
        0x30 => 12,
        0x40 => 16,
        0x50 => r.ReadByte(),
        0x60 => r.ReadUInt16(),
        0x70 => r.ReadInt32(),
        _ => throw new InvalidDataException($"Bad property sizePack: 0x{sizePack:X2}"),
    };

    private static void ReadArrayIndex(BinReader r)
    {
        byte b = r.ReadByte();
        if ((b & 0xC0) == 0xC0) r.Position += 1;
        else if ((b & 0x80) != 0) r.Position += 3;
    }
}

/// <summary>Minimal binary reader over a byte array.</summary>
internal sealed class BinReader
{
    private readonly byte[] _d;
    private int _p;

    public int Position
    {
        get => _p;
        set => _p = Math.Clamp(value, 0, _d.Length);
    }

    public int Length => _d.Length;

    public BinReader(byte[] data)
    {
        _d = data;
        _p = 0;
    }

    public byte ReadByte() => _d[_p++];

    public byte[] ReadBytes(int n)
    {
        var r = new byte[n];
        Array.Copy(_d, _p, r, 0, n);
        _p += n;
        return r;
    }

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
                    if ((b3 & 0x80) != 0)
                    {
                        byte b4 = ReadByte();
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

    public int ReadInt32()
    {
        var b = ReadBytes(4);
        return BitConverter.ToInt32(b, 0);
    }

    public ushort ReadUInt16()
    {
        var b = ReadBytes(2);
        return BitConverter.ToUInt16(b, 0);
    }
}
