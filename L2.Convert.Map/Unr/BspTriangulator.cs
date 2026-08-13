using L2.Core.Coords;

namespace L2.Convert.Map;

/// <summary>
/// Fan-triangulates convex FPoly rings into Unity/glTF Y-up meters mesh data.
/// Seam-aware: welds vertices within epsilon after transform.
/// </summary>
public static class BspTriangulator
{
    /// <summary>
    /// Base skip flags for world mesh export.
    /// Interlude visibility (<c>FUN_1068ad00</c>) gates draw on <see cref="UnrPolysReader.PfInvisible"/>;
    /// <see cref="UnrPolysReader.PfNotSolid"/> is collision-only and must still export.
    /// <see cref="UnrPolysReader.PfUnlit"/> is handled separately: retail Level BSP marks many
    /// real floors/walls Unlit (fullbright); only skip Unlit when the face is a portal seal
    /// (Portal flag or ZonePortal material).
    /// <see cref="UnrPolysReader.PfFakeBackdrop"/> sky/backdrop shells are skipped (UE draws
    /// them via SkyZone backdrop, not as world solids).
    /// </summary>
    public const uint SkipFlags =
        UnrPolysReader.PfInvisible
        | UnrPolysReader.PfPortal
        | UnrPolysReader.PfFakeBackdrop;

    public sealed class MeshBuild
    {
        public List<float> Positions { get; } = new(); // xyz
        public List<float> Normals { get; } = new();
        public List<float> Uvs { get; } = new();
        public List<int> Indices { get; } = new();
        public List<string> Materials { get; } = new();
        public List<(int IndexStart, int IndexCount, int MaterialIndex)> Primitives { get; } = new();
        /// <summary>Material names that appeared on at least one PF_Translucent / water face.</summary>
        public HashSet<string> TranslucentMaterials { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>PF_Masked faces — glTF MASK (AlphaRef cutoff from MaterialMeta).</summary>
        public HashSet<string> MaskedMaterials { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>PF_AlphaTexture faces — glTF BLEND (honor texture alpha).</summary>
        public HashSet<string> AlphaTextureMaterials { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>PF_TwoSided faces — glTF doubleSided (UE2 poly flag).</summary>
        public HashSet<string> TwoSidedMaterials { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static bool ShouldSkipPoly(FPolyData poly, bool skipInvisible)
    {
        if (!skipInvisible)
            return false;

        return ShouldSkipFace(poly.PolyFlags, poly.Material);
    }

    private static bool ShouldSkipSurf(uint flags, string? material, bool skipInvisible)
    {
        if (!skipInvisible)
            return false;

        return ShouldSkipFace(flags, material);
    }

    /// <summary>
    /// Draw filter: <c>EPolyFlags</c> plus allowed name filters only —
    /// <c>L2_Skies.*</c>, <c>WaterShader*</c>, <c>ZonePortal</c>.
    /// </summary>
    private static bool ShouldSkipFace(uint flags, string? material)
    {
        if (IsSkyBackdropMaterial(material))
            return true;

        // Zone sky portal sheets (T_texture.g_01). Most carry PF_FakeBackdrop; Interlude also
        // ships one Unlit+0xA000 face per map without 0x80 that still must not draw as a solid
        // (UE UnRenderVisibility RenderNode=0 for FakeBackdrop / SHOW_Backdrop).
        if (IsZoneSkyPortalMaterial(material))
            return true;

        // Water sheets may carry PF_FakeBackdrop; keep them in the world mesh.
        if (IsWaterSurfaceMaterial(material))
            flags &= ~UnrPolysReader.PfFakeBackdrop;

        if ((flags & SkipFlags) != 0)
            return true;

        // ZonePortal / portal seals: often PF_Unlit without PF_Invisible.
        if ((flags & UnrPolysReader.PfUnlit) != 0)
        {
            if ((flags & UnrPolysReader.PfPortal) != 0)
                return true;
            if (!string.IsNullOrEmpty(material)
                && material.Contains("ZonePortal", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Allowed name filter: <c>WaterShader*</c> / <c>WaterSurfaceShaderSet</c>.</summary>
    internal static bool IsWaterSurfaceMaterial(string? material) =>
        !string.IsNullOrEmpty(material)
        && (material.Contains("WaterSurfaceShaderSet", StringComparison.OrdinalIgnoreCase)
            || material.Contains("WaterShader", StringComparison.OrdinalIgnoreCase));

    /// <summary>Allowed name filter: <c>L2_Skies.*</c>.</summary>
    internal static bool IsSkyBackdropMaterial(string? material) =>
        !string.IsNullOrEmpty(material)
        && material.Contains("L2_Skies.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Allowed name filter: zone sky portal <c>T_texture*.g_01</c> (map-sized FakeBackdrop sheet).
    /// </summary>
    internal static bool IsZoneSkyPortalMaterial(string? material) =>
        !string.IsNullOrEmpty(material)
        && material.Contains("T_texture", StringComparison.OrdinalIgnoreCase)
        && material.Contains("g_01", StringComparison.OrdinalIgnoreCase);

    internal static bool IsHazeRingMaterial(string? material) =>
        !string.IsNullOrEmpty(material)
        && material.Contains("HazeRing", StringComparison.OrdinalIgnoreCase);

    private static bool IsTranslucentFace(uint flags, string? material) =>
        (flags & UnrPolysReader.PfTranslucent) != 0
        || IsWaterSurfaceMaterial(material);

    private static void NoteFaceAlpha(MeshBuild mesh, uint flags, string matName)
    {
        if (IsTranslucentFace(flags, matName))
            mesh.TranslucentMaterials.Add(matName);
        if ((flags & UnrPolysReader.PfMasked) != 0)
            mesh.MaskedMaterials.Add(matName);
        if ((flags & UnrPolysReader.PfAlphaTexture) != 0)
            mesh.AlphaTextureMaterials.Add(matName);
        // UE2 EPolyFlags PF_TwoSided — same bit as UnObj.h / client SetupGL.
        if ((flags & UnrPolysReader.PfTwoSided) != 0)
            mesh.TwoSidedMaterials.Add(matName);
    }

    private static bool IsNoneMaterial(string? material) =>
        string.IsNullOrWhiteSpace(material)
        || material.Equals("None", StringComparison.OrdinalIgnoreCase);

    private static string ResolveMaterialName(FPolyData poly) =>
        string.IsNullOrEmpty(poly.Material) ? "Default" : poly.Material;

    /// <param name="invertFaces">
    /// Legacy: reverse tris (gawric CSG_Subtract). Prefer <c>false</c> when meshes
    /// go through glTFast −X — that import already flips winding; inverting here
    /// cancels it and leaves Subtract faces outward (door/stair covers).
    /// </param>
    /// <param name="textureSize">
    /// Material ref → PNG texel size. UE planar UVs are texel-space; divide by USize/VSize
    /// for normalized glTF UVs (default 256×256 when unknown).
    /// </param>
    public static MeshBuild Build(
        PolysData polys,
        bool skipInvisible = true,
        bool invertFaces = false,
        Func<string, (int USize, int VSize)>? textureSize = null)
    {
        var mesh = new MeshBuild();
        // Do not position-weld across faces: shared corners need distinct UVs/normals per material.
        var matIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var poly in polys.Polys)
        {
            if (poly.NumVertices < 3) continue;
            if (ShouldSkipPoly(poly, skipInvisible)) continue;
            // Material=None / empty: no drawable surface (e.g. Brush7 leftover builder volume).
            // Do not invent Default gray — same idea as static-mesh None → invisible.
            if (IsNoneMaterial(poly.Material))
                continue;

            string matName = ResolveMaterialName(poly);
            NoteFaceAlpha(mesh, poly.PolyFlags, matName);

            if (!matIndex.TryGetValue(matName, out int mi))
            {
                mi = mesh.Materials.Count;
                matIndex[matName] = mi;
                mesh.Materials.Add(matName);
            }

            ResolveTexelSize(textureSize, matName, out int uSize, out int vSize);
            ResolveUvBase(poly, out float baseX, out float baseY, out float baseZ);

            int indexStart = mesh.Indices.Count;
            int i0 = AppendVertex(mesh, poly, 0, uSize, vSize, baseX, baseY, baseZ);
            for (int i = 1; i < poly.NumVertices - 1; i++)
            {
                int ia = AppendVertex(mesh, poly, i, uSize, vSize, baseX, baseY, baseZ);
                int ib = AppendVertex(mesh, poly, i + 1, uSize, vSize, baseX, baseY, baseZ);
                // Add: UE order (outward / floors up). Subtract: reverse (hole interior), like gawric.
                if (invertFaces)
                {
                    mesh.Indices.Add(i0);
                    mesh.Indices.Add(ib);
                    mesh.Indices.Add(ia);
                }
                else
                {
                    mesh.Indices.Add(i0);
                    mesh.Indices.Add(ia);
                    mesh.Indices.Add(ib);
                }
            }

            int indexCount = mesh.Indices.Count - indexStart;
            if (indexCount > 0)
                mesh.Primitives.Add((indexStart, indexCount, mi));
        }

        return mesh;
    }

    /// <summary>Merge all Polys packages into one combined mesh (debug / legacy).</summary>
    public static MeshBuild BuildCombined(
        IEnumerable<PolysData> all,
        bool skipInvisible = true,
        Func<string, (int USize, int VSize)>? textureSize = null)
    {
        var combined = new MeshBuild();
        var matIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var polys in all)
        {
            foreach (var poly in polys.Polys)
            {
                if (poly.NumVertices < 3) continue;
                if (ShouldSkipPoly(poly, skipInvisible)) continue;
                if (IsNoneMaterial(poly.Material))
                    continue;

                string matName = ResolveMaterialName(poly);
                NoteFaceAlpha(combined, poly.PolyFlags, matName);

                if (!matIndex.TryGetValue(matName, out int mi))
                {
                    mi = combined.Materials.Count;
                    matIndex[matName] = mi;
                    combined.Materials.Add(matName);
                }

                ResolveTexelSize(textureSize, matName, out int uSize, out int vSize);
                ResolveUvBase(poly, out float baseX, out float baseY, out float baseZ);

                int indexStart = combined.Indices.Count;
                int i0 = AppendVertex(combined, poly, 0, uSize, vSize, baseX, baseY, baseZ);
                for (int i = 1; i < poly.NumVertices - 1; i++)
                {
                    int ia = AppendVertex(combined, poly, i, uSize, vSize, baseX, baseY, baseZ);
                    int ib = AppendVertex(combined, poly, i + 1, uSize, vSize, baseX, baseY, baseZ);
                    combined.Indices.Add(i0);
                    combined.Indices.Add(ia);
                    combined.Indices.Add(ib);
                }

                int indexCount = combined.Indices.Count - indexStart;
                if (indexCount > 0)
                    combined.Primitives.Add((indexStart, indexCount, mi));
            }
        }

        return combined;
    }

    /// <summary>
    /// SkyZone backdrop faces: authored <c>L2_Skies.*</c> only.
    /// Bare <c>PF_FakeBackdrop</c> portals (e.g. <c>T_texture.g_01</c> map-sized sheets) are
    /// skipped from world bsp and must <b>not</b> be drawn as solids — UE replaces them with the
    /// sky child scene (<c>UnRenderVisibility</c> sets <c>RenderNode=0</c> when SHOW_Backdrop).
    /// </summary>
    public static bool IsSkyExportFace(uint flags, string? material)
    {
        if (!IsSkyBackdropMaterial(material))
            return false;

        if ((flags & UnrPolysReader.PfInvisible) != 0)
            return false;
        if ((flags & UnrPolysReader.PfPortal) != 0)
            return false;
        if ((flags & UnrPolysReader.PfUnlit) != 0
            && material!.Contains("ZonePortal", StringComparison.OrdinalIgnoreCase))
            return false;

        // Port as-is (UT2 FSkySceneNode + Interlude SetShaderMaterial FUN_1000ae10):
        //   SkybackgroundColor / WhiteChip — opaque blue shell (OB_Normal, no Opacity)
        //   HazeRing_Final — OB_Normal + Opacity WhiteRing (authored disks + walls)
        //   Cloud_* — OB_Normal + Opacity WhiteCloud sheet
        // Do not invent a Unity-only horizon fill — OOB under-map shows sky shell vs clear.
        return true;
    }

    public static MeshBuild BuildFromModelBsp(
        ModelBspData bsp,
        bool skipInvisible = true,
        Func<string, (int USize, int VSize)>? textureSize = null)
        => BuildModelBspFaces(bsp, textureSize, (flags, mat) => !ShouldSkipSurf(flags, mat, skipInvisible));

    /// <summary>
    /// Triangulate <c>L2_Skies.*</c> faces for a separate sky.glb (SkyZone path).
    /// Bare FakeBackdrop portals are not included. Authored HazeRing / Skybg / Cloud
    /// faces export as-is (Unity <c>L2SkyBackdrop</c> FlipV matches D3D V origin).
    /// </summary>
    public static MeshBuild BuildSkyFromModelBsp(
        ModelBspData bsp,
        Func<string, (int USize, int VSize)>? textureSize = null)
        => BuildModelBspFaces(bsp, textureSize, IsSkyExportFace, skipUeUpwardFloor: false);

    private static MeshBuild BuildModelBspFaces(
        ModelBspData bsp,
        Func<string, (int USize, int VSize)>? textureSize,
        Func<uint, string?, bool> includeFace,
        bool skipUeUpwardFloor = false)
    {
        var mesh = new MeshBuild();
        var matIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in bsp.Nodes)
        {
            if (node.NumVertices < 3) continue;
            if (node.ISurf < 0 || node.ISurf >= bsp.Surfs.Count) continue;
            if (node.IVertPool < 0 || node.IVertPool + node.NumVertices > bsp.Verts.Count) continue;

            var surf = bsp.Surfs[node.ISurf];
            if (!includeFace(surf.PolyFlags, surf.Material)) continue;
            if (IsNoneMaterial(surf.Material)) continue;

            string matName = string.IsNullOrEmpty(surf.Material) ? "Default" : surf.Material;

            if (!TryResolvePoint(bsp, surf.PBase, out float baseX, out float baseY, out float baseZ))
                continue;
            if (!TryResolveVector(bsp, surf.VNormal, out float nx, out float ny, out float nz))
            {
                nx = node.PlaneX;
                ny = node.PlaneY;
                nz = node.PlaneZ;
            }

            // UE Z-up: optional skip of +Z floors (world mesh helper). Sky export keeps
            // authored HazeRing disks — Interlude draws them (WhiteRing Opacity SRCALPHA).
            if (skipUeUpwardFloor && nz > 0.7f)
                continue;

            if (!TryResolveVector(bsp, surf.VTextureU, out float tux, out float tuy, out float tuz))
                continue;
            if (!TryResolveVector(bsp, surf.VTextureV, out float tvx, out float tvy, out float tvz))
                continue;

            var poly = new FPolyData
            {
                NumVertices = node.NumVertices,
                BaseX = baseX,
                BaseY = baseY,
                BaseZ = baseZ,
                NormalX = nx,
                NormalY = ny,
                NormalZ = nz,
                TextureUX = tux,
                TextureUY = tuy,
                TextureUZ = tuz,
                TextureVX = tvx,
                TextureVY = tvy,
                TextureVZ = tvz,
                PolyFlags = surf.PolyFlags,
                Material = matName,
                Vertices = new float[node.NumVertices * 3],
            };

            bool vertsOk = true;
            for (int v = 0; v < node.NumVertices; v++)
            {
                var bv = bsp.Verts[node.IVertPool + v];
                if (!TryResolvePoint(bsp, bv.PVertex, out float px, out float py, out float pz))
                {
                    vertsOk = false;
                    break;
                }
                poly.Vertices[v * 3] = px;
                poly.Vertices[v * 3 + 1] = py;
                poly.Vertices[v * 3 + 2] = pz;
            }
            if (!vertsOk) continue;

            ResolveTexelSize(textureSize, matName, out int uSize, out int vSize);

            NoteFaceAlpha(mesh, surf.PolyFlags, matName);

            if (!matIndex.TryGetValue(matName, out int mi))
            {
                mi = mesh.Materials.Count;
                matIndex[matName] = mi;
                mesh.Materials.Add(matName);
            }

            ResolveUvBase(poly, out float uvBaseX, out float uvBaseY, out float uvBaseZ);

            int indexStart = mesh.Indices.Count;
            int i0 = AppendVertex(mesh, poly, 0, uSize, vSize, uvBaseX, uvBaseY, uvBaseZ);
            for (int i = 1; i < poly.NumVertices - 1; i++)
            {
                int ia = AppendVertex(mesh, poly, i, uSize, vSize, uvBaseX, uvBaseY, uvBaseZ);
                int ib = AppendVertex(mesh, poly, i + 1, uSize, vSize, uvBaseX, uvBaseY, uvBaseZ);
                mesh.Indices.Add(i0);
                mesh.Indices.Add(ib);
                mesh.Indices.Add(ia);
            }

            int indexCount = mesh.Indices.Count - indexStart;
            if (indexCount > 0)
                mesh.Primitives.Add((indexStart, indexCount, mi));
        }

        MergePrimitivesByMaterial(mesh);
        return mesh;
    }

    /// <summary>
    /// UE2 draws BSP by section (one material), not per FBspSurf.
    /// One glTF primitive per material keeps Unity submesh count = section count
    /// so translucent water can be a separate renderer (TranslucentDrawList).
    /// </summary>
    public static void MergePrimitivesByMaterial(MeshBuild mesh)
    {
        if (mesh.Primitives.Count <= 1)
            return;

        int matCount = mesh.Materials.Count;
        var buckets = new List<int>[Math.Max(matCount, 1)];
        for (int i = 0; i < buckets.Length; i++)
            buckets[i] = new List<int>();

        foreach (var (indexStart, indexCount, mi) in mesh.Primitives)
        {
            int bucket = mi >= 0 && mi < buckets.Length ? mi : 0;
            int end = Math.Min(indexStart + indexCount, mesh.Indices.Count);
            for (int i = indexStart; i < end; i++)
                buckets[bucket].Add(mesh.Indices[i]);
        }

        mesh.Indices.Clear();
        mesh.Primitives.Clear();
        for (int mi = 0; mi < buckets.Length; mi++)
        {
            var idx = buckets[mi];
            if (idx.Count == 0)
                continue;
            int start = mesh.Indices.Count;
            mesh.Indices.AddRange(idx);
            mesh.Primitives.Add((start, idx.Count, mi));
        }
    }

    private static bool TryResolvePoint(
        ModelBspData bsp, int index, out float x, out float y, out float z)
    {
        x = y = z = 0;
        if (index < 0 || index >= bsp.Points.Count) return false;
        (x, y, z) = bsp.Points[index];
        return true;
    }

    private static bool TryResolveVector(
        ModelBspData bsp, int index, out float x, out float y, out float z)
    {
        x = y = z = 0;
        if (index < 0 || index >= bsp.Vectors.Count) return false;
        (x, y, z) = bsp.Vectors[index];
        return true;
    }

    private static void ResolveTexelSize(
        Func<string, (int USize, int VSize)>? textureSize,
        string matName,
        out int uSize,
        out int vSize)
    {
        uSize = BrushTextureLookup.DefaultTexelSize;
        vSize = BrushTextureLookup.DefaultTexelSize;
        if (textureSize == null) return;
        var (u, v) = textureSize(matName);
        if (u > 0) uSize = u;
        if (v > 0) vSize = v;
    }

    /// <summary>
    /// Some L2 FPolys store <c>Base</c> in world space while vertices stay model-local
    /// (seen on Brush916/Polys40 faces 1–4). Using that Base yields huge UVs → solid color.
    /// When Base is far from the poly, fall back to vertex 0 as the UV origin.
    /// </summary>
    private static void ResolveUvBase(FPolyData poly, out float baseX, out float baseY, out float baseZ)
    {
        baseX = poly.BaseX;
        baseY = poly.BaseY;
        baseZ = poly.BaseZ;

        float cx = 0, cy = 0, cz = 0;
        float maxR2 = 0;
        for (int i = 0; i < poly.NumVertices; i++)
        {
            float x = poly.Vertices[i * 3];
            float y = poly.Vertices[i * 3 + 1];
            float z = poly.Vertices[i * 3 + 2];
            cx += x; cy += y; cz += z;
        }

        float inv = 1f / poly.NumVertices;
        cx *= inv; cy *= inv; cz *= inv;
        for (int i = 0; i < poly.NumVertices; i++)
        {
            float dx = poly.Vertices[i * 3] - cx;
            float dy = poly.Vertices[i * 3 + 1] - cy;
            float dz = poly.Vertices[i * 3 + 2] - cz;
            maxR2 = MathF.Max(maxR2, dx * dx + dy * dy + dz * dz);
        }

        float dbx = baseX - cx, dby = baseY - cy, dbz = baseZ - cz;
        float dist2 = dbx * dbx + dby * dby + dbz * dbz;
        // Base should lie near the poly; world-space Bases are ~1e5 UU away.
        if (dist2 > MathF.Max(maxR2 * 64f, 1_000_000f))
        {
            baseX = poly.Vertices[0];
            baseY = poly.Vertices[1];
            baseZ = poly.Vertices[2];
        }
    }

    private static int AppendVertex(
        MeshBuild mesh,
        FPolyData poly,
        int vertIndex,
        int uSize,
        int vSize,
        float baseX,
        float baseY,
        float baseZ)
    {
        float ueX = poly.Vertices[vertIndex * 3];
        float ueY = poly.Vertices[vertIndex * 3 + 1];
        float ueZ = poly.Vertices[vertIndex * 3 + 2];

        UeCoords.PositionToGltfMeters(ueX, ueY, ueZ, out float px, out float py, out float pz);
        UeCoords.DirectionToGltf(poly.NormalX, poly.NormalY, poly.NormalZ, out float nx, out float ny, out float nz);

        float dx = ueX - baseX;
        float dy = ueY - baseY;
        float dz = ueZ - baseZ;
        float u = (dx * poly.TextureUX + dy * poly.TextureUY + dz * poly.TextureUZ) / uSize;
        float v = (dx * poly.TextureVX + dy * poly.TextureVY + dz * poly.TextureVZ) / vSize;

        int idx = mesh.Positions.Count / 3;
        mesh.Positions.Add(px);
        mesh.Positions.Add(py);
        mesh.Positions.Add(pz);
        mesh.Normals.Add(nx);
        mesh.Normals.Add(ny);
        mesh.Normals.Add(nz);
        mesh.Uvs.Add(u);
        // No V flip — match UModel / FIX-P1.3-05 (raw TexUV). Re-adding 1−V solid-colors brushes.
        mesh.Uvs.Add(v);
        return idx;
    }
}
