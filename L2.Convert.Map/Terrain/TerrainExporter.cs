using L2.Convert.Texture;
using L2.Core.Coords;
using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// Extracts TerrainInfo0 + G16 heightmap (.r16) + UV layers for Unity Terrain.
/// Height uses UE2 <c>HeightmapToWorld</c> (UnTerrain.cpp CalcCoords).
/// </summary>
public static class TerrainExporter
{
    public static TerrainInfoDto? TryExport(
        UnrealPackage mapPkg,
        string unrPath,
        string mapOutDir,
        string mapName)
    {
        ExportTableEntry? terrainExport = null;
        foreach (var export in mapPkg.Exports)
        {
            string cls = UnrActorReader.ClassShortName(mapPkg, export);
            if (!cls.Equals("TerrainInfo", StringComparison.OrdinalIgnoreCase))
                continue;
            terrainExport = export;
            break;
        }

        if (terrainExport == null)
            return null;

        var props = UnrActorReader.ReadProperties(mapPkg, terrainExport);
        var dto = new TerrainInfoDto
        {
            Name = mapPkg.GetName(terrainExport.ObjectNameIndex),
        };

        if (UnrActorReader.TryGetObject(props, "TerrainMap", mapPkg, out _, out string terrainMapPath))
            dto.TerrainMap = terrainMapPath;

        if (UnrActorReader.TryGetVector(props, "TerrainScale", out float sx, out float sy, out float sz))
            dto.TerrainScaleUe = UeVec.Ue(sx, sy, sz);

        if (UnrActorReader.TryGetVector(props, "Location", out float lx, out float ly, out float lz))
        {
            dto.LocationUe = UeVec.Ue(lx, ly, lz);
            dto.LocationUnity = UeVec.ToUnityMeters(lx, ly, lz);
        }

        if (UnrActorReader.TryGetInt(props, "MapX", out int mapX))
            dto.MapX = mapX;
        if (UnrActorReader.TryGetInt(props, "MapY", out int mapY))
            dto.MapY = mapY;
        if (UnrActorReader.TryGetInt(props, "GeneratedSectorCounter", out int sectors) && sectors > 0)
            dto.GeneratedSectorCounter = sectors;

        int heightRes = 256;
        if (!string.IsNullOrEmpty(dto.TerrainMap)
            && TryWriteHeightR16(unrPath, dto.TerrainMap, mapOutDir, mapName, out heightRes, out string relPath))
        {
            dto.HeightmapResolution = heightRes;
            dto.HeightmapR16 = relPath;
        }
        else
        {
            dto.HeightmapResolution = heightRes;
        }

        // UE HeightmapToWorld (UnTerrain.cpp):
        //   World.X = Loc.X + (x - Hx/2) * SX
        //   World.Y = Loc.Y + (y - Hy/2) * SY
        //   World.Z = Loc.Z + (h - 32767) * (SZ / 256)
        //
        // Unity Terrain uses heightmapResolution = Hx+1 and places sample i at
        //   pos + i/(Hx) * size
        // so size must be Hx*Scale (not (Hx-1)*Scale) for sample i to land on
        // Loc+(i-Hx/2)*Scale. Sample Hx duplicates the edge (seam padding).
        //
        // FIX-P3-01-18: Unity X = −UE.X. Terrain origin must be the *min Unity X*
        // corner of the height samples after X-flip.
        // Sample i stores UE (Hx−1−i), whose world X is maxX − SX − i·SX — so
        // sample 0 is at UE (maxX − SX), not maxX. Using maxX left holes/heights
        // one cell (−1.28 m) vs meshes (fortress entrance one-sided gap).
        // Gawric applies the same “one sector seam” shift in L2TerrainGenerator.
        float scx = dto.TerrainScaleUe.X;
        float scy = dto.TerrainScaleUe.Y;
        float scz = dto.TerrainScaleUe.Z;
        int hx = Math.Max(2, dto.HeightmapResolution);
        int hy = hx;

        float minX = dto.LocationUe.X + (0 - hx * 0.5f) * scx;
        float maxX = minX + hx * scx;
        float minY = dto.LocationUe.Y + (0 - hy * 0.5f) * scy;
        // UE world X of height sample (Hx-1) = first column after X-flip.
        float sample0UeX = maxX - scx;
        float zAtHeight0 = dto.LocationUe.Z + (0 - 32767f) * (scz / 256f);
        float heightRange = 65535f * (scz / 256f);
        float extentX = hx * scx;
        float extentY = hy * scy;

        dto.SizeUnityMeters = new Vec3Dto
        {
            X = extentX * UeCoords.UnrealUnitToMeter,
            Y = heightRange * UeCoords.UnrealUnitToMeter,
            Z = extentY * UeCoords.UnrealUnitToMeter,
        };
        // UE (sample0UeX, minY, z0) → Unity min-X / min-Z after X mirror.
        dto.PositionUnityMeters = UeVec.ToUnityMeters(sample0UeX, minY, zAtHeight0);

        dto.Layers = ReadTerrainLayers(props, mapPkg);
        dto.DecoLayers = ReadDecoLayers(props, mapPkg);

        if (TryWriteQuadVisibility(
                props,
                mapOutDir,
                hx,
                out int invisibleCount,
                out string? visRel))
        {
            dto.QuadVisibilityI32 = visRel;
            dto.InvisibleQuadCount = invisibleCount;
            if (invisibleCount > 0)
                Console.WriteLine($"  Terrain {mapName}: {invisibleCount} invisible quad(s) (apertures)");
        }

        if (dto.DecoLayers.Count > 0)
            Console.WriteLine($"  Terrain {mapName}: {dto.DecoLayers.Count} deco layer(s)");

        return dto;
    }

    /// <summary>
    /// Reads <c>QuadVisibilityBitmap[i]</c> (UE2 terrain holes). Default all-visible (-1).
    /// Writes raw LE int32 DWORDs; size = Hx*Hy/32 (padded with -1 if short).
    /// </summary>
    private static bool TryWriteQuadVisibility(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        string mapOutDir,
        int heightmapX,
        out int invisibleCount,
        out string? relativePath)
    {
        invisibleCount = 0;
        relativePath = null;

        int hy = heightmapX;
        int bitmapSize = Math.Max(1, (heightmapX * hy) / 32);
        var dwords = new int[bitmapSize];
        Array.Fill(dwords, -1);

        int found = 0;
        foreach (var kv in props)
        {
            if (!TryParseIndexedIntKey(kv.Key, "QuadVisibilityBitmap", out int index))
                continue;
            if (index < 0 || index >= bitmapSize)
                continue;
            if (kv.Value.Value.Length < 4)
                continue;

            dwords[index] = BitConverter.ToInt32(kv.Value.Value, 0);
            found++;
        }

        // Dynamic array form: QuadVisibilityBitmap ArrayProperty = count + int32[].
        if (found == 0
            && props.TryGetValue("QuadVisibilityBitmap", out var arr)
            && arr.Type == TaggedPropertyReader.PropTypeArray)
        {
            int pos = 0;
            int count = ReadCompactIndexLocal(arr.Value, ref pos);
            if (count < 0) count = 0;
            if (count > bitmapSize) count = bitmapSize;
            for (int i = 0; i < count && pos + 4 <= arr.Value.Length; i++)
            {
                dwords[i] = BitConverter.ToInt32(arr.Value, pos);
                pos += 4;
                found++;
            }
        }

        if (found == 0)
            return false;

        // Count cleared bits only for real quads (x,y in [0, Hx-2]).
        int maxCoord = heightmapX - 1;
        for (int y = 0; y < maxCoord; y++)
        {
            for (int x = 0; x < maxCoord; x++)
            {
                int bitIndex = x + y * heightmapX;
                int dword = dwords[bitIndex >> 5];
                if ((dword & (1 << (bitIndex & 0x1f))) == 0)
                    invisibleCount++;
            }
        }

        string terrainDir = Path.Combine(mapOutDir, "Terrain");
        Directory.CreateDirectory(terrainDir);
        string fileName = "quadVisibility.i32";
        string abs = Path.Combine(terrainDir, fileName);
        var bytes = new byte[bitmapSize * 4];
        Buffer.BlockCopy(dwords, 0, bytes, 0, bytes.Length);
        File.WriteAllBytes(abs, bytes);

        relativePath = $"Terrain/{fileName}";
        return true;
    }

    private static bool TryParseIndexedIntKey(string key, string prefix, out int index)
    {
        index = -1;
        // "QuadVisibilityBitmap[380]" or legacy "QuadVisibilityBitmap(380)"
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        int open = key.IndexOf('[', prefix.Length);
        int close = key.LastIndexOf(']');
        if (open < 0)
        {
            open = key.IndexOf('(', prefix.Length);
            close = key.LastIndexOf(')');
        }

        if (open < 0 || close <= open + 1)
            return false;

        return int.TryParse(key.AsSpan(open + 1, close - open - 1), out index);
    }

    private static int ReadCompactIndexLocal(byte[] d, ref int pos)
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

    private static List<TerrainLayerDto> ReadTerrainLayers(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        UnrealPackage mapPkg)
    {
        var layers = new List<TerrainLayerDto>();
        foreach (var kv in props.OrderBy(k => LayerSortKey(k.Key), StringComparer.OrdinalIgnoreCase))
        {
            if (!IsLayerKey(kv.Key))
                continue;
            if (kv.Value.Type != TaggedPropertyReader.PropTypeStruct)
                continue;

            var nested = new Dictionary<string, TaggedPropertyReader.PropValue>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var reader = new TaggedPropertyReader(kv.Value.Value, mapPkg, 0);
                reader.ReadProperties(nested);
            }
            catch
            {
                continue;
            }

            var layer = new TerrainLayerDto();
            if (UnrActorReader.TryGetObject(nested, "Texture", mapPkg, out _, out string texPath)
                && !string.IsNullOrEmpty(texPath)
                && !texPath.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                layer.Texture = texPath;
                layer.DiffusePng = ToArtTexturePng(texPath);
            }

            if (UnrActorReader.TryGetObject(nested, "AlphaMap", mapPkg, out _, out string alphaPath)
                && !string.IsNullOrEmpty(alphaPath)
                && !alphaPath.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                layer.AlphaMap = alphaPath;
                layer.AlphaPng = ToArtTexturePng(alphaPath);
            }

            if (UnrActorReader.TryGetFloat(nested, "UScale", out float us))
                layer.UScale = us;
            if (UnrActorReader.TryGetFloat(nested, "VScale", out float vs))
                layer.VScale = vs;

            // Skip empty trailing slots (no texture).
            if (string.IsNullOrEmpty(layer.Texture))
                continue;

            layers.Add(layer);
        }

        return layers;
    }

    private static List<TerrainDecoLayerDto> ReadDecoLayers(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        UnrealPackage mapPkg)
    {
        var layers = new List<TerrainDecoLayerDto>();
        if (!props.TryGetValue("DecoLayers", out var arr)
            || arr.Type != TaggedPropertyReader.PropTypeArray
            || arr.Value.Length < 1)
            return layers;

        // UE1/UE2 TArray<struct>: compact count, then each element as tagged props until None.
        int pos = 0;
        int count = ReadCompactIndexLocal(arr.Value, ref pos);
        if (count < 0) count = 0;
        if (count > 64) count = 64;

        for (int i = 0; i < count && pos < arr.Value.Length; i++)
        {
            var nested = new Dictionary<string, TaggedPropertyReader.PropValue>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var reader = new TaggedPropertyReader(arr.Value, mapPkg, pos);
                if (!reader.ReadProperties(nested))
                    break;
                pos = reader.Position;
            }
            catch
            {
                break;
            }

            var layer = ParseDecoLayer(nested, mapPkg);
            if (layer != null)
                layers.Add(layer);
        }

        return layers;
    }

    private static TerrainDecoLayerDto? ParseDecoLayer(
        Dictionary<string, TaggedPropertyReader.PropValue> nested,
        UnrealPackage mapPkg)
    {
        var layer = new TerrainDecoLayerDto();
        if (TryGetIntOrBool(nested, "ShowOnTerrain", out int show))
            layer.ShowOnTerrain = show != 0;

        if (UnrActorReader.TryGetObject(nested, "StaticMesh", mapPkg, out _, out string meshPath)
            && !string.IsNullOrEmpty(meshPath)
            && !meshPath.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            layer.StaticMesh = meshPath;
            string[] parts = meshPath.Split('.');
            if (parts.Length >= 2)
                layer.MeshGlb = $"../../StaticMeshes/{parts[0]}/{parts[^1]}.glb";
        }

        if (UnrActorReader.TryGetObject(nested, "DensityMap", mapPkg, out _, out string densityPath)
            && !string.IsNullOrEmpty(densityPath)
            && !densityPath.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            layer.DensityMap = densityPath;
            layer.DensityPng = ToArtTexturePng(densityPath);
        }

        if (UnrActorReader.TryGetObject(nested, "ScaleMap", mapPkg, out _, out string scalePath)
            && !string.IsNullOrEmpty(scalePath)
            && !scalePath.Equals("None", StringComparison.OrdinalIgnoreCase))
            layer.ScaleMap = scalePath;

        if (UnrActorReader.TryGetObject(nested, "ColorMap", mapPkg, out _, out string colorPath)
            && !string.IsNullOrEmpty(colorPath)
            && !colorPath.Equals("None", StringComparison.OrdinalIgnoreCase))
            layer.ColorMap = colorPath;

        if (UnrActorReader.TryGetInt(nested, "MaxPerQuad", out int mpq))
            layer.MaxPerQuad = mpq;
        if (UnrActorReader.TryGetInt(nested, "Seed", out int seed))
            layer.Seed = seed;
        if (TryGetIntOrBool(nested, "RandomYaw", out int ry))
            layer.RandomYaw = ry != 0;
        if (TryGetIntOrBool(nested, "AlignToTerrain", out int align))
            layer.AlignToTerrain = align != 0;

        if (TryReadRange(nested, mapPkg, "DensityMultiplier", out float dMin, out float dMax))
        {
            layer.DensityMin = dMin;
            layer.DensityMax = dMax;
            layer.DensityMultiplier = (dMin + dMax) * 0.5f;
        }

        if (TryReadRange(nested, mapPkg, "FadeoutRadius", out float fMin, out float fMax))
            layer.FadeoutRadius = fMax > 0f ? fMax : fMin;

        ReadScaleRange(nested, mapPkg, layer);

        if (string.IsNullOrEmpty(layer.StaticMesh) || string.IsNullOrEmpty(layer.DensityMap))
            return null;
        return layer;
    }

    private static bool TryGetIntOrBool(
        Dictionary<string, TaggedPropertyReader.PropValue> props, string name, out int value)
    {
        if (UnrActorReader.TryGetInt(props, name, out value))
            return true;
        if (UnrActorReader.TryGetBool(props, name, out bool b))
        {
            value = b ? 1 : 0;
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryReadNestedStruct(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        UnrealPackage mapPkg,
        string name,
        out Dictionary<string, TaggedPropertyReader.PropValue> nested)
    {
        nested = new Dictionary<string, TaggedPropertyReader.PropValue>(StringComparer.OrdinalIgnoreCase);
        if (!props.TryGetValue(name, out var p) || p.Type != TaggedPropertyReader.PropTypeStruct)
            return false;
        try
        {
            var reader = new TaggedPropertyReader(p.Value, mapPkg, 0);
            reader.ReadProperties(nested);
            return nested.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadRange(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        UnrealPackage mapPkg,
        string name,
        out float min,
        out float max)
    {
        min = max = 0f;
        if (!TryReadNestedStruct(props, mapPkg, name, out var range))
            return false;
        bool ok = false;
        if (UnrActorReader.TryGetFloat(range, "Min", out min))
            ok = true;
        if (UnrActorReader.TryGetFloat(range, "Max", out max))
            ok = true;
        return ok;
    }

    private static void ReadScaleRange(
        Dictionary<string, TaggedPropertyReader.PropValue> nested,
        UnrealPackage mapPkg,
        TerrainDecoLayerDto layer)
    {
        // FRangeVector: X/Y/Z each a Range { Min, Max }. Width = X, height = Z (UE up).
        if (!TryReadNestedStruct(nested, mapPkg, "ScaleMultiplier", out var rv))
            return;

        if (TryReadRange(rv, mapPkg, "X", out float xMin, out float xMax))
        {
            layer.ScaleMinX = xMin;
            layer.ScaleMaxX = xMax;
        }
        if (TryReadRange(rv, mapPkg, "Z", out float zMin, out float zMax))
        {
            layer.ScaleMinY = zMin;
            layer.ScaleMaxY = zMax;
        }
        else if (TryReadRange(rv, mapPkg, "Y", out float yMin, out float yMax))
        {
            layer.ScaleMinY = yMin;
            layer.ScaleMaxY = yMax;
        }
    }

    private static bool IsLayerKey(string key)
    {
        if (key.Equals("Layers", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!key.StartsWith("Layers[", StringComparison.OrdinalIgnoreCase))
            return false;
        return key.EndsWith("]", StringComparison.Ordinal);
    }

    private static string LayerSortKey(string key)
    {
        if (key.Equals("Layers", StringComparison.OrdinalIgnoreCase))
            return "Layers[0]";
        return key;
    }

    /// <summary>
    /// <c>T_sland.SL_S6</c> / <c>T_16_24.Height.16_24_S</c> → <c>Assets/_Project/Art/Textures/&lt;pkg&gt;/&lt;name&gt;.png</c>.
    /// </summary>
    public static string? ToArtTexturePng(string objectPath)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            return null;

        string[] parts = objectPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return null;

        string pkg = parts[0];
        string name = parts[^1];
        return $"Assets/_Project/Art/Textures/{pkg}/{name}.png";
    }

    private static bool TryWriteHeightR16(
        string unrPath,
        string terrainMapPath,
        string mapOutDir,
        string mapName,
        out int resolution,
        out string relativePath)
    {
        resolution = 0;
        relativePath = "";

        string[] parts = terrainMapPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return false;

        string pkgName = parts[0];
        string texName = parts[^1];

        string? utxPath = ResolveTexturePackage(unrPath, pkgName);
        if (utxPath == null)
        {
            Console.WriteLine($"  WARN {mapName}: TerrainMap package not found for '{pkgName}'");
            return false;
        }

        using var texPkg = UnrealLoader.LoadPackage(utxPath);
        var reader = new Ue2TextureReader(texPkg);
        Ue2TextureReader.TextureInfo? tex = null;
        foreach (var export in texPkg.Exports)
        {
            if (!string.Equals(texPkg.GetName(export.ObjectNameIndex), texName, StringComparison.OrdinalIgnoreCase))
                continue;
            tex = reader.ReadTexture(export);
            if (tex != null)
                break;
        }

        if (tex == null || tex.Mips.Count == 0)
        {
            Console.WriteLine($"  WARN {mapName}: height texture '{texName}' missing/empty in {Path.GetFileName(utxPath)}");
            return false;
        }

        if (tex.Format != Ue2TextureReader.TextureFormat.G16)
            Console.WriteLine($"  WARN {mapName}: height texture format {tex.Format} (expected G16)");

        var mip = tex.Mips[0];
        int w = mip.USize;
        int h = mip.VSize;
        int expected = w * h * 2;
        if (mip.Data.Length < expected)
        {
            Console.WriteLine($"  WARN {mapName}: height mip too short ({mip.Data.Length} < {expected})");
            return false;
        }

        // Keep UTX/UE top-down row order (y=0 first). Do not BMP-flip.
        string terrainDir = Path.Combine(mapOutDir, "Terrain");
        Directory.CreateDirectory(terrainDir);
        string fileName = "height.r16";
        string abs = Path.Combine(terrainDir, fileName);
        File.WriteAllBytes(abs, mip.Data.AsSpan(0, expected).ToArray());

        resolution = w;
        relativePath = $"Terrain/{fileName}";
        return true;
    }

    private static string? ResolveTexturePackage(string unrPath, string pkgName)
    {
        string mapsDir = Path.GetDirectoryName(Path.GetFullPath(unrPath)) ?? "";
        string clientRoot = Path.GetDirectoryName(mapsDir) ?? mapsDir;
        string texturesDir = Path.Combine(clientRoot, "textures");

        string[] candidates =
        [
            Path.Combine(texturesDir, pkgName + ".utx"),
            Path.Combine(texturesDir, pkgName.ToLowerInvariant() + ".utx"),
            Path.Combine(texturesDir, pkgName.ToUpperInvariant() + ".utx"),
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        if (Directory.Exists(texturesDir))
        {
            foreach (string f in Directory.EnumerateFiles(texturesDir, "*.utx"))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(f), pkgName, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }

        return null;
    }
}
