using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace L2.Convert.Mesh;

/// <summary>
/// Writes StaticMeshData as a glTF 2.0 Binary (.glb) file.
/// 
/// glTF 2.0 GLB structure:
/// - 12-byte header (magic + version + total length)
/// - JSON chunk (padded to 4-byte alignment)
/// - BIN chunk (optional, padded to 4-byte alignment)
/// 
/// The JSON chunk contains the glTF scene description (nodes, meshes, accessors, bufferViews).
/// The BIN chunk contains the actual vertex and index data in binary form.
/// </summary>
public sealed class GltfWriter
{
    private const int TriangleIndexArity = 3;

    /// <summary>
    /// Writes the mesh data to a .glb file at the specified path.
    /// Vertex data is already in Unity/glTF space (Y-up meters) from <see cref="Ue2StaticMeshReader"/>.
    /// Textures are referenced externally via relative URIs (not embedded).
    /// </summary>
    /// <param name="textureRelPathPrefix">Relative path prefix for texture URIs
    ///   (e.g. "../../Textures/Aden_Village_S/").
    ///   The resolved PNG filename is appended to this prefix to form the glTF image URI.
    ///   Only used as a fallback when <paramref name="textureUriLookup"/> is null or
    ///   does not contain the resolved texture.</param>
    /// <param name="textureUriLookup">Pre-computed map from texture basename (no ext)
    ///   to the full relative URI from the GLB's position
    ///   (e.g. {"Aden_V_wall01a", "../../Textures/Aden_Village_S/Aden_V_wall01a.png"}).
    ///   When present, this is the primary URI source and avoids guessing prefixes.</param>
    public static void Write(
        string outputPath,
        StaticMeshData mesh,
        IReadOnlyDictionary<string, string>? textureLookup = null,
        IReadOnlyDictionary<string, string>? texturePathLookup = null,
        string? textureRelPathPrefix = null,
        IReadOnlyDictionary<string, string>? textureUriLookup = null,
        IReadOnlyDictionary<string, MaterialAlphaInfo>? materialAlphaLookup = null)
    {
        using var stream = File.Create(outputPath);
        WriteGlb(stream, mesh, textureLookup, texturePathLookup, textureRelPathPrefix, textureUriLookup, materialAlphaLookup, outputPath);
    }

    private static void WriteGlb(
        Stream stream,
        StaticMeshData mesh,
        IReadOnlyDictionary<string, string>? textureLookup,
        IReadOnlyDictionary<string, string>? texturePathLookup,
        string? textureRelPathPrefix,
        IReadOnlyDictionary<string, string>? textureUriLookup,
        IReadOnlyDictionary<string, MaterialAlphaInfo>? materialAlphaLookup,
        string glbOutputPath)
    {
        // Build binary buffer (all vertex/index data interleaved)
        using var binMs = new MemoryStream();
        var binWriter = new BinaryWriter(binMs);

        var bufferViews = new List<BufferView>();
        var accessors = new List<Accessor>();
        var meshes = new List<GltfMesh>();
        var materials = new List<GltfMaterial>();
        var images = new List<GltfImage>();
        var textures = new List<GltfTexture>();
        var textureIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Build material list from mesh.Materials
        // Each entry in mesh.Materials is a resolved name like "PackageName.MaterialName"
        for (int mi = 0; mi < mesh.Materials.Count; mi++)
        {
            string matName = mesh.Materials[mi];
            string shortName = matName.Contains('.') ? matName.Substring(matName.LastIndexOf('.') + 1) : matName;

            // Derive PNG texture filename from material ref
            string? texFileName = ResolveMaterialRefToPng(shortName);
            if (textureLookup != null)
            {
                foreach (string key in BuildMaterialLookupKeys(shortName, matName))
                {
                    if (textureLookup.TryGetValue(key, out string? found))
                    { texFileName = found; break; }
                }
            }

            // MaterialTextureMap may return "FX_E_T/Water02.png" for import Diffuse leaves.
            string? preferredPackage = ExtractPackageName(matName);
            if (!string.IsNullOrWhiteSpace(texFileName))
            {
                string norm = texFileName.Replace('\\', '/');
                int slash = norm.LastIndexOf('/');
                if (slash > 0)
                {
                    preferredPackage = norm[..slash];
                    // If value was "pkg/sub/name.png" keep last folder as UTX stem
                    int prev = preferredPackage.LastIndexOf('/');
                    if (prev >= 0)
                        preferredPackage = preferredPackage[(prev + 1)..];
                    texFileName = norm[(slash + 1)..];
                }
            }

            // UE2 Material=None: no diffuse (e.g. entrance1 windows). Opaque white reads as
            // bright plates in Unity; export as alpha-masked invisible instead.
            bool isNone = shortName.Equals("None", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(texFileName);

            // Tree leaves / cutouts: AlphaTest lives on the slot Shader (msleaf1_1),
            // not the Diffuse Texture leaf. Slot Material ObjectIndex is preserved above.
            MaterialAlphaInfo alpha = isNone
                ? new MaterialAlphaInfo { AlphaMode = "MASK", AlphaCutoff = 0f, DoubleSided = true }
                : ResolveMaterialAlpha(shortName, matName, materialAlphaLookup);

            int? baseColorTexIndex = null;
            string? displayTexName = texFileName;
            string? additiveSrcPath = null;
            if (!string.IsNullOrWhiteSpace(texFileName) && texturePathLookup != null)
            {
                string texBase = Path.GetFileNameWithoutExtension(texFileName);
                if (!string.IsNullOrWhiteSpace(preferredPackage) && !string.IsNullOrWhiteSpace(texBase))
                {
                    foreach (string key in new[]
                             {
                                 $"{preferredPackage}/{texBase}",
                                 $"{preferredPackage}/{texBase}.png",
                                 $"{preferredPackage}/{Path.GetFileName(texFileName)}",
                             })
                    {
                        if (texturePathLookup.TryGetValue(key, out string? pkgFound) && File.Exists(pkgFound))
                        {
                            additiveSrcPath = pkgFound;
                            break;
                        }
                    }
                }

                if (additiveSrcPath == null)
                {
                    foreach (string key in BuildTextureLookupKeys(Path.GetFileName(texFileName)))
                    {
                        if (texturePathLookup.TryGetValue(key, out string? found) && File.Exists(found))
                        {
                            additiveSrcPath = found;
                            break;
                        }
                    }
                }
            }

            // OB_Brighten / Add only when MaterialBlends says so — no name-gated fire guess.
            if (alpha.IsAdditive && additiveSrcPath != null)
            {
                string brighten = AdditiveAlphaPng.Ensure(additiveSrcPath);
                displayTexName = Path.GetFileName(brighten);
                string glbDir = Path.GetDirectoryName(glbOutputPath) ?? ".";
                string uri = GetRelativePath(Path.GetFullPath(glbDir), Path.GetFullPath(brighten))
                    .Replace('\\', '/');
                string cacheKey = Path.GetFileName(brighten);
                if (!textureIndexByName.TryGetValue(cacheKey, out int existingIdx))
                {
                    int imageIdx = images.Count;
                    images.Add(new GltfImage { uri = uri, name = Path.GetFileNameWithoutExtension(brighten) });
                    textures.Add(new GltfTexture { source = imageIdx, name = Path.GetFileNameWithoutExtension(brighten) });
                    existingIdx = textures.Count - 1;
                    textureIndexByName[cacheKey] = existingIdx;
                }

                baseColorTexIndex = existingIdx;
            }

            if (baseColorTexIndex == null
                && !string.IsNullOrWhiteSpace(texFileName)
                && TryResolveTextureIndexExternal(
                    texFileName,
                    texturePathLookup,
                    textureRelPathPrefix,
                    textureUriLookup,
                    glbOutputPath,
                    textureIndexByName,
                    images,
                    textures,
                    out int texIndex,
                    preferredPackage: preferredPackage))
            {
                baseColorTexIndex = texIndex;
            }

            // Re-evaluate None after texture resolve.
            isNone = shortName.Equals("None", StringComparison.OrdinalIgnoreCase)
                && baseColorTexIndex == null;

            var extras = new Dictionary<string, object>
            {
                ["l2MaterialRef"] = matName,
            };
            if (texFileName != null)
                extras["l2TextureFile"] = texFileName;
            if (alpha.IsAdditive)
                extras["l2OutputBlending"] = "OB_Brighten";

            // Keep Package.Material in the glTF name so Unity place-time can resolve
            // MaterialMeta Shader channels (P6.0) without scanning every UTX JSON.
            materials.Add(new GltfMaterial
            {
                name = displayTexName != null ? $"{matName} ({displayTexName})" : matName,
                pbrMetallicRoughness = new GltfPbrMetallicRoughness
                {
                    baseColorFactor = isNone
                        ? new float[] { 0.0f, 0.0f, 0.0f, 0.0f }
                        : new float[] { 1.0f, 1.0f, 1.0f, 1.0f },
                    metallicFactor = 0.0f,
                    roughnessFactor = 1.0f,
                    baseColorTexture = baseColorTexIndex.HasValue
                        ? new GltfTextureInfo { index = baseColorTexIndex.Value }
                        : null,
                },
                alphaMode = alpha.IsOpaque ? null : alpha.AlphaMode,
                alphaCutoff = !alpha.IsOpaque
                    && string.Equals(alpha.AlphaMode, "MASK", StringComparison.OrdinalIgnoreCase)
                    ? alpha.AlphaCutoff ?? 0f
                    : null,
                doubleSided = alpha.DoubleSided ? true : null,
                extras = extras,
            });
        }

        // Some exports do not resolve any UE2 material refs.
        // Emit one neutral fallback material so primitives can always bind a valid slot.
        if (materials.Count == 0)
        {
            materials.Add(new GltfMaterial
            {
                name = "Default",
                pbrMetallicRoughness = new GltfPbrMetallicRoughness
                {
                    baseColorFactor = new float[] { 1.0f, 1.0f, 1.0f, 1.0f },
                    metallicFactor = 0.0f,
                    roughnessFactor = 1.0f,
                },
                extras = new Dictionary<string, object>
                {
                    ["l2MaterialRef"] = "Default",
                },
            });
        }

        // Write each LOD as a glTF mesh
        for (int lodIdx = 0; lodIdx < mesh.Lods.Count; lodIdx++)
        {
            var lod = mesh.Lods[lodIdx];
            var primitives = new List<GltfPrimitive>();

            long binStart = binMs.Position;

            // --- Write positions ---
            Align(binMs, 4);
            int posByteOffset = (int)(binMs.Position - binStart);
            var posMin = new float[] { float.MaxValue, float.MaxValue, float.MaxValue };
            var posMax = new float[] { float.MinValue, float.MinValue, float.MinValue };
            foreach (var p in lod.Positions)
            {
                float px = SanitizeFloat(p.X);
                float py = SanitizeFloat(p.Y);
                float pz = SanitizeFloat(p.Z);

                binWriter.Write(px); binWriter.Write(py); binWriter.Write(pz);
                if (px < posMin[0]) posMin[0] = px;
                if (py < posMin[1]) posMin[1] = py;
                if (pz < posMin[2]) posMin[2] = pz;
                if (px > posMax[0]) posMax[0] = px;
                if (py > posMax[1]) posMax[1] = py;
                if (pz > posMax[2]) posMax[2] = pz;
            }
            int posByteLength = (int)(binMs.Position - binStart) - posByteOffset;
            int posAccessorIdx = accessors.Count;
            var posBvIdx = bufferViews.Count;
            bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + posByteOffset), byteLength = posByteLength, target = 34962 });
            accessors.Add(new Accessor
            {
                bufferView = posBvIdx,
                componentType = 5126, // FLOAT
                count = lod.Positions.Count,
                type = "VEC3",
                min = posMin,
                max = posMax,
            });

            // --- Write normals (if present) ---
            // UE2 can store zero-length normals on flat/degenerate wedges (e.g. interior_B_111
            // food01 plate). URP Lit + n=0 → NaN lighting / white bloom (FIX-P6.0-09 SMA1346).
            // Rebuild those from triangle faces — geometry-derived, not invented shading.
            int normalAccessorIdx = -1;
            if (lod.Normals.Count == lod.Positions.Count)
            {
                RepairZeroNormals(lod);
                Align(binMs, 4);
                int nrmByteOffset = (int)(binMs.Position - binStart);
                foreach (var n in lod.Normals)
                {
                    binWriter.Write(SanitizeFloat(n.X));
                    binWriter.Write(SanitizeFloat(n.Y));
                    binWriter.Write(SanitizeFloat(n.Z));
                }
                int nrmByteLength = (int)(binMs.Position - binStart) - nrmByteOffset;
                normalAccessorIdx = accessors.Count;
                var nrmBvIdx = bufferViews.Count;
                bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + nrmByteOffset), byteLength = nrmByteLength, target = 34962 });
                accessors.Add(new Accessor
                {
                    bufferView = nrmBvIdx,
                    componentType = 5126,
                    count = lod.Normals.Count,
                    type = "VEC3",
                });
            }

            // --- Write UV0 ---
            int uv0AccessorIdx = -1;
            if (lod.UV0.Count == lod.Positions.Count)
            {
                Align(binMs, 4);
                int uvByteOffset = (int)(binMs.Position - binStart);
                foreach (var uv in lod.UV0)
                {
                    binWriter.Write(SanitizeFloat(uv.X));
                    binWriter.Write(SanitizeFloat(uv.Y));
                }
                int uvByteLength = (int)(binMs.Position - binStart) - uvByteOffset;
                uv0AccessorIdx = accessors.Count;
                var uvBvIdx = bufferViews.Count;
                bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + uvByteOffset), byteLength = uvByteLength, target = 34962 });
                accessors.Add(new Accessor
                {
                    bufferView = uvBvIdx,
                    componentType = 5126,
                    count = lod.UV0.Count,
                    type = "VEC2",
                });
            }

            // --- Write TEXCOORD_1+ (FIX-P1.3-08) ---
            var extraUvAccessorIdx = new List<int>();
            for (int u = 0; u < lod.ExtraUVs.Count; u++)
            {
                var ch = lod.ExtraUVs[u];
                if (ch.Count != lod.Positions.Count) continue;
                Align(binMs, 4);
                int uvByteOffset = (int)(binMs.Position - binStart);
                foreach (var uv in ch)
                {
                    binWriter.Write(SanitizeFloat(uv.X));
                    binWriter.Write(SanitizeFloat(uv.Y));
                }
                int uvByteLength = (int)(binMs.Position - binStart) - uvByteOffset;
                int accIdx = accessors.Count;
                var uvBvIdx = bufferViews.Count;
                bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + uvByteOffset), byteLength = uvByteLength, target = 34962 });
                accessors.Add(new Accessor
                {
                    bufferView = uvBvIdx,
                    componentType = 5126,
                    count = ch.Count,
                    type = "VEC2",
                });
                extraUvAccessorIdx.Add(accIdx);
            }

            // --- Write COLOR_0 when non-white ColorStream (FIX-P1.3-07) ---
            int colorAccessorIdx = -1;
            if (lod.Colors.Count == lod.Positions.Count && lod.Colors.Count > 0)
            {
                Align(binMs, 4);
                int colByteOffset = (int)(binMs.Position - binStart);
                foreach (var c in lod.Colors)
                {
                    binWriter.Write(SanitizeFloat(c.X));
                    binWriter.Write(SanitizeFloat(c.Y));
                    binWriter.Write(SanitizeFloat(c.Z));
                    binWriter.Write(SanitizeFloat(c.W));
                }
                int colByteLength = (int)(binMs.Position - binStart) - colByteOffset;
                colorAccessorIdx = accessors.Count;
                var colBvIdx = bufferViews.Count;
                bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + colByteOffset), byteLength = colByteLength, target = 34962 });
                accessors.Add(new Accessor
                {
                    bufferView = colBvIdx,
                    componentType = 5126,
                    count = lod.Colors.Count,
                    type = "VEC4",
                });
            }

            // --- Write indices: one accessor per section for material separation ---
            var baseAttrs = new Dictionary<string, int>
            {
                ["POSITION"] = posAccessorIdx,
            };
            if (normalAccessorIdx >= 0)
                baseAttrs["NORMAL"] = normalAccessorIdx;
            if (uv0AccessorIdx >= 0)
                baseAttrs["TEXCOORD_0"] = uv0AccessorIdx;
            for (int u = 0; u < extraUvAccessorIdx.Count; u++)
                baseAttrs[$"TEXCOORD_{u + 1}"] = extraUvAccessorIdx[u];
            if (colorAccessorIdx >= 0)
                baseAttrs["COLOR_0"] = colorAccessorIdx;

            if (lod.Sections.Count == 0)
            {
                // No sections: write all indices as one primitive
                int indexCount = AlignDownToTriangles(lod.Indices.Count);
                if (indexCount == 0)
                    continue;

                Align(binMs, 4);
                int idxByteOffset = (int)(binMs.Position - binStart);
                for (int i = 0; i < indexCount; i++)
                    binWriter.Write(lod.Indices[i]);
                int idxByteLength = (int)(binMs.Position - binStart) - idxByteOffset;
                int idxAccessorIdx = accessors.Count;
                var idxBvIdx = bufferViews.Count;
                bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + idxByteOffset), byteLength = idxByteLength, target = 34963 });
                accessors.Add(new Accessor
                {
                    bufferView = idxBvIdx,
                    componentType = 5123,
                    count = indexCount,
                    type = "SCALAR",
                });
                primitives.Add(new GltfPrimitive
                {
                    attributes = baseAttrs,
                    indices = idxAccessorIdx,
                    mode = 4,
                    material = materials.Count > 0 ? 0 : null,
                });
            }
            else
            {
                // Per-section primitives for material mapping
                // Section FirstIndex is in uint16 index units (not bytes)
                for (int si = 0; si < lod.Sections.Count; si++)
                {
                    var section = lod.Sections[si];
                    int startIndex = section.FirstIndex;
                    if (startIndex < 0 || startIndex >= lod.Indices.Count)
                        continue;

                    int indexCount = section.NumFaces * TriangleIndexArity;
                    if (startIndex + indexCount > lod.Indices.Count)
                        indexCount = Math.Max(0, lod.Indices.Count - startIndex);

                    // glTF triangles require the accessor count to be a multiple of 3.
                    // Some UE2 sections overrun the index buffer by 1-2 indices after clamping.
                    indexCount = AlignDownToTriangles(indexCount);
                    if (indexCount == 0) continue;

                    Align(binMs, 4);
                    int idxByteOffset = (int)(binMs.Position - binStart);
                    for (int i = 0; i < indexCount; i++)
                        binWriter.Write(lod.Indices[startIndex + i]);
                    int idxByteLength = (int)(binMs.Position - binStart) - idxByteOffset;
                    int idxAccessorIdx = accessors.Count;
                    var idxBvIdx = bufferViews.Count;
                    bufferViews.Add(new BufferView { buffer = 0, byteOffset = (int)(binStart + idxByteOffset), byteLength = idxByteLength, target = 34963 });
                    accessors.Add(new Accessor
                    {
                        bufferView = idxBvIdx,
                        componentType = 5123,
                        count = indexCount,
                        type = "SCALAR",
                    });

                    // Determine material index from section name (slot UMaterial path)
                    int? matIdx = null;
                    if (!string.IsNullOrEmpty(section.MaterialName) && section.MaterialName != "material_0")
                    {
                        string sectionShort = section.MaterialName.Contains('.')
                            ? section.MaterialName.Substring(section.MaterialName.LastIndexOf('.') + 1)
                            : section.MaterialName;
                        for (int mi = 0; mi < mesh.Materials.Count; mi++)
                        {
                            string mname = mesh.Materials[mi];
                            string shortName = mname.Contains('.') ? mname.Substring(mname.LastIndexOf('.') + 1) : mname;
                            if (string.Equals(mname, section.MaterialName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(shortName, sectionShort, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(shortName, section.MaterialName, StringComparison.OrdinalIgnoreCase))
                            {
                                matIdx = mi;
                                break;
                            }
                        }
                        // Fallback: section index maps to Materials(Index) like UE2 GetSkin
                        if (matIdx == null && mesh.Materials.Count > 0)
                            matIdx = Math.Min(si, mesh.Materials.Count - 1);
                    }

                    primitives.Add(new GltfPrimitive
                    {
                        attributes = baseAttrs,
                        indices = idxAccessorIdx,
                        mode = 4,
                        material = matIdx ?? (materials.Count > 0 ? 0 : null),
                    });
                }
            }

            // A glTF mesh must contain at least one primitive.
            // Some legacy UE2 exports have no usable triangles after sanitization.
            if (primitives.Count == 0)
                continue;

            meshes.Add(new GltfMesh
            {
                name = lodIdx == 0 ? mesh.Name : $"{mesh.Name}_LOD{lodIdx}",
                primitives = primitives,
            });
        }

        // Textures are now external (URI-based), no embedded payloads.
        // The images array already has uri entries set by TryResolveTextureIndexExternal.

        // Binary buffer is exactly what we wrote
        var binBuffer = binMs.ToArray();
        int binLength = binBuffer.Length;

        // Build JSON
        var gltf = new GltfRoot
        {
            asset = new GltfAsset { version = "2.0", generator = "L2.Convert.Mesh" },
            scene = 0,
            scenes = new List<GltfScene> { new GltfScene { nodes = new List<int>() } },
            nodes = new List<GltfNode>(),
            meshes = meshes,
            accessors = accessors,
            bufferViews = bufferViews,
            buffers = new List<GltfBuffer> { new GltfBuffer { byteLength = binLength } },
            materials = materials.Count > 0 ? materials : null,
            images = images.Count > 0 ? images : null,
            textures = textures.Count > 0 ? textures : null,
        };

        // Each mesh gets a node
        for (int i = 0; i < meshes.Count; i++)
        {
            gltf.nodes.Add(new GltfNode { mesh = i, name = meshes[i].name });
            gltf.scenes[0].nodes.Add(i);
        }

        string json = JsonSerializer.Serialize(gltf, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });

        // Write GLB header
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        // Pad JSON to 4-byte alignment with spaces
        int jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
        if (jsonPad > 0)
        {
            Array.Resize(ref jsonBytes, jsonBytes.Length + jsonPad);
            for (int i = jsonBytes.Length - jsonPad; i < jsonBytes.Length; i++)
                jsonBytes[i] = 0x20; // space padding
        }

        // Pad bin to 4-byte alignment
        int binPad = (4 - (binLength % 4)) % 4;
        if (binPad > 0)
        {
            Array.Resize(ref binBuffer, binLength + binPad);
        }
        int paddedBinLength = binLength + binPad;

        // GLB header: 12 bytes
        uint magic = 0x46546C67; // "glTF"
        uint version = 2;
        uint totalLength = (uint)(12 + 8 + jsonBytes.Length + 8 + paddedBinLength);

        var headerWriter = new BinaryWriter(stream);
        headerWriter.Write(magic);
        headerWriter.Write(version);
        headerWriter.Write(totalLength);

        // JSON chunk
        headerWriter.Write((uint)jsonBytes.Length);
        headerWriter.Write(0x4E4F534A); // "JSON" chunk type
        headerWriter.Write(jsonBytes);

        // BIN chunk
        headerWriter.Write((uint)paddedBinLength);
        headerWriter.Write(0x004E4942u); // "BIN\0" chunk type
        headerWriter.Write(binBuffer);
    }

    private static int AlignDownToTriangles(int indexCount)
    {
        if (indexCount <= 0)
            return 0;

        return indexCount - (indexCount % TriangleIndexArity);
    }

    private static float SanitizeFloat(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return 0.0f;
        return value;
    }

    /// <summary>
    /// Replace zero / non-finite normals with area-weighted face normals from indexed tris.
    /// Leaves authored non-zero normals untouched.
    /// </summary>
    private static void RepairZeroNormals(StaticMeshLod lod)
    {
        if (lod.Normals.Count != lod.Positions.Count || lod.Indices.Count < 3)
            return;

        bool anyZero = false;
        for (int i = 0; i < lod.Normals.Count; i++)
        {
            var n = lod.Normals[i];
            if (float.IsNaN(n.X) || float.IsNaN(n.Y) || float.IsNaN(n.Z)
                || float.IsInfinity(n.X) || float.IsInfinity(n.Y) || float.IsInfinity(n.Z)
                || n.LengthSquared() < 1e-12f)
            {
                anyZero = true;
                break;
            }
        }

        if (!anyZero)
            return;

        var accum = new Vector3[lod.Positions.Count];
        int triCount = AlignDownToTriangles(lod.Indices.Count);
        for (int i = 0; i < triCount; i += TriangleIndexArity)
        {
            int ia = lod.Indices[i];
            int ib = lod.Indices[i + 1];
            int ic = lod.Indices[i + 2];
            if (ia >= lod.Positions.Count || ib >= lod.Positions.Count || ic >= lod.Positions.Count)
                continue;

            Vector3 ab = lod.Positions[ib] - lod.Positions[ia];
            Vector3 ac = lod.Positions[ic] - lod.Positions[ia];
            Vector3 face = Vector3.Cross(ab, ac);
            if (face.LengthSquared() < 1e-20f)
                continue;

            accum[ia] += face;
            accum[ib] += face;
            accum[ic] += face;
        }

        for (int i = 0; i < lod.Normals.Count; i++)
        {
            var n = lod.Normals[i];
            bool bad = float.IsNaN(n.X) || float.IsNaN(n.Y) || float.IsNaN(n.Z)
                       || float.IsInfinity(n.X) || float.IsInfinity(n.Y) || float.IsInfinity(n.Z)
                       || n.LengthSquared() < 1e-12f;
            if (!bad)
                continue;

            Vector3 a = accum[i];
            if (a.LengthSquared() < 1e-20f)
            {
                // Isolated / degenerate — keep a unit up so Lit stays finite.
                lod.Normals[i] = Vector3.UnitY;
            }
            else
            {
                lod.Normals[i] = Vector3.Normalize(a);
            }
        }
    }

    private static void Align(MemoryStream ms, int alignment)
    {
        long pos = ms.Position;
        int pad = (int)((alignment - (pos % alignment)) % alignment);
        if (pad > 0)
            ms.Write(new byte[pad], 0, pad);
    }

    private static string? ResolveMaterialRefToPng(string matRef)
    {
        string trimmed = StripObjectRefSuffix(matRef);
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
            return null;

        string baseName = trimmed;
        if (baseName.Contains('.'))
            baseName = baseName.Substring(baseName.LastIndexOf('.') + 1);

        return baseName + ".png";
    }

    private static MaterialAlphaInfo ResolveMaterialAlpha(
        string shortName,
        string matName,
        IReadOnlyDictionary<string, MaterialAlphaInfo>? materialAlphaLookup)
    {
        if (materialAlphaLookup == null || materialAlphaLookup.Count == 0)
            return MaterialAlphaInfo.Opaque;

        // Flags come from the slot UMaterial only — never from Diffuse PNG basename.
        foreach (string key in BuildMaterialLookupKeys(shortName, matName))
        {
            if (materialAlphaLookup.TryGetValue(key, out MaterialAlphaInfo? found) && found != null)
                return found;
        }

        return MaterialAlphaInfo.Opaque;
    }

    private static bool TryResolveTextureIndexExternal(
        string textureFileName,
        IReadOnlyDictionary<string, string>? texturePathLookup,
        string? textureRelPathPrefix,
        IReadOnlyDictionary<string, string>? textureUriLookup,
        string glbOutputPath,
        Dictionary<string, int> textureIndexByName,
        List<GltfImage> images,
        List<GltfTexture> textures,
        out int textureIndex,
        string? preferredPackage = null)
    {
        textureIndex = -1;

        string candidateName = Path.GetFileName(textureFileName);
        string baseName = Path.GetFileNameWithoutExtension(candidateName);
        if (string.IsNullOrWhiteSpace(candidateName))
            return false;

        string cacheKey = string.IsNullOrWhiteSpace(preferredPackage)
            ? candidateName
            : $"{preferredPackage}/{candidateName}";
        if (textureIndexByName.TryGetValue(cacheKey, out textureIndex))
            return true;

        // Determine the URI for this texture.
        string? resolvedUri = null;

        // Priority 1: exact PNG leaf from MaterialTextureMap (package then basename).
        // No token aliases — those overrode correct per-package Diffuse leaves.
        if (textureUriLookup != null && !string.IsNullOrWhiteSpace(baseName))
        {
            if (!string.IsNullOrWhiteSpace(preferredPackage))
            {
                textureUriLookup.TryGetValue($"{preferredPackage}/{baseName}", out resolvedUri);
                if (resolvedUri == null)
                {
                    string trimmed = baseName.Trim();
                    if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                        textureUriLookup.TryGetValue($"{preferredPackage}/{trimmed}", out resolvedUri);
                }
            }

            if (resolvedUri == null)
                textureUriLookup.TryGetValue(baseName, out resolvedUri);
            if (resolvedUri == null)
            {
                string trimmed = baseName.Trim();
                if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                    textureUriLookup.TryGetValue(trimmed, out resolvedUri);
            }
        }

        // Priority 2: If no pre-computed URI, fall back to path-based lookup.
        if (resolvedUri == null && texturePathLookup != null)
        {
            string? sourcePath = null;

            if (!string.IsNullOrWhiteSpace(preferredPackage))
            {
                foreach (string key in new[]
                         {
                             $"{preferredPackage}/{baseName}",
                             $"{preferredPackage}/{baseName}.png",
                             $"{preferredPackage}/{candidateName}",
                         })
                {
                    if (texturePathLookup.TryGetValue(key, out var pkgPath) && File.Exists(pkgPath))
                    {
                        sourcePath = pkgPath;
                        break;
                    }
                }
            }

            var lookupKeys = new List<string>();
            foreach (string key in BuildTextureLookupKeys(candidateName))
            {
                lookupKeys.Add(key);
                string keyWithoutExt = Path.GetFileNameWithoutExtension(key);
                if (!string.Equals(keyWithoutExt + ".png", key, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(keyWithoutExt + ".tga", key, StringComparison.OrdinalIgnoreCase))
                {
                    lookupKeys.Add(keyWithoutExt + ".png");
                    lookupKeys.Add(keyWithoutExt + ".tga");
                }
            }

            if (sourcePath == null)
            {
                foreach (string key in lookupKeys)
                {
                    if (texturePathLookup.TryGetValue(key, out var foundPath) && File.Exists(foundPath))
                    {
                        sourcePath = foundPath;
                        break;
                    }
                }
            }

            if (sourcePath == null && !string.IsNullOrWhiteSpace(baseName))
            {
                // Trailing-space only (UE export names literally keep spaces) — no _A/_B/_m aliases.
                string trimmed = baseName.Trim();
                if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                {
                    foreach (string ext in new[] { ".png", ".tga" })
                    {
                        if (!string.IsNullOrWhiteSpace(preferredPackage))
                        {
                            string pkgKey = $"{preferredPackage}/{trimmed}{ext}";
                            if (texturePathLookup.TryGetValue(pkgKey, out string? pkgPath) && File.Exists(pkgPath))
                            {
                                sourcePath = pkgPath;
                                break;
                            }
                        }

                        foreach (string key in BuildTextureLookupKeys(trimmed + ext))
                        {
                            if (texturePathLookup.TryGetValue(key, out string? foundPath) && File.Exists(foundPath))
                            {
                                sourcePath = foundPath;
                                break;
                            }
                        }
                        if (sourcePath != null)
                            break;
                    }
                }
            }

            if (sourcePath == null)
                return false;

            string pngFileName = baseName + ".png";
            string pngFileOnDisk = Path.ChangeExtension(sourcePath, ".png");
            if (!string.IsNullOrWhiteSpace(textureRelPathPrefix))
            {
                resolvedUri = textureRelPathPrefix + pngFileName;
            }
            else
            {
                string glbDir = Path.GetDirectoryName(glbOutputPath) ?? ".";
                string fullGlbDir = Path.GetFullPath(glbDir);
                string fullTexPath = Path.GetFullPath(File.Exists(pngFileOnDisk) ? pngFileOnDisk : sourcePath);
                resolvedUri = GetRelativePath(fullGlbDir, fullTexPath);
            }
        }

        if (resolvedUri == null)
            return false;

        int imageIdx = images.Count;
        images.Add(new GltfImage
        {
            uri = resolvedUri,
            name = baseName,
        });

        textures.Add(new GltfTexture
        {
            source = imageIdx,
            name = baseName,
        });

        textureIndex = textures.Count - 1;
        textureIndexByName[cacheKey] = textureIndex;
        return true;
    }

    private static string? ExtractPackageName(string matName)
    {
        if (string.IsNullOrWhiteSpace(matName))
            return null;
        string trimmed = StripObjectRefSuffix(matName.Trim());
        int dot = trimmed.IndexOf('.');
        if (dot <= 0)
            return null;
        return trimmed[..dot];
    }

    private static IEnumerable<string> BuildMaterialLookupKeys(string shortName, string matName)
    {
        // Order matters: package-qualified MaterialTextureMap keys first.
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            string stripped = StripObjectRefSuffix(value);
            if (string.IsNullOrWhiteSpace(stripped) || !seen.Add(stripped))
                return;
            ordered.Add(stripped);
        }

        string shortLeaf = StripObjectRefSuffix(shortName);
        string matLeaf = StripObjectRefSuffix(matName.Contains('.')
            ? matName.Substring(matName.LastIndexOf('.') + 1)
            : matName);
        string? pkg = ExtractPackageName(matName);

        if (!string.IsNullOrWhiteSpace(pkg))
        {
            Add($"{pkg}.{shortLeaf}");
            Add($"{pkg}.{matLeaf}");
        }

        Add(matName);
        Add(shortName);
        Add(shortLeaf);
        Add(matLeaf);

        return ordered;
    }

    private static string StripObjectRefSuffix(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;

        string trimmed = value.Trim();
        var match = System.Text.RegularExpressions.Regex.Match(
            trimmed,
            @"^(.+?)\s*\((?:Ex|Im)port\[\d+\]\)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : trimmed;
    }

    private static IEnumerable<string> BuildTextureLookupKeys(string fileName)
    {
        string leaf = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(leaf))
            yield break;

        yield return leaf;
        string baseName = Path.GetFileNameWithoutExtension(leaf);
        if (!string.IsNullOrWhiteSpace(baseName))
            yield return baseName;

        // Match PNGs whose UE names keep trailing spaces.
        string trimmedLeaf = leaf.Trim();
        if (!string.Equals(trimmedLeaf, leaf, StringComparison.Ordinal))
            yield return trimmedLeaf;
        string trimmedBase = baseName.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedBase)
            && !string.Equals(trimmedBase, baseName, StringComparison.Ordinal))
        {
            yield return trimmedBase;
            yield return trimmedBase + ".png";
        }
    }

    /// <summary>
    /// Computes a relative path from one directory to a file.
    /// Uses forward slashes (URI style) for glTF compatibility.
    /// </summary>
    private static string GetRelativePath(string fromDir, string toFile)
    {
        fromDir = fromDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        string[] fromParts = fromDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string[] toParts = toFile.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        int commonLen = 0;
        while (commonLen < fromParts.Length && commonLen < toParts.Length
               && string.Equals(fromParts[commonLen], toParts[commonLen], StringComparison.OrdinalIgnoreCase))
        {
            commonLen++;
        }

        var result = new System.Text.StringBuilder();
        for (int i = commonLen; i < fromParts.Length; i++)
            result.Append("../");
        for (int i = commonLen; i < toParts.Length; i++)
        {
            if (i > commonLen) result.Append('/');
            result.Append(toParts[i]);
        }

        return result.ToString();
    }

    // Token / fuzzy URI aliases removed — MaterialTextureMap (GetParams) is authoritative.
}

// ---- glTF JSON model types ----

internal sealed class GltfRoot
{
    public GltfAsset asset { get; set; } = new();
    public int scene { get; set; }
    public List<GltfScene> scenes { get; set; } = new();
    public List<GltfNode> nodes { get; set; } = new();
    public List<GltfMesh> meshes { get; set; } = new();
    public List<Accessor> accessors { get; set; } = new();
    public List<BufferView> bufferViews { get; set; } = new();
    public List<GltfBuffer> buffers { get; set; } = new();
    public List<GltfMaterial>? materials { get; set; }
    public List<GltfImage>? images { get; set; }
    public List<GltfTexture>? textures { get; set; }
    public List<string>? extensionsUsed { get; set; }
    public List<string>? extensionsRequired { get; set; }
}

internal sealed class GltfAsset
{
    public string version { get; set; } = "2.0";
    public string generator { get; set; } = "";
}

internal sealed class GltfScene
{
    public List<int> nodes { get; set; } = new();
    public string? name { get; set; }
}

internal sealed class GltfNode
{
    public int? mesh { get; set; }
    public string? name { get; set; }
    public float[]? translation { get; set; }
    public float[]? rotation { get; set; }
    public float[]? scale { get; set; }
}

internal sealed class GltfMesh
{
    public string name { get; set; } = "";
    public List<GltfPrimitive> primitives { get; set; } = new();
}

internal sealed class GltfPrimitive
{
    public Dictionary<string, int> attributes { get; set; } = new();
    public int indices { get; set; }
    public int mode { get; set; } = 4;
    public int? material { get; set; }
}

internal sealed class Accessor
{
    public int bufferView { get; set; }
    public int componentType { get; set; }
    public int count { get; set; }
    public string type { get; set; } = "";
    public float[]? min { get; set; }
    public float[]? max { get; set; }
}

internal sealed class BufferView
{
    public int buffer { get; set; }
    public int byteOffset { get; set; }
    public int byteLength { get; set; }
    public int? target { get; set; }
    public int? byteStride { get; set; }
}

internal sealed class GltfBuffer
{
    public int byteLength { get; set; }
    public string? uri { get; set; }
}

internal sealed class GltfMaterial
{
    public string? name { get; set; }
    public GltfPbrMetallicRoughness? pbrMetallicRoughness { get; set; }
    public string? alphaMode { get; set; }
    public float? alphaCutoff { get; set; }
    public bool? doubleSided { get; set; }
    public Dictionary<string, object>? extensions { get; set; }
    public Dictionary<string, object>? extras { get; set; }
}

internal sealed class GltfPbrMetallicRoughness
{
    public float[]? baseColorFactor { get; set; }
    public float metallicFactor { get; set; } = 1.0f;
    public float roughnessFactor { get; set; } = 1.0f;
    public GltfTextureInfo? baseColorTexture { get; set; }
}

internal sealed class GltfTextureInfo
{
    public int index { get; set; }
    public int? texCoord { get; set; }
    public Dictionary<string, object>? extras { get; set; }
}

internal sealed class GltfTexture
{
    public int? sampler { get; set; }
    public int? source { get; set; }
    public string? name { get; set; }
}

internal sealed class GltfImage
{
    public string? uri { get; set; }
    public string? name { get; set; }
    public int? bufferView { get; set; }
    public string? mimeType { get; set; }
}