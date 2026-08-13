using System.Text;
using System.Text.Json;

namespace L2.Convert.Map;

/// <summary>
/// Minimal GLB writer for triangulated brush/BSP meshes with external PNG texture URIs.
/// </summary>
public static class MapGltfWriter
{
    public static void Write(
        string outputPath,
        BspTriangulator.MeshBuild mesh,
        string meshName,
        string? texturesRoot = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = File.Create(outputPath);
        WriteGlb(stream, mesh, meshName, outputPath, texturesRoot);
    }

    private static void WriteGlb(
        Stream stream,
        BspTriangulator.MeshBuild mesh,
        string meshName,
        string glbPath,
        string? texturesRoot)
    {
        BspTriangulator.MergePrimitivesByMaterial(mesh);

        using var binMs = new MemoryStream();
        var bw = new BinaryWriter(binMs);

        int posOffset = (int)binMs.Position;
        foreach (float f in mesh.Positions) bw.Write(f);
        int posLength = (int)binMs.Position - posOffset;

        int nrmOffset = (int)binMs.Position;
        foreach (float f in mesh.Normals) bw.Write(f);
        int nrmLength = (int)binMs.Position - nrmOffset;

        int uvOffset = (int)binMs.Position;
        foreach (float f in mesh.Uvs) bw.Write(f);
        int uvLength = (int)binMs.Position - uvOffset;

        while (binMs.Position % 4 != 0) bw.Write((byte)0);

        int idxOffset = (int)binMs.Position;
        bool use32 = mesh.Positions.Count / 3 > 65535;
        if (use32)
        {
            foreach (int i in mesh.Indices) bw.Write(i);
        }
        else
        {
            foreach (int i in mesh.Indices) bw.Write((ushort)i);
        }
        int idxLength = (int)binMs.Position - idxOffset;
        while (binMs.Position % 4 != 0) bw.Write((byte)0);

        int vertCount = mesh.Positions.Count / 3;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (int i = 0; i < mesh.Positions.Count; i += 3)
        {
            minX = Math.Min(minX, mesh.Positions[i]);
            minY = Math.Min(minY, mesh.Positions[i + 1]);
            minZ = Math.Min(minZ, mesh.Positions[i + 2]);
            maxX = Math.Max(maxX, mesh.Positions[i]);
            maxY = Math.Max(maxY, mesh.Positions[i + 1]);
            maxZ = Math.Max(maxZ, mesh.Positions[i + 2]);
        }

        string glbDir = Path.GetDirectoryName(Path.GetFullPath(glbPath))!;
        var images = new List<object>();
        var textures = new List<object>();
        var imageIndexByUri = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var materials = new List<object>();
        for (int i = 0; i < mesh.Materials.Count; i++)
        {
            string matName = mesh.Materials[i];
            bool translucent = mesh.TranslucentMaterials.Contains(matName);
            bool faceMasked = mesh.MaskedMaterials.Contains(matName);
            bool faceAlphaTex = mesh.AlphaTextureMaterials.Contains(matName);
            var metaAlpha = BrushTextureLookup.LookupMaterialAlpha(texturesRoot, matName);
            // UE2: translucent/water > AlphaTexture/bAlphaTexture > Masked/bMasked
            bool useBlend = translucent
                || faceAlphaTex
                || metaAlpha == BrushTextureLookup.MapMaterialAlphaMode.Blend;
            bool useMask = !useBlend
                && (faceMasked || metaAlpha == BrushTextureLookup.MapMaterialAlphaMode.Mask);

            string? uri = TryResolveTextureUri(matName, glbDir, texturesRoot, useBlend, out string? opacLeaf);
            int? texIndex = null;
            if (uri != null)
            {
                if (!imageIndexByUri.TryGetValue(uri, out int imgIdx))
                {
                    imgIdx = images.Count;
                    imageIndexByUri[uri] = imgIdx;
                    images.Add(new Dictionary<string, object>
                    {
                        ["uri"] = uri,
                        ["name"] = Path.GetFileNameWithoutExtension(uri),
                    });
                    textures.Add(new Dictionary<string, object>
                    {
                        ["source"] = imgIdx,
                        ["sampler"] = 0, // REPEAT — brush UVs may still exceed [0,1] after normalize
                    });
                }

                texIndex = imgIdx;
            }

            string shortName = matName.Contains('.')
                ? matName[(matName.LastIndexOf('.') + 1)..]
                : matName;

            // PF_Translucent / water / PF_AlphaTexture / bAlphaTexture → BLEND.
            // PF_Masked / bMasked → MASK (AlphaRef cutoff from MaterialMeta). Opacity bake for water only.
            var pbr = new Dictionary<string, object>
            {
                ["baseColorFactor"] = new[] { 1f, 1f, 1f, 1f },
                ["metallicFactor"] = 0f,
                ["roughnessFactor"] = 1f,
            };
            if (texIndex.HasValue)
                pbr["baseColorTexture"] = new Dictionary<string, object> { ["index"] = texIndex.Value };

            bool faceTwoSided = mesh.TwoSidedMaterials.Contains(matName);
            bool metaTwoSided = BrushTextureLookup.LookupMaterialTwoSided(texturesRoot, matName);
            // UE2: poly PF_TwoSided OR Material/Shader TwoSided → double-sided draw.
            bool twoSided = faceTwoSided || metaTwoSided;

            var extras = new Dictionary<string, object> { ["l2MaterialRef"] = matName };
            if (opacLeaf != null)
                extras["l2OpacityTexture"] = opacLeaf;
            if (faceTwoSided)
                extras["l2PolyFlagsTwoSided"] = true;
            if (metaTwoSided)
                extras["l2ShaderTwoSided"] = true;

            var matDict = new Dictionary<string, object>
            {
                ["name"] = uri != null ? $"{matName} ({Path.GetFileName(uri)})" : matName,
                ["pbrMetallicRoughness"] = pbr,
                ["extras"] = extras,
            };
            if (useBlend)
                matDict["alphaMode"] = "BLEND";
            else if (useMask)
            {
                matDict["alphaMode"] = "MASK";
                // Shader/Texture AlphaRef only — never invent 0.5/0.8.
                matDict["alphaCutoff"] = BrushTextureLookup.LookupMaterialAlphaCutoff(texturesRoot, matName);
            }
            if (twoSided)
                matDict["doubleSided"] = true;

            materials.Add(matDict);
        }

        if (materials.Count == 0)
        {
            materials.Add(new Dictionary<string, object>
            {
                ["name"] = "Default",
                ["pbrMetallicRoughness"] = new Dictionary<string, object>
                {
                    ["baseColorFactor"] = new[] { 0.7f, 0.7f, 0.7f, 1f },
                    ["metallicFactor"] = 0f,
                    ["roughnessFactor"] = 1f,
                },
            });
        }

        var primitives = new List<object>();

        int accessorPos = 0, accessorNrm = 1, accessorUv = 2;
        int nextAccessor = 3;

        var accessors = new List<object>
        {
            new Dictionary<string, object>
            {
                ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC3",
                ["max"] = new[] { maxX, maxY, maxZ }, ["min"] = new[] { minX, minY, minZ },
            },
            new Dictionary<string, object>
            {
                ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC3",
            },
            new Dictionary<string, object>
            {
                ["bufferView"] = 2, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC2",
            },
        };

        int indexComp = use32 ? 5125 : 5123;
        int indexStride = use32 ? 4 : 2;

        if (mesh.Primitives.Count == 0 && mesh.Indices.Count >= 3)
            mesh.Primitives.Add((0, mesh.Indices.Count, 0));

        foreach (var prim in mesh.Primitives)
        {
            int accIdx = nextAccessor++;
            accessors.Add(new Dictionary<string, object>
            {
                ["bufferView"] = 3,
                ["byteOffset"] = prim.IndexStart * indexStride,
                ["componentType"] = indexComp,
                ["count"] = prim.IndexCount,
                ["type"] = "SCALAR",
            });

            primitives.Add(new Dictionary<string, object>
            {
                ["attributes"] = new Dictionary<string, object>
                {
                    ["POSITION"] = accessorPos,
                    ["NORMAL"] = accessorNrm,
                    ["TEXCOORD_0"] = accessorUv,
                },
                ["indices"] = accIdx,
                ["material"] = Math.Clamp(prim.MaterialIndex, 0, materials.Count - 1),
                ["mode"] = 4,
            });
        }

        if (primitives.Count == 0)
        {
            primitives.Add(new Dictionary<string, object>
            {
                ["attributes"] = new Dictionary<string, object> { ["POSITION"] = accessorPos },
                ["mode"] = 4,
            });
        }

        var gltf = new Dictionary<string, object>
        {
            ["asset"] = new Dictionary<string, object> { ["version"] = "2.0", ["generator"] = "L2.Convert.Map" },
            ["buffers"] = new object[] { new Dictionary<string, object> { ["byteLength"] = (int)binMs.Length } },
            ["bufferViews"] = new object[]
            {
                new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = posOffset, ["byteLength"] = posLength, ["target"] = 34962 },
                new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = nrmOffset, ["byteLength"] = Math.Max(nrmLength, 1), ["target"] = 34962 },
                new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = uvOffset, ["byteLength"] = Math.Max(uvLength, 1), ["target"] = 34962 },
                new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = idxOffset, ["byteLength"] = Math.Max(idxLength, 1), ["target"] = 34963 },
            },
            ["accessors"] = accessors,
            ["materials"] = materials,
            ["meshes"] = new object[]
            {
                new Dictionary<string, object> { ["name"] = meshName, ["primitives"] = primitives },
            },
            ["nodes"] = new object[] { new Dictionary<string, object> { ["name"] = meshName, ["mesh"] = 0 } },
            ["scenes"] = new object[] { new Dictionary<string, object> { ["nodes"] = new[] { 0 } } },
            ["scene"] = 0,
        };

        if (images.Count > 0)
        {
            // Explicit REPEAT (10497) — matches UE brush tiling; avoids clamp→solid-edge color.
            gltf["samplers"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["magFilter"] = 9729, // LINEAR
                    ["minFilter"] = 9987, // LINEAR_MIPMAP_LINEAR
                    ["wrapS"] = 10497,    // REPEAT
                    ["wrapT"] = 10497,
                },
            };
            gltf["images"] = images;
            gltf["textures"] = textures;
        }

        string json = JsonSerializer.Serialize(gltf);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        int jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
        byte[] bin = binMs.ToArray();
        int binPad = (4 - (bin.Length % 4)) % 4;

        int totalLen = 12 + 8 + jsonBytes.Length + jsonPad + 8 + bin.Length + binPad;
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x46546C67); // glTF
        writer.Write(2);
        writer.Write(totalLen);
        writer.Write(jsonBytes.Length + jsonPad);
        writer.Write(0x4E4F534A); // JSON
        writer.Write(jsonBytes);
        for (int i = 0; i < jsonPad; i++) writer.Write((byte)0x20);
        writer.Write(bin.Length + binPad);
        writer.Write(0x004E4942); // BIN
        writer.Write(bin);
        for (int i = 0; i < binPad; i++) writer.Write((byte)0);
    }

    /// <summary>
    /// <c>speaking1F_t.Wall.s_downwall_d</c> → <c>../../../Textures/speaking1f_t/s_downwall_d.png</c>
    /// relative to the GLB under <c>Art/Maps/&lt;map&gt;/Geometry/</c>.
    /// Translucent brushes with Shader.Opacity bake diffuse RGB + opacity α → <c>*_opac.png</c>.
    /// </summary>
    private static string? TryResolveTextureUri(
        string materialRef,
        string glbDir,
        string? texturesRoot,
        bool translucent,
        out string? opacityLeafUsed)
    {
        opacityLeafUsed = null;
        string? png = BrushTextureLookup.FindPng(texturesRoot, materialRef);
        if (png == null)
            return null;

        if (translucent)
        {
            string? opacPng = BrushTextureLookup.FindOpacityPng(texturesRoot, materialRef);
            if (opacPng != null)
            {
                png = BrushOpacityBake.Ensure(png, opacPng);
                opacityLeafUsed = Path.GetFileName(opacPng);
            }
        }

        string rel = Path.GetRelativePath(glbDir, png).Replace('\\', '/');
        if (!rel.StartsWith('.'))
            rel = "./" + rel;
        return rel;
    }
}
