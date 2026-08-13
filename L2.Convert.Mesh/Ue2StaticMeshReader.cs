using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using L2.Core.Coords;
using L2.Core.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.Mesh;

/// <summary>
/// Reads UStaticMesh export data from UE2 packages and produces StaticMeshData.
/// Uses UnrealStream for proper UE2 binary parsing (compact indices, endian-aware reads).
/// 
/// Binary layout for L2 Interlude (v123, standard UE2 path) — verified AUDIT-GH-MESH:
///   Ghidra Engine.dll: UStaticMesh_Serialize @ 106f7a40 (export 103108c5),
///   FStaticMeshSection_Serialize @ 103ec2e0, UStaticMesh_GetSkin @ 103786d0.
///   UObject::Serialize (tagged properties):
///     - TArray&lt;FStaticMeshMaterial&gt; Materials
///       (each element: nested UE1/UE2 tags — Material ObjectProperty + bools — until None)
///     - UseSimpleLineCollision (bool)
///     - UseSimpleBoxCollision (bool)
///     - UseSimpleKarmaCollision (bool)
///     - UseVertexColor (bool)
///   UPrimitive::Serialize:
///     - FBox BoundingBox (6 floats + 1 byte IsValid)
///     - FSphere BoundingSphere (4 floats)
///   UStaticMesh::Serialize (Ver &gt;= 112):
///     - TArray&lt;FStaticMeshSection&gt; Sections (IsStrip INT + 5×uint16 = 14 bytes each)
///     - FBox BoundingBox (duplicate)
///     - FStaticMeshVertexStream (TArray vertex + int Revision)
///     - ColorStream (TArray FColor + int Revision)
///     - AlphaStream (TArray FColor + int Revision)
///     - UVStream[] (TArray FMeshUVFloat + int CoordinateIndex + int Revision per channel)
///     - IndexStream1 (TArray uint16)
///     - IndexStream2 (TArray uint16)
///     - f108 (ObjectIndex) — then collision/kDOP/Licensee extras (skipped)
/// </summary>
public sealed class Ue2StaticMeshReader
{
    public static StaticMeshData Read(UnrealPackage pkg, ExportTableEntry export)
    {
        try
        {
            return ReadInternal(pkg, export);
        }
        catch
        {
            string meshName = pkg.GetName(export.ObjectNameIndex);
            return MakeEmpty(meshName, new List<int>(), pkg);
        }
    }

    private static StaticMeshData ReadInternal(UnrealPackage pkg, ExportTableEntry export)
    {
        var data = pkg.ReadObjectData(export);
        using var ms = new MemoryStream(data);
        using var r = new UnrealStream(ms, pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);
        string meshName = pkg.GetName(export.ObjectNameIndex);

        // ===== Tagged Properties (UObject::Serialize) =====
        List<int> materialRefs;
        
        // Peek at first byte to decide: if it could be a valid name index, try tagged props
        long savedPos = r.Position;
        int firstCompactIdx = 0;
        bool looksLikeTagged = false;
        try
        {
            firstCompactIdx = r.ReadCompactIndex();
            looksLikeTagged = firstCompactIdx >= 0 && firstCompactIdx < pkg.Names.Count;
        }
        catch { looksLikeTagged = false; }
        r.Position = savedPos;

        if (looksLikeTagged)
        {
            if (!TryReadTaggedProperties(r, pkg, out materialRefs))
            {
                materialRefs = new List<int>();
                r.Position = 0;
            }
        }
        else
        {
            materialRefs = new List<int>();
            r.Position = 0;
        }

        // ===== UPrimitive::Serialize =====
        var bounds = ReadFBox(r);
        r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); // BoundingSphere

        // ===== UStaticMesh::Serialize =====

        // Sections: Interlude FStaticMeshSection Ver>=112 disk = IsStrip(INT)+5×WORD (14B).
        // Cite: Engine.dll FStaticMeshSection_Serialize @ 103ec2e0 (export path via 10308a17).
        // In-memory element size 0x14 (LegacyMaterial @0 unused in this path).
        int sectionCount = r.ReadCompactIndex();
        if (sectionCount < 0 || sectionCount > 1000) sectionCount = 0;
        var sections = new List<(bool IsStrip, int FirstIndex, int NumFaces)>();
        for (int i = 0; i < sectionCount && r.Position + 14 <= r.Length; i++)
        {
            int isStrip = r.ReadInt32(); // IsStrip / UModel f4
            ushort firstIndex = r.ReadUInt16();
            r.ReadUInt16(); // MinVertexIndex / FirstVertex
            r.ReadUInt16(); // MaxVertexIndex / LastVertex
            r.ReadUInt16(); // NumTriangles / fE
            ushort numFaces = r.ReadUInt16(); // NumPrimitives — DrawSection uses this
            sections.Add((isStrip != 0, firstIndex, numFaces));
        }

        // Second BoundingBox
        if (r.Position + 25 <= r.Length)
            ReadFBox(r);
        else { r.Position = r.Length; return MakeEmpty(meshName, materialRefs, pkg); }

        // VertexStream
        if (r.Position + 8 > r.Length) return MakeEmpty(meshName, materialRefs, pkg);
        int vertCount = r.ReadCompactIndex();
        if (vertCount < 0 || vertCount > 1000000) vertCount = 0;
        if (r.Position + (long)vertCount * 24 + 4 > r.Length) vertCount = (int)((r.Length - r.Position - 4) / 24);
        if (vertCount < 0) vertCount = 0;
        
        var positions = new List<Vector3>(vertCount);
        var normals = new List<Vector3>(vertCount);
        for (int i = 0; i < vertCount; i++)
        {
            positions.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
            normals.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        }
        r.ReadInt32(); // Revision

        // ColorStream — FColor BGRA; keep RGBA floats when any non-white (FIX-P1.3-07).
        if (r.Position + 4 > r.Length) return MakeEmpty(meshName, materialRefs, pkg);
        int colorCount = r.ReadCompactIndex();
        if (colorCount < 0 || colorCount > 1000000) colorCount = 0;
        if (r.Position + colorCount * 4 + 4 > r.Length) colorCount = (int)((r.Length - r.Position - 4) / 4);
        if (colorCount < 0) colorCount = 0;
        bool nonWhiteColors = false;
        var rawColors = new List<Vector4>(colorCount);
        for (int i = 0; i < colorCount; i++)
        {
            uint c = r.ReadUInt32();
            if (c != 0xFFFFFFFFu) nonWhiteColors = true;
            // UE2 FColor memory layout: B,G,R,A
            float b = (c & 0xFFu) / 255f;
            float g = ((c >> 8) & 0xFFu) / 255f;
            float rCh = ((c >> 16) & 0xFFu) / 255f;
            float a = ((c >> 24) & 0xFFu) / 255f;
            rawColors.Add(new Vector4(rCh, g, b, a));
        }
        if (r.Position + 4 > r.Length) { r.Position = r.Length; }
        else r.ReadInt32(); // Revision

        // AlphaStream (not exported — no authored use found in AUDIT-GH-MESH)
        if (r.Position + 4 > r.Length) return MakeEmpty(meshName, materialRefs, pkg);
        int alphaCount = r.ReadCompactIndex();
        if (alphaCount < 0 || alphaCount > 1000000) alphaCount = 0;
        if (r.Position + alphaCount * 4 + 4 > r.Length) alphaCount = (int)((r.Length - r.Position - 4) / 4);
        if (alphaCount < 0) alphaCount = 0;
        r.Position += alphaCount * 4;
        if (r.Position + 4 > r.Length) { r.Position = r.Length; }
        else r.ReadInt32(); // Revision

        // UVStream[]
        if (r.Position + 4 > r.Length) return MakeEmpty(meshName, materialRefs, pkg);
        int uvStreamCount = r.ReadCompactIndex();
        if (uvStreamCount < 0 || uvStreamCount > 16) uvStreamCount = 0;
        var uvChannels = new List<List<Vector2>>();
        for (int c = 0; c < uvStreamCount; c++)
        {
            if (r.Position + 4 > r.Length) break;
            int uvCount = r.ReadCompactIndex();
            if (uvCount < 0 || uvCount > 1000000) { uvCount = 0; break; }
            if (r.Position + uvCount * 8 + 8 > r.Length) uvCount = (int)((r.Length - r.Position - 8) / 8);
            if (uvCount < 0) uvCount = 0;
            var uvs = new List<Vector2>(uvCount);
            for (int j = 0; j < uvCount; j++)
                uvs.Add(new Vector2(r.ReadSingle(), r.ReadSingle()));
            if (r.Position + 8 > r.Length) break;
            r.ReadInt32(); // f10
            r.ReadInt32(); // f1C
            uvChannels.Add(uvs);
        }

        // IndexStream1
        if (r.Position + 4 > r.Length) return MakeEmpty(meshName, materialRefs, pkg);
        int idxCount = r.ReadCompactIndex();
        if (idxCount < 0 || idxCount > 1000000) idxCount = 0;
        if (r.Position + idxCount * 2 > r.Length) idxCount = (int)((r.Length - r.Position) / 2);
        if (idxCount < 0) idxCount = 0;
        var indices = new List<ushort>(idxCount);
        for (int i = 0; i < idxCount; i++)
            indices.Add(r.ReadUInt16());

        // IndexStream2
        if (r.Position + 4 <= r.Length)
        {
            int idx2Count = r.ReadCompactIndex();
            if (idx2Count < 0) idx2Count = 0;
            if (r.Position + idx2Count * 2 > r.Length) idx2Count = (int)((r.Length - r.Position) / 2);
            if (idx2Count < 0) idx2Count = 0;
            r.Position += idx2Count * 2;
        }

        // f108 (ObjectIndex) - skip if available
        if (r.Position + 1 <= r.Length)
            r.ReadCompactIndex();

        // ===== Assemble =====

        // UE2 -> glTF file meters: Y↔Z + cm→m (glTFast −X yields mirrored Unity X).
        UeCoords.PositionToGltfMeters(bounds.Min.X, bounds.Min.Y, bounds.Min.Z, out float bMinX, out float bMinY, out float bMinZ);
        UeCoords.PositionToGltfMeters(bounds.Max.X, bounds.Max.Y, bounds.Max.Z, out float bMaxX, out float bMaxY, out float bMaxZ);
        var result = new StaticMeshData
        {
            Name = meshName,
            ColorStreamCount = colorCount,
            AlphaStreamCount = alphaCount,
            HasNonWhiteVertexColors = nonWhiteColors,
            Bounds = new BoundingBox
            {
                Min = new Vector3(MathF.Min(bMinX, bMaxX), MathF.Min(bMinY, bMaxY), MathF.Min(bMinZ, bMaxZ)),
                Max = new Vector3(MathF.Max(bMinX, bMaxX), MathF.Max(bMinY, bMaxY), MathF.Max(bMinZ, bMaxZ)),
            },
        };

        var meshPos = new List<Vector3>(vertCount);
        var meshNrm = new List<Vector3>(vertCount);
        for (int i = 0; i < vertCount; i++)
        {
            var p = positions[i]; var n = normals[i];
            UeCoords.PositionToGltfMeters(p.X, p.Y, p.Z, out float px, out float py, out float pz);
            UeCoords.DirectionToGltf(n.X, n.Y, n.Z, out float nx, out float ny, out float nz);
            meshPos.Add(new Vector3(px, py, pz));
            meshNrm.Add(new Vector3(nx, ny, nz));
        }

        // UV: keep UE2/UModel TexUV as-is (no 1−V). Matches FIX-P1.5-05 / ExportGLTF.
        var meshUV0 = new List<Vector2>(vertCount);
        if (uvChannels.Count > 0 && uvChannels[0].Count > 0)
        {
            var ch0 = uvChannels[0];
            for (int i = 0; i < vertCount && i < ch0.Count; i++)
                meshUV0.Add(new Vector2(ch0[i].X, ch0[i].Y));
        }
        while (meshUV0.Count < vertCount) meshUV0.Add(Vector2.Zero);

        var extraUVs = new List<List<Vector2>>();
        for (int c = 1; c < uvStreamCount && c < uvChannels.Count; c++)
        {
            var ch = new List<Vector2>(vertCount);
            var src = uvChannels[c];
            for (int i = 0; i < vertCount && i < src.Count; i++)
                ch.Add(new Vector2(src[i].X, src[i].Y));
            while (ch.Count < vertCount) ch.Add(Vector2.Zero);
            extraUVs.Add(ch);
        }

        var meshColors = new List<Vector4>();
        if (nonWhiteColors && rawColors.Count > 0)
        {
            for (int i = 0; i < vertCount && i < rawColors.Count; i++)
                meshColors.Add(rawColors[i]);
            while (meshColors.Count < vertCount)
                meshColors.Add(Vector4.One);
        }

        var meshIdx = new List<ushort>(idxCount);
        meshIdx.AddRange(indices);
        // Keep UE winding: PositionToGltfMeters has no baked −X; glTFast (−X + a,c,b)
        // preserves outward faces in mirrored Unity space.

        var lod = new StaticMeshLod
        {
            Positions = meshPos, Normals = meshNrm,
            UV0 = meshUV0, ExtraUVs = extraUVs,
            Colors = meshColors,
            Indices = meshIdx, Sections = new List<MeshSection>(),
        };

        // Keep slot UMaterial ObjectIndex paths (Shader/FinalBlend/Texture/Combiner).
        // Diffuse Texture leaf is resolved in GltfWriter via MaterialTextureMap /
        // shader→PNG lookup — never overwrite the slot name with Diffuse.
        // Package-qualify so texture URI resolve can disambiguate basename collisions.
        result.Materials = new List<string>();
        var seen = new HashSet<int>();
        foreach (int mr in materialRefs)
        {
            if (!seen.Add(mr)) continue;

            string resolved = pkg.ResolveObjectIndex(new ObjectIndex(mr));
            string? texPkg = TryGetImportRootPackage(pkg, mr);
            result.Materials.Add(FormatSlotMaterialRef(resolved, texPkg));
        }

        // Map sections to materials: section index → Materials(Index) like GetSkin
        // Cite: UStaticMesh_GetSkin @ 103786d0 (export 1030d53a).
        for (int si = 0; si < sections.Count; si++)
        {
            var (isStrip, fi, nf) = sections[si];
            string materialName = "material_0";
            if (si < materialRefs.Count)
            {
                string resolved = pkg.ResolveObjectIndex(new ObjectIndex(materialRefs[si]));
                string? texPkg = TryGetImportRootPackage(pkg, materialRefs[si]);
                materialName = FormatSlotMaterialRef(resolved, texPkg);
            }

            lod.Sections.Add(new MeshSection
            {
                IsStrip = isStrip,
                FirstIndex = fi,
                NumFaces = nf,
                MaterialName = materialName,
            });
        }
        result.Lods.Add(lod);

        return result;
    }

    /// <summary>
    /// Reads UE2 tagged properties until "None" sentinel, or falls back to no-properties.
    /// Returns true if properties were successfully read, false if fallback was used.
    /// </summary>
    private static bool TryReadTaggedProperties(UnrealStream r, UnrealPackage pkg, out List<int> materialRefs)
    {
        materialRefs = new List<int>();
        long startPos = r.Position;
        
        try
        {
            while (true)
            {
                // Check if we might have hit the BoundingBox directly (no tagged properties)
                // by peeking at the first byte. If it doesn't look like a valid name index,
                // assume no tagged properties.
                if (r.Position >= r.Length - 4) break;

                int nameIdx = r.ReadCompactIndex();
                
                // Validate name index
                if (nameIdx < 0 || nameIdx >= pkg.Names.Count)
                {
                    // Invalid name index — probably not a tagged property
                    r.Position = startPos;
                    materialRefs.Clear();
                    return false;
                }

                string propName = pkg.Names[nameIdx].Name;
                
                if (string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
                    break;

                // Must have enough data for info byte + potential size
                if (r.Position + 1 > r.Length) { r.Position = startPos; materialRefs.Clear(); return false; }

                byte info = r.ReadByte();
                byte ptype = (byte)(info & 0x0F);
                int sizePack = info & 0x70;

                // Struct (type 10): skip struct name reference
                if (ptype == 10) // AT_Struct
                {
                    if (r.Position >= r.Length) { r.Position = startPos; materialRefs.Clear(); return false; }
                    r.ReadCompactIndex();
                }

                // Read size (UE1/UE2 packed size — same as UModel FPropertyTag)
                int size;
                try { size = DeserializePackedSize(r, sizePack); }
                catch { r.Position = startPos; materialRefs.Clear(); return false; }

                // BoolProperty: bit 0x80 is the bool VALUE, not an array index (UModel).
                // DataSize is usually 0; when non-zero, skip those payload bytes.
                if (ptype == 3) // BoolProperty
                {
                    long boolValEnd = r.Position + size;
                    if (boolValEnd > r.Length) { r.Position = startPos; materialRefs.Clear(); return false; }
                    r.Position = boolValEnd;
                    continue;
                }

                int propertyArrayIndex = 0;
                if ((info & 0x80) != 0)
                {
                    propertyArrayIndex = ReadUe1ArrayIndex(r);
                    if (propertyArrayIndex < 0 || propertyArrayIndex > 1024)
                    {
                        r.Position = startPos;
                        materialRefs.Clear();
                        return false;
                    }
                }

                long valPos = r.Position;
                if (valPos + size > r.Length) { r.Position = startPos; materialRefs.Clear(); return false; }

                switch (propName)
                {
                    case "Materials":
                        // TArray<FStaticMeshMaterial>: count + per-element tagged props
                        // ending in None (UModel PROP_ARRAY / FStaticMeshMaterial).
                        if ((info & 0x80) != 0)
                        {
                            // Materials[arrayIndex] = one struct element
                            if (TryReadOneFStaticMeshMaterial(r, pkg, valPos + size, out int oneRef))
                            {
                                while (materialRefs.Count <= propertyArrayIndex)
                                    materialRefs.Add(0);
                                materialRefs[propertyArrayIndex] = oneRef;
                            }
                            break;
                        }

                        if (TryReadFStaticMeshMaterialsArray(r, pkg, valPos, size, out var arrayRefs))
                            materialRefs.AddRange(arrayRefs);
                        break;
                }

                r.Position = valPos + size;
            }
            return true;
        }
        catch
        {
            r.Position = startPos;
            materialRefs.Clear();
            return false;
        }
    }

    private static StaticMeshData MakeEmpty(string meshName, List<int> materialRefs, UnrealPackage pkg)
    {
        var result = new StaticMeshData
        {
            Name = meshName,
            Bounds = new BoundingBox(),
        };
        result.Lods.Add(new StaticMeshLod
        {
            Positions = new List<Vector3>(),
            Normals = new List<Vector3>(),
            UV0 = new List<Vector2>(),
            Indices = new List<ushort>(),
            Sections = new List<MeshSection>(),
        });
        result.Materials = new List<string>();
        var seen = new HashSet<int>();
        foreach (int mr in materialRefs)
        {
            if (seen.Add(mr))
            {
                string resolved = pkg.ResolveObjectIndex(new ObjectIndex(mr));
                string? texPkg = TryGetImportRootPackage(pkg, mr);
                result.Materials.Add(FormatSlotMaterialRef(resolved, texPkg));
            }
        }
        return result;
    }

    /// <summary>
    /// Reads TArray&lt;FStaticMeshMaterial&gt; value: CompactIndex count, then
    /// <paramref name="count"/> nested tagged-property blocks (each ends with None).
    /// Matches UModel UnMesh2.h FStaticMeshMaterial (Material ObjectProperty + bools).
    /// </summary>
    private static bool TryReadFStaticMeshMaterialsArray(
        UnrealStream r,
        UnrealPackage pkg,
        long valueStart,
        int valueSize,
        out List<int> refs)
    {
        refs = new List<int>();
        long end = valueStart + valueSize;

        try
        {
            if (r.Position >= end)
                return false;

            int count = r.ReadCompactIndex();
            if (count < 0 || count > 256)
                return false;

            for (int i = 0; i < count; i++)
            {
                if (!TryReadOneFStaticMeshMaterial(r, pkg, end, out int matRef))
                    return false;
                refs.Add(matRef);
            }

            return refs.Count == count;
        }
        catch
        {
            refs.Clear();
            return false;
        }
    }

    /// <summary>
    /// One FStaticMeshMaterial: UE1/UE2 tagged properties until None.
    /// Collects ObjectProperty "Material"; skips EnableCollision / L2 dropped bools.
    /// </summary>
    private static bool TryReadOneFStaticMeshMaterial(
        UnrealStream r,
        UnrealPackage pkg,
        long absoluteEnd,
        out int materialRef)
    {
        materialRef = 0;

        try
        {
            while (r.Position < absoluteEnd)
            {
                int nameIdx = r.ReadCompactIndex();
                if (nameIdx < 0 || nameIdx >= pkg.Names.Count)
                    return false;

                string propName = pkg.Names[nameIdx].Name;
                if (string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (r.Position >= absoluteEnd)
                    return false;

                byte info = r.ReadByte();
                bool isArrayFlag = (info & 0x80) != 0;
                byte ptype = (byte)(info & 0x0F);
                int sizePack = info & 0x70;

                // StructProperty: struct type name
                if (ptype == 10)
                {
                    if (r.Position >= absoluteEnd)
                        return false;
                    r.ReadCompactIndex();
                }

                int dataSize = DeserializePackedSize(r, sizePack);
                if (dataSize < 0 || r.Position + dataSize > absoluteEnd)
                    return false;

                // BoolProperty: 0x80 is the value; no separate array index
                if (ptype == 3)
                {
                    r.Position += dataSize;
                    continue;
                }

                if (isArrayFlag)
                    ReadUe1ArrayIndex(r);

                long valPos = r.Position;
                if (valPos + dataSize > absoluteEnd)
                    return false;

                // ObjectProperty = 5 in UE1/UE2 (UELib PropertyType.ObjectProperty)
                if (string.Equals(propName, "Material", StringComparison.OrdinalIgnoreCase)
                    && ptype == 5)
                {
                    materialRef = r.ReadCompactIndex();
                }

                r.Position = valPos + dataSize;
            }

            // Hit absoluteEnd without None — accept if we stayed in bounds
            return true;
        }
        catch
        {
            materialRef = 0;
            return false;
        }
    }

    /// <summary>
    /// UE1/UE2 FPropertyTag array-index encoding (UModel UnObject.cpp).
    /// </summary>
    private static int ReadUe1ArrayIndex(UnrealStream r)
    {
        byte b = r.ReadByte();
        if (b < 128)
            return b;

        byte b2 = r.ReadByte();
        if ((b & 0x40) != 0)
        {
            byte b3 = r.ReadByte();
            byte b4 = r.ReadByte();
            return ((b << 24) | (b2 << 16) | (b3 << 8) | b4) & 0x3FFFFF;
        }

        return ((b << 8) | b2) & 0x3FFF;
    }

    private static int DeserializePackedSize(UnrealStream r, int sizePack) => sizePack switch
    {
        // UModel / UELib: case 0 => 1 (not 4)
        0x00 => 1,
        0x10 => 2,
        0x20 => 4,
        0x30 => 12,
        0x40 => 16,
        0x50 => r.ReadByte(),
        0x60 => r.ReadUInt16(),
        0x70 => r.ReadInt32(),
        _ => throw new InvalidDataException($"Bad sizePack: 0x{sizePack:X2}")
    };

    private static BoundingBox ReadFBox(UnrealStream r)
    {
        var min = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var max = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        r.ReadByte();
        return new BoundingBox { Min = min, Max = max };
    }

    /// <summary>
    /// Extracts the short name from a resolved object reference.
    /// "gl_cv_t.GL_C_Wall_03 (Export[2])" → "GL_C_Wall_03"
    /// </summary>
    private static string ExtractShortName(string resolved)
    {
        string shortName = resolved.Contains('.')
            ? resolved.Substring(resolved.LastIndexOf('.') + 1)
            : resolved;
        return StripObjectSuffix(shortName);
    }

    /// <summary>
    /// Package-qualify the slot material object name (not Diffuse). Prefer import-root
    /// package so glTF URI lookup can pick <c>Textures/speaking1F_t/…</c> over collisions.
    /// </summary>
    private static string FormatSlotMaterialRef(string resolvedObjectPath, string? importRootPackage = null)
    {
        string shortName = ExtractShortName(resolvedObjectPath);
        if (string.IsNullOrWhiteSpace(shortName))
            return resolvedObjectPath;

        if (!string.IsNullOrWhiteSpace(importRootPackage))
            return $"{importRootPackage}.{shortName}";

        string stripped = StripObjectSuffix(resolvedObjectPath.Trim());
        int dot = stripped.IndexOf('.');
        if (dot <= 0 || dot >= stripped.Length - 1)
            return shortName;

        string package = stripped[..dot].Trim();
        if (string.IsNullOrWhiteSpace(package))
            return shortName;

        return $"{package}.{shortName}";
    }

    /// <summary>
    /// Walk import OuterIndex to the root Package (e.g. arch05 → Wall → speaking1F_t).
    /// </summary>
    private static string? TryGetImportRootPackage(UnrealPackage pkg, int objectRef)
    {
        var idx = new ObjectIndex(objectRef);
        if (!idx.IsImport)
            return null;

        int i = idx.ImportIndex;
        for (int guard = 0; guard < 16 && i >= 0 && i < pkg.Imports.Count; guard++)
        {
            var imp = pkg.Imports[i];
            if (imp.OuterIndex.IsNull)
                return pkg.GetName(imp.ObjectNameIndex);
            if (!imp.OuterIndex.IsImport)
                return null;
            i = imp.OuterIndex.ImportIndex;
        }

        return null;
    }

    /// <summary>
    /// Strips " (Export[N])" or " (Import[N])" suffix from a name.
    /// </summary>
    private static string StripObjectSuffix(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;
        var match = System.Text.RegularExpressions.Regex.Match(
            name, @"^(.+?)\s*\((?:Ex|Im)port\[\d+\]\)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : name;
    }
}