using L2.UnrealPackageReader;

namespace L2.Convert.Map;

public sealed class FPolyData
{
    public int NumVertices { get; set; }
    public float BaseX, BaseY, BaseZ;
    public float NormalX, NormalY, NormalZ;
    public float TextureUX, TextureUY, TextureUZ;
    public float TextureVX, TextureVY, TextureVZ;
    public float[] Vertices { get; set; } = Array.Empty<float>(); // xyz * NumVertices
    public uint PolyFlags { get; set; }
    public string? Material { get; set; }
    public float LightMapScale { get; set; } = 32f;
}

public sealed class PolysData
{
    public string Name { get; set; } = "";
    public List<FPolyData> Polys { get; set; } = new();
}

/// <summary>
/// Reads UPolys exports: Super props → DbNum/DbMax INT32 → FPoly[].
/// </summary>
public static class UnrPolysReader
{
    // Common invis / non-solid flags (UE2 EPolyFlags) — see Engine/Inc/UnObj.h
    public const uint PfInvisible = 0x00000001;
    public const uint PfMasked = 0x00000002;
    public const uint PfTranslucent = 0x00000004;
    public const uint PfNotSolid = 0x00000008;
    public const uint PfFakeBackdrop = 0x00000080;
    public const uint PfTwoSided = 0x00000100;
    public const uint PfAlphaTexture = 0x00001000;
    public const uint PfUnlit = 0x00400000;
    public const uint PfPortal = 0x04000000;

    public static PolysData? Read(UnrealPackage pkg, ExportTableEntry export)
    {
        byte[] data = pkg.ReadObjectData(export);
        if (data.Length < 9) return null;

        int pos = 0;
        // Skip tagged props until None
        var tagReader = new TaggedPropertyReader(data, pkg, 0);
        var props = new Dictionary<string, TaggedPropertyReader.PropValue>();
        if (!tagReader.ReadProperties(props))
        {
            // Still try from reported position if we hit None mid-way
        }
        pos = tagReader.Position;
        if (pos + 8 > data.Length) return null;

        int dbNum = BitConverter.ToInt32(data, pos); pos += 4;
        int dbMax = BitConverter.ToInt32(data, pos); pos += 4;
        if (dbNum < 0 || dbNum > 100_000) return null;

        var result = new PolysData { Name = pkg.GetName(export.ObjectNameIndex) };
        uint version = pkg.Summary.Version;
        ushort licensee = pkg.Summary.LicenseeVersion;

        for (int i = 0; i < dbNum; i++)
        {
            if (pos >= data.Length) break;
            if (!TryReadFPoly(data, ref pos, pkg, version, licensee, out var poly))
                break;
            result.Polys.Add(poly);
        }

        return result;
    }

    private static bool TryReadFPoly(
        byte[] data,
        ref int pos,
        UnrealPackage pkg,
        uint version,
        ushort licensee,
        out FPolyData poly)
    {
        poly = new FPolyData();
        int numVerts = ReadCompactIndex(data, ref pos);
        if (numVerts < 0 || numVerts > 16) return false;
        if (pos + 48 + numVerts * 12 + 4 > data.Length) return false;

        poly.NumVertices = numVerts;
        poly.BaseX = BitConverter.ToSingle(data, pos); pos += 4;
        poly.BaseY = BitConverter.ToSingle(data, pos); pos += 4;
        poly.BaseZ = BitConverter.ToSingle(data, pos); pos += 4;
        poly.NormalX = BitConverter.ToSingle(data, pos); pos += 4;
        poly.NormalY = BitConverter.ToSingle(data, pos); pos += 4;
        poly.NormalZ = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureUX = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureUY = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureUZ = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureVX = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureVY = BitConverter.ToSingle(data, pos); pos += 4;
        poly.TextureVZ = BitConverter.ToSingle(data, pos); pos += 4;

        poly.Vertices = new float[numVerts * 3];
        for (int v = 0; v < numVerts; v++)
        {
            poly.Vertices[v * 3] = BitConverter.ToSingle(data, pos); pos += 4;
            poly.Vertices[v * 3 + 1] = BitConverter.ToSingle(data, pos); pos += 4;
            poly.Vertices[v * 3 + 2] = BitConverter.ToSingle(data, pos); pos += 4;
        }

        poly.PolyFlags = BitConverter.ToUInt32(data, pos); pos += 4;
        ReadCompactIndex(data, ref pos); // Actor
        int matIdx = ReadCompactIndex(data, ref pos);
        ReadCompactIndex(data, ref pos); // ItemName
        ReadCompactIndex(data, ref pos); // iLink
        ReadCompactIndex(data, ref pos); // iBrushPoly

        // UE stock: LightMapScale on FPoly for versions [106, 300).
        if (version >= 106 && version < 300 && pos + 4 <= data.Length)
        {
            poly.LightMapScale = BitConverter.ToSingle(data, pos);
            pos += 4;
        }

        // Interlude FPoly<< (engine.dll FUN_105ea240): after LightMapScale,
        // LicenseeVer > 0x15 serializes a 4-byte trailer (ShadowMapScale / L2 field).
        // Wrong gate desyncs the FPoly array (only face[0] per Polys export).
        if (licensee > 0x15 && pos + 4 <= data.Length)
        {
            pos += 4;
        }

        var matOi = new ObjectIndex(matIdx);
        poly.Material = matOi.IsNull ? null : ObjectPathResolver.Resolve(pkg, matOi);
        return true;
    }

    private static int ReadCompactIndex(byte[] d, ref int pos)
    {
        if (pos >= d.Length) return -1;
        int v = 0;
        byte b0 = d[pos++];
        if ((b0 & 0x40) != 0)
        {
            if (pos >= d.Length) return -1;
            byte b1 = d[pos++];
            if ((b1 & 0x80) != 0)
            {
                if (pos >= d.Length) return -1;
                byte b2 = d[pos++];
                if ((b2 & 0x80) != 0)
                {
                    if (pos >= d.Length) return -1;
                    byte b3 = d[pos++];
                    if ((b3 & 0x80) != 0)
                    {
                        if (pos >= d.Length) return -1;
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
}
