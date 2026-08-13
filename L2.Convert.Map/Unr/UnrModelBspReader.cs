using L2.UnrealPackageReader;

namespace L2.Convert.Map;

public sealed class BspVert
{
    public int PVertex;
    public int ISide;
}

public sealed class BspNode
{
    public float PlaneX, PlaneY, PlaneZ, PlaneW;
    public int IVertPool;
    public int ISurf;
    public int IBack, IFront, IPlane;
    public byte NumVertices;
    public byte NodeFlags;
}

public sealed class BspSurf
{
    public string? Material;
    public uint PolyFlags;
    public int PBase;
    public int VNormal;
    public int VTextureU;
    public int VTextureV;
    public float PlaneX, PlaneY, PlaneZ, PlaneW;
    public float LightMapScale = 32f;
}

/// <summary>
/// Level (or brush) <c>UModel</c> BSP tables from Interlude UNR (pkg v123).
/// Layouts from UT2004 <c>UnModel.cpp</c> / <c>UnObj.h</c> (same serialize as L2Editor headers).
/// </summary>
public sealed class ModelBspData
{
    public string Name { get; set; } = "";
    public List<(float X, float Y, float Z)> Vectors { get; } = new();
    public List<(float X, float Y, float Z)> Points { get; } = new();
    public List<BspNode> Nodes { get; } = new();
    public List<BspSurf> Surfs { get; } = new();
    public List<BspVert> Verts { get; } = new();
}

/// <summary>
/// Reads compiled <c>UModel</c> BSP (Vectors/Points/Nodes/Surfs/Verts) after UObject props + UPrimitive bound.
/// </summary>
public static class UnrModelBspReader
{
    /// <summary>
    /// Prefer the Level's Model when resolvable; otherwise the Model export with the most BSP nodes
    /// (client UNR Level URL blob is awkward — TI maps still have one dominant world Model).
    /// </summary>
    public static ExportTableEntry? FindLevelModelExport(UnrealPackage pkg)
    {
        ExportTableEntry? best = null;
        int bestNodes = -1;
        long bestLen = -1;

        foreach (var export in pkg.Exports)
        {
            if (!UnrActorReader.ClassShortName(pkg, export)
                    .Equals("Model", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!TryPeekNodeCount(pkg, export, out int nodes, out long len))
                continue;

            if (nodes > bestNodes || (nodes == bestNodes && len > bestLen))
            {
                bestNodes = nodes;
                bestLen = len;
                best = export;
            }
        }

        return bestNodes > 0 ? best : null;
    }

    public static ModelBspData? Read(UnrealPackage pkg, ExportTableEntry export)
    {
        byte[] data = pkg.ReadObjectData(export);
        if (data.Length < 50) return null;

        var tag = new TaggedPropertyReader(data, pkg, 0);
        var props = new Dictionary<string, TaggedPropertyReader.PropValue>();
        tag.ReadProperties(props);
        int pos = tag.Position;

        // UPrimitive: FBox (Min+Max+IsValid BYTE) + FSphere (XYZ + W).
        if (pos + 24 + 1 + 16 > data.Length) return null;
        pos += 24 + 1 + 16;

        uint version = pkg.Summary.Version;
        var result = new ModelBspData { Name = pkg.GetName(export.ObjectNameIndex) };

        if (!TryReadVectorArray(data, ref pos, result.Vectors)) return null;
        if (!TryReadVectorArray(data, ref pos, result.Points)) return null;
        if (!TryReadNodeArray(data, ref pos, version, result.Nodes)) return null;
        if (!TryReadSurfArray(data, ref pos, pkg, version, result.Surfs)) return null;
        if (!TryReadVertArray(data, ref pos, result.Verts)) return null;

        return result;
    }

    private static bool TryPeekNodeCount(
        UnrealPackage pkg, ExportTableEntry export, out int nodes, out long len)
    {
        nodes = 0;
        byte[] data = pkg.ReadObjectData(export);
        len = data.Length;
        if (data.Length < 50) return false;

        var tag = new TaggedPropertyReader(data, pkg, 0);
        var props = new Dictionary<string, TaggedPropertyReader.PropValue>();
        tag.ReadProperties(props);
        int pos = tag.Position + 41;
        if (pos >= data.Length) return false;

        int vCount = ReadCompactIndex(data, ref pos);
        if (vCount < 0 || vCount > 5_000_000 || pos + vCount * 12 > data.Length) return false;
        pos += vCount * 12;

        int pCount = ReadCompactIndex(data, ref pos);
        if (pCount < 0 || pCount > 5_000_000 || pos + pCount * 12 > data.Length) return false;
        pos += pCount * 12;

        nodes = ReadCompactIndex(data, ref pos);
        return nodes >= 0 && nodes <= 5_000_000;
    }

    private static bool TryReadVectorArray(
        byte[] data, ref int pos, List<(float X, float Y, float Z)> dest)
    {
        int count = ReadCompactIndex(data, ref pos);
        if (count < 0 || count > 5_000_000) return false;
        if (pos + count * 12 > data.Length) return false;
        for (int i = 0; i < count; i++)
        {
            float x = BitConverter.ToSingle(data, pos); pos += 4;
            float y = BitConverter.ToSingle(data, pos); pos += 4;
            float z = BitConverter.ToSingle(data, pos); pos += 4;
            dest.Add((x, y, z));
        }

        return true;
    }

    private static bool TryReadNodeArray(
        byte[] data, ref int pos, uint version, List<BspNode> dest)
    {
        int count = ReadCompactIndex(data, ref pos);
        if (count < 0 || count > 5_000_000) return false;

        for (int i = 0; i < count; i++)
        {
            if (pos + 16 + 8 + 1 > data.Length) return false;
            var node = new BspNode
            {
                PlaneX = BitConverter.ToSingle(data, pos),
                PlaneY = BitConverter.ToSingle(data, pos + 4),
                PlaneZ = BitConverter.ToSingle(data, pos + 8),
                PlaneW = BitConverter.ToSingle(data, pos + 12),
            };
            pos += 16;
            pos += 8; // ZoneMask QWORD
            node.NodeFlags = data[pos++];
            node.IVertPool = ReadCompactIndex(data, ref pos);
            node.ISurf = ReadCompactIndex(data, ref pos);
            node.IBack = ReadCompactIndex(data, ref pos);
            node.IFront = ReadCompactIndex(data, ref pos);
            node.IPlane = ReadCompactIndex(data, ref pos);
            _ = ReadCompactIndex(data, ref pos); // iCollisionBound
            _ = ReadCompactIndex(data, ref pos); // iRenderBound

            if (version >= 70)
            {
                if (pos + 16 > data.Length) return false;
                pos += 16; // ExclusiveSphereBound
                // Stock UT2 drops InclusiveSphereBound at Ver>=123; L2 Interlude (123/28–30)
                // still writes both spheres (verified on TI Level Models).
                if (pos + 16 > data.Length) return false;
                pos += 16; // InclusiveSphereBound
            }

            if (pos + 2 + 1 + 8 > data.Length) return false;
            pos += 2; // iZone[2]
            node.NumVertices = data[pos++];
            pos += 8; // iLeaf[2] INT32

            if (version < 92)
            {
                // nothing
            }
            else if (version < 93)
            {
                if (pos + 4 > data.Length) return false;
                pos += 4; // iRenderVertices
            }
            else if (version < 101)
            {
                if (pos + 8 > data.Length) return false;
                pos += 8; // iVertexStream + iRenderVertices
            }
            else
            {
                if (pos + 12 > data.Length) return false;
                pos += 12; // iSection + iFirstVertex + iLightMap
            }

            dest.Add(node);
        }

        return true;
    }

    private static bool TryReadSurfArray(
        byte[] data, ref int pos, UnrealPackage pkg, uint version, List<BspSurf> dest)
    {
        int count = ReadCompactIndex(data, ref pos);
        if (count < 0 || count > 5_000_000) return false;

        for (int i = 0; i < count; i++)
        {
            int matIdx = ReadCompactIndex(data, ref pos);
            if (pos + 4 > data.Length) return false;
            uint polyFlags = BitConverter.ToUInt32(data, pos); pos += 4;
            int pBase = ReadCompactIndex(data, ref pos);
            int vNormal = ReadCompactIndex(data, ref pos);
            int vTextureU = ReadCompactIndex(data, ref pos);
            int vTextureV = ReadCompactIndex(data, ref pos);

            if (version < 101)
                _ = ReadCompactIndex(data, ref pos); // iLightMap

            _ = ReadCompactIndex(data, ref pos); // iBrushPoly

            if (version < 78)
            {
                if (pos + 4 > data.Length) return false;
                pos += 4; // PanU + PanV SWORD
            }

            _ = ReadCompactIndex(data, ref pos); // Actor

            float planeX = 0, planeY = 0, planeZ = 0, planeW = 0;
            if (version > 86)
            {
                if (pos + 16 > data.Length) return false;
                planeX = BitConverter.ToSingle(data, pos); pos += 4;
                planeY = BitConverter.ToSingle(data, pos); pos += 4;
                planeZ = BitConverter.ToSingle(data, pos); pos += 4;
                planeW = BitConverter.ToSingle(data, pos); pos += 4;
            }

            float lightMapScale = 32f;
            if (version >= 106)
            {
                if (pos + 4 > data.Length) return false;
                lightMapScale = BitConverter.ToSingle(data, pos); pos += 4;
            }

            // Interlude FBspSurf<< (engine.dll FUN_105ea020): after LightMapScale,
            // LicenseeVer > 0x14 serializes an INT trailer (default -1 when absent).
            if (pkg.Summary.LicenseeVersion > 0x14)
            {
                if (pos + 4 > data.Length) return false;
                pos += 4;
            }

            var matOi = new ObjectIndex(matIdx);
            dest.Add(new BspSurf
            {
                Material = matOi.IsNull ? null : ObjectPathResolver.Resolve(pkg, matOi),
                PolyFlags = polyFlags,
                PBase = pBase,
                VNormal = vNormal,
                VTextureU = vTextureU,
                VTextureV = vTextureV,
                PlaneX = planeX,
                PlaneY = planeY,
                PlaneZ = planeZ,
                PlaneW = planeW,
                LightMapScale = lightMapScale,
            });
        }

        return true;
    }

    private static bool TryReadVertArray(byte[] data, ref int pos, List<BspVert> dest)
    {
        int count = ReadCompactIndex(data, ref pos);
        if (count < 0 || count > 5_000_000) return false;

        for (int i = 0; i < count; i++)
        {
            int pVertex = ReadCompactIndex(data, ref pos);
            int iSide = ReadCompactIndex(data, ref pos);
            dest.Add(new BspVert { PVertex = pVertex, ISide = iSide });
        }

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
