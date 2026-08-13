using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using L2.Core.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.Animation;

/// <summary>
/// Reads USkeletalMesh and UMeshAnimation exports from UKX packages.
/// Uses a data-driven approach: scans for skeleton (bones with valid names),
/// then scans for L2 LineageWedges (52-byte self-contained vertices).
/// Based on UEViewer's UnMesh2.cpp.
/// </summary>
public sealed class UkxReader
{
    private readonly UnrealPackage _pkg;

    public UkxReader(UnrealPackage pkg) { _pkg = pkg; }

    public SkeletalMeshPackage Read(IReadOnlyDictionary<string, string>? shaderTextureMap = null)
        => ReadAll(shaderTextureMap);

    /// <summary>
    /// Reads every USkeletalMesh export plus the first UMeshAnimation (if any).
    /// </summary>
    public SkeletalMeshPackage ReadAll(IReadOnlyDictionary<string, string>? shaderTextureMap = null)
    {
        var result = new SkeletalMeshPackage
        {
            PackageName = Path.GetFileNameWithoutExtension(_pkg.FilePath ?? "unknown"),
        };

        var meshExports = new List<ExportTableEntry>();
        ExportTableEntry? animExport = null;

        for (int i = 0; i < _pkg.Exports.Count; i++)
        {
            var exp = _pkg.Exports[i];
            string cls = _pkg.ResolveObjectIndex(exp.ClassIndex);
            if (cls.Contains("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                meshExports.Add(exp);
            else if (cls.Contains("MeshAnimation", StringComparison.OrdinalIgnoreCase))
                animExport ??= exp;
        }

        int largestSize = -1;
        foreach (var me in meshExports)
        {
            try
            {
                var mesh = ReadSkeletalMesh(me, shaderTextureMap);
                result.Meshes.Add(mesh);
                int size = _pkg.ReadObjectData(me).Length;
                if (size > largestSize)
                {
                    largestSize = size;
                    result.Mesh = mesh;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Mesh read error ({_pkg.GetName(me.ObjectNameIndex)}): {ex.Message}");
            }
        }

        if (result.Meshes.Count == 0)
            result.Mesh = new SkeletalMeshData();

        if (animExport != null)
        {
            try { result.Animation = ReadMeshAnimation(animExport, result.Mesh.RefSkeleton); }
            catch (Exception ex) { Console.Error.WriteLine($"  Anim read error: {ex.Message}"); }
        }

        return result;
    }

    // ---- Sequential USkeletalMesh Reader (ported from UEViewer UnMesh2.cpp) ----
    //
    // Serialization order (Lineage2 Interlude):
    //   1. Property tags (name=value pairs until name="None")
    //   2. ULodMesh::Serialize  — Version, VertexCount, Verts, Textures, MeshScale, ...
    //   3. USkeletalMesh::Serialize — Points2, RefSkeleton, Animation, LODModels, ...
    //
    // Ref: UEViewer UnMesh2.cpp lines 68-206 (ULodMesh::Serialize) + 394-565 (USkeletalMesh::Serialize)

    public SkeletalMeshData ReadSkeletalMesh(ExportTableEntry export,
        IReadOnlyDictionary<string, string>? shaderTextureMap = null)
    {
        var data = _pkg.ReadObjectData(export);
        var mesh = new SkeletalMeshData { Name = _pkg.GetName(export.ObjectNameIndex) };

        using var ms = new MemoryStream(data);
        using var r = new UnrealStream(ms, _pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);

        // Step 1: Skip property tags
        if (!TrySkipPropertyTags(r)) return mesh;

        // Step 2: Skip UPrimitive::Serialize
        r.Position += 41;

        // Step 3: Skip ULodMesh fields, capturing Textures array
        int lodVersion = SkipULodMeshFieldsAndCaptureTextures(r, mesh, shaderTextureMap);
        if (lodVersion < 0) return mesh;

        // Step 4: Read Points2 (TArray<FVector>) and skip
        int points2Count = r.ReadCompactIndex();
        if (points2Count < 0 || points2Count > 100000) return mesh;
        r.Position += points2Count * 12;

        // Step 5: Read RefSkeleton (sequential — this works reliably)
        int boneCount = r.ReadCompactIndex();
        if (boneCount <= 0 || boneCount > 10000) return mesh;

        for (int i = 0; i < boneCount; i++)
        {
            var bone = new SkelBone();
            int nameIdx = r.ReadCompactIndex();
            bone.Name = nameIdx >= 0 && nameIdx < _pkg.Names.Count
                ? _pkg.Names[nameIdx].Name : $"Bone_{i}";
            r.ReadInt32(); // Flags
            float qx = r.ReadSingle(), qy = r.ReadSingle(), qz = r.ReadSingle(), qw = r.ReadSingle();
            bone.Orientation = SafeQuat(new Quaternion(qx, qy, qz, qw));
            float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
            bone.Position = SafeVec(new Vector3(px, py, pz));
            r.ReadSingle(); // Length
            r.Position += 12; // Size
            bone.NumChildren = r.ReadInt32();
            bone.ParentIndex = r.ReadInt32();
            mesh.RefSkeleton.Add(bone);
        }

        // Step 6: FStaticLODModel[] (UModel UnMesh2.h) — sequential, not end-of-blob scan.
        // AttachCoords is FCoords = 4×FVector = 48 bytes (was wrongly 36 → desync → missed wedges).
        long afterSkel = r.Position;
        _lodParseBoneCount = mesh.RefSkeleton.Count;
        if (!TryReadLodModelsGeometry(r, mesh, export.SerialOffset))
        {
            // Fallback: legacy UseNewWedges binary scan (single-LOD / truncated exports)
            long wedgeStart = FindLineageWedges(data, afterSkel);
            if (wedgeStart >= 0)
                ReadLineageWedges(data, wedgeStart, mesh);
        }

        return mesh;
    }

    private bool TrySkipPropertyTags(UnrealStream r)
    {
        long startPos = r.Position;
        try
        {
            while (r.Position < r.Length - 4)
            {
                int nameIdx = r.ReadCompactIndex();
                if (nameIdx < 0 || nameIdx >= _pkg.Names.Count)
                {
                    // Not a valid name index — probably not tagged properties
                    r.Position = startPos;
                    return false;
                }

                string propName = _pkg.Names[nameIdx].Name;
                if (string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
                    return true;  // End of property tags

                if (r.Position + 1 > r.Length) { r.Position = startPos; return false; }
                byte info = r.ReadByte();
                byte ptype = (byte)(info & 0x0F);
                int sizePack = info & 0x70;

                // StructProperty: skip struct name
                if (ptype == 10) // AT_Struct
                {
                    if (r.Position >= r.Length) { r.Position = startPos; return false; }
                    r.ReadCompactIndex();
                }

                int size;
                try { size = DeserializePackedSize(r, sizePack); }
                catch { r.Position = startPos; return false; }

                // BoolProperty: skip value bytes
                if (ptype == 3) // AT_Bool
                {
                    if (r.Position + size > r.Length) { r.Position = startPos; return false; }
                    r.Position += size;
                    continue;
                }

                // Array index
                if ((info & 0x80) != 0)
                {
                    int arrIdx = r.ReadCompactIndex();
                    if (arrIdx < 0 || arrIdx > 1024) { r.Position = startPos; return false; }
                }

                // Skip property value
                if (r.Position + size > r.Length) { r.Position = startPos; return false; }
                r.Position += size;
            }
        }
        catch { r.Position = startPos; return false; }
        r.Position = startPos;
        return false;
    }

    private bool TrySkipULodMeshFields(UnrealStream r)
    {
        return SkipULodMeshFieldsAndCaptureTextures(r, null, null) >= 0;
    }

    /// <summary>
    /// Skips ULodMesh fields and captures texture URIs from the Textures array.
    /// Returns the LodMesh Version value, or -1 on failure.
    /// </summary>
    private int SkipULodMeshFieldsAndCaptureTextures(UnrealStream r, SkeletalMeshData? mesh,
        IReadOnlyDictionary<string, string>? shaderTextureMap)
    {
        long startPos = r.Position;
        try
        {
            int version = r.ReadInt32();
            r.ReadInt32(); // VertexCount

            if (!TrySkipArray(r, 4)) { r.Position = startPos; return -1; }
            if (version <= 1)
                if (!TrySkipArray(r, 38)) { r.Position = startPos; return -1; }

            // ── Textures: TArray<UMaterial*> ── Capture and resolve
            int texCount = ReadSafeCI(r);
            if (texCount < 0 || texCount > 10000) { r.Position = startPos; return -1; }
            for (int i = 0; i < texCount; i++)
            {
                int matRef = r.ReadCompactIndex(); // ObjectIndex into import/export table
                if (mesh != null && shaderTextureMap != null)
                {
                    string? resolved = ResolveMaterialToUri(matRef, shaderTextureMap);
                    if (resolved != null) mesh.TextureUris.Add(resolved);
                }
            }

            r.Position += 36; // MeshScale + MeshOrigin + RotOrigin
            if (version <= 1)
                if (!TrySkipArrayU16(r)) { r.Position = startPos; return -1; }

            if (!TrySkipArrayU16(r)) { r.Position = startPos; return -1; }
            if (!TrySkipArray(r, 8)) { r.Position = startPos; return -1; }
            if (!TrySkipArrayU16(r)) { r.Position = startPos; return -1; }
            if (!TrySkipArray(r, 10)) { r.Position = startPos; return -1; }
            if (!TrySkipArray(r, 8)) { r.Position = startPos; return -1; }

            r.Position += 24;
            if (version >= 3)
            {
                r.ReadInt32(); r.ReadCompactIndex();
                r.Position += 12 + 12 + 12 + 4 + 4 + 4 + 4;
            }
            if (version >= 4) r.Position += 4;
            if (version >= 5)
            {
                r.Position += 4;
                if (version >= 6) r.Position += 1;
            }

            return version;
        }
        catch { r.Position = startPos; return -1; }
    }

    /// <summary>
    /// Resolves a UMaterial* object index to a PNG texture URI using the shader→diffuse map.
    /// </summary>
    private string? ResolveMaterialToUri(int matRef, IReadOnlyDictionary<string, string> shaderTextureMap)
    {
        string resolved = _pkg.ResolveObjectIndex(new ObjectIndex(matRef));
        if (string.IsNullOrEmpty(resolved)) return null;

        // Extract the export/short name: "package.ShaderName (Export[42])" → "ShaderName"
        string shortName = resolved;
        int dotIdx = resolved.LastIndexOf('.');
        if (dotIdx >= 0) shortName = resolved.Substring(dotIdx + 1);
        int parenIdx = shortName.LastIndexOf(" (");
        if (parenIdx >= 0) shortName = shortName.Substring(0, parenIdx);

        // Look up in shaderTextureMap
        if (shaderTextureMap.TryGetValue(shortName, out string? uri))
            return uri;

        return null;
    }

    private int ReadSafeCI(UnrealStream r)
    {
        try { return r.ReadCompactIndex(); }
        catch { return -1; }
    }

    private bool TrySkipArray(UnrealStream r, int elementSize)
    {
        int count = ReadSafeCI(r);
        if (count < 0 || count > 100000) return false;
        if (count > 0) r.Position += count * elementSize;
        return r.Position <= r.Length + 16; // tolerance for end-of-stream
    }

    private bool TrySkipArrayU16(UnrealStream r)
    {
        int count = ReadSafeCI(r);
        if (count < 0 || count > 100000) return false;
        if (count > 0) r.Position += count * 2;
        return r.Position <= r.Length + 16;
    }

    private static int DeserializePackedSize(UnrealStream r, int sizePack) => sizePack switch
    {
        0x00 => 4,  // UE2 bool (UBOOL) is 4 bytes
        0x10 => 2, 0x20 => 4, 0x30 => 12, 0x40 => 16,
        0x50 => r.ReadByte(),
        0x60 => r.ReadUInt16(),
        0x70 => r.ReadInt32(),
        _ => throw new InvalidDataException($"Bad sizePack: 0x{sizePack:X2}")
    };

    private void SkipPostSkeletonFields(UnrealStream r)
    {
        // Read/skip Animation (object reference = compact index)
        r.ReadCompactIndex();
        // SkeletalDepth (int32)
        r.ReadInt32();

        // WeightIndices: TArray<VWeightIndex> — each has TArray<uint16> + int32
        int wiCount = r.ReadCompactIndex();
        for (int i = 0; i < wiCount; i++)
        {
            int biCount = r.ReadCompactIndex();
            r.Position += biCount * 2; // uint16[]
            r.ReadInt32(); // StartBoneInf
        }

        // BoneInfluences: TArray<VBoneInfluence> — each has uint16 + uint16 = 4 bytes
        int biCount2 = r.ReadCompactIndex();
        r.Position += biCount2 * 4;

        // AttachAliases: TArray<FName> — FName is compact index
        int aaCount = r.ReadCompactIndex();
        for (int i = 0; i < aaCount; i++) r.ReadCompactIndex();

        // AttachBoneNames: TArray<FName>
        int abCount = r.ReadCompactIndex();
        for (int i = 0; i < abCount; i++) r.ReadCompactIndex();

        // AttachCoords: TArray<FCoords> — Origin+XAxis+YAxis+ZAxis = 4×FVector = 48 bytes
        // (UEViewer UnCore.h FCoords; previously mis-sized as 36 → LODModels desync)
        int acCount = r.ReadCompactIndex();
        if (acCount < 0 || acCount > 10000) throw new InvalidDataException("bad AttachCoords");
        r.Position += acCount * 48L;

        // Now we are at LODModels TArray
    }

    /// <summary>
    /// Port of UModel FStaticLODModel&lt;&lt; + RestoreLineageMesh geometry sources:
    /// LineageWedges (soft) and/or VertexStream (rigid), indexed by Soft/RigidIndices.
    /// </summary>
    private bool TryReadLodModelsGeometry(UnrealStream r, SkeletalMeshData mesh, int serialOffset)
    {
        long start = r.Position;
        try
        {
            SkipPostSkeletonFields(r);
            int lodCount = r.ReadCompactIndex();
            if (lodCount <= 0 || lodCount > 32) { r.Position = start; return false; }

            // UModel / game use LOD0. Do not pick max-vert LOD — later LODs can
            // mis-align and produce inflated garbage that skins as "scattered polys".
            SkelLodModel? lod0 = null;
            for (int li = 0; li < lodCount; li++)
            {
                if (!TryReadOneStaticLodModel(r, serialOffset, out SkelLodModel? lod) || lod == null)
                {
                    if (lod0 != null && lod0.Vertices.Count >= 3 && lod0.Indices.Count >= 3)
                        break;
                    r.Position = start;
                    return false;
                }
                if (li == 0)
                    lod0 = lod;
            }

            if (lod0 == null || lod0.Vertices.Count < 3 || lod0.Indices.Count < 3)
                return false;

            mesh.LODModels.Add(lod0);
            return true;
        }
        catch
        {
            r.Position = start;
            return false;
        }
    }

    /// <summary>
    /// Reads one FStaticLODModel and returns geometry if present (may be empty LOD).
    /// Returns false only on hard parse failure (stream unreliable).
    /// </summary>
    private bool TryReadOneStaticLodModel(UnrealStream r, int serialOffset, out SkelLodModel? lod)
    {
        lod = null;
        // SkinningData: TArray<uint32>
        int skinDataCount = ReadSafeCI(r);
        if (skinDataCount < 0 || skinDataCount > 5_000_000) return false;
        r.Position += skinDataCount * 4L;

        // SkinPoints: TArray<FSkinPoint> = FVector + FMeshNorm = 16 bytes
        int skinPts = ReadSafeCI(r);
        if (skinPts < 0 || skinPts > 500_000) return false;
        r.Position += skinPts * 16L;

        r.ReadInt32(); // NumSoftWedges

        var softSections = new List<(int MatIndex, int FirstFace, int NumFaces, List<int> BoneMap)>();
        var rigidSections = new List<(int MatIndex, int BoneIndex, int FirstFace, int NumFaces)>();
        uint lic = _pkg.Summary.LicenseeVersion;
        bool lineageBoneMaps = lic >= 0x1C; // UModel FSkelMeshSection: LineageBoneMap only if ArLicenseeVer>=0x1C

        int softSecCount = ReadSafeCI(r);
        if (softSecCount < 0 || softSecCount > 1024) return false;
        for (int i = 0; i < softSecCount; i++)
        {
            ushort mat = r.ReadUInt16();
            r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16();
            r.ReadUInt16();
            r.ReadUInt16();
            ushort firstFace = r.ReadUInt16();
            ushort numFaces = r.ReadUInt16();
            var boneMap = new List<int>();
            if (lineageBoneMaps)
            {
                int bmCount = ReadSafeCI(r);
                if (bmCount < 0 || bmCount > 10_000) return false;
                for (int b = 0; b < bmCount; b++) boneMap.Add(r.ReadInt32());
            }
            softSections.Add((mat, firstFace, numFaces, boneMap));
        }

        int rigidSecCount = ReadSafeCI(r);
        if (rigidSecCount < 0 || rigidSecCount > 1024) return false;
        for (int i = 0; i < rigidSecCount; i++)
        {
            ushort mat = r.ReadUInt16();
            r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16(); r.ReadUInt16();
            ushort bone = r.ReadUInt16();
            r.ReadUInt16();
            ushort firstFace = r.ReadUInt16();
            ushort numFaces = r.ReadUInt16();
            if (lineageBoneMaps)
            {
                int bmCount = ReadSafeCI(r);
                if (bmCount < 0 || bmCount > 10_000) return false;
                r.Position += bmCount * 4L;
            }
            rigidSections.Add((mat, bone, firstFace, numFaces));
        }

        int softIdxCount = ReadSafeCI(r);
        if (softIdxCount < 0 || softIdxCount > 5_000_000) return false;
        var softIndices = new List<ushort>(softIdxCount);
        for (int i = 0; i < softIdxCount; i++) softIndices.Add(r.ReadUInt16());
        r.ReadInt32();

        int rigidIdxCount = ReadSafeCI(r);
        if (rigidIdxCount < 0 || rigidIdxCount > 5_000_000) return false;
        var rigidIndices = new List<ushort>(rigidIdxCount);
        for (int i = 0; i < rigidIdxCount; i++) rigidIndices.Add(r.ReadUInt16());
        r.ReadInt32();

        r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
        int vsCount = ReadSafeCI(r);
        if (vsCount < 0 || vsCount > 500_000) return false;
        var vsVerts = new List<(Vector3 Pos, Vector3 Norm, Vector2 UV)>(vsCount);
        for (int i = 0; i < vsCount; i++)
        {
            float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
            float nx = r.ReadSingle(), ny = r.ReadSingle(), nz = r.ReadSingle();
            float u = r.ReadSingle(), v = r.ReadSingle();
            vsVerts.Add((new Vector3(px, py, pz), new Vector3(nx, ny, nz), new Vector2(u, v)));
        }

        // TLazyArray geometry (classic UE2 path when UseNewWedges==0). Must READ, not seek —
        // UModel SerializeLazyArray ignores SkipPos and loads the TArray.
        if (!TryReadLazyVertInfluences(r, out var vertInfluences)) return false;
        if (!TryReadLazyWedges(r, out var meshWedges)) return false;
        if (!TryReadLazyFaces(r, out var meshFaces)) return false;
        if (!TryReadLazyPoints(r, out var meshPoints)) return false;

        // LODDistanceFactor, LODHysteresis, NumSharedVerts, LODMaxInfluences, f114, f118 = 6×4
        r.Position += 24;

        // lic already read above for LineageBoneMap gating
        var lineageVerts = new List<SkelVertex>();
        // Local (pre-remap) bone bytes kept until SoftSection LineageBoneMap is known per wedge.
        var localBones = new List<(byte b0, byte b1, byte b2, byte b3)>();
        if (lic >= 0x1C)
        {
            r.ReadInt32(); // UseNewWedges (UModel always reads; restore gated on classic Wedges empty)
            int lwCount = ReadSafeCI(r);
            if (lwCount < 0 || lwCount > 500_000) return false;
            for (int w = 0; w < lwCount; w++)
            {
                float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
                float nx = r.ReadSingle(), ny = r.ReadSingle(), nz = r.ReadSingle();
                float u = r.ReadSingle(), v = r.ReadSingle();
                byte b0 = r.ReadByte(), b1 = r.ReadByte(), b2 = r.ReadByte(), b3 = r.ReadByte();
                float w0 = r.ReadSingle(), w1 = r.ReadSingle(), w2 = r.ReadSingle(), w3 = r.ReadSingle();
                lineageVerts.Add(new SkelVertex
                {
                    Position = ClampPos(new Vector3(px, py, pz)),
                    Normal = ClampDir(new Vector3(nx / 512f, ny / 512f, nz / 512f)),
                    UV = new Vector2(u, v),
                    Weights = new[] { w0, w1, w2, w3 },
                    BoneIndices = new[] { -1, -1, -1, -1 },
                });
                localBones.Add((b0, b1, b2, b3));
            }
        }

        // UModel RestoreLineageMesh: if classic Wedges empty, convert LineageWedges
        // (does NOT require UseNewWedges!=0 — x_mas_tree_m00 has UseNewWedges=0 + filled LW).
        bool lineageOk = meshWedges.Count == 0 && lineageVerts.Count >= 3 && IsSaneBindPose(lineageVerts);

        if (lineageOk)
        {
            // Port of UModel FStaticLODModel::RestoreLineageMesh: faces from SoftSections
            // face ranges (not the entire SoftIndices buffer), and per-wedge LineageBoneMap.
            int maxBone = Math.Max(0, meshBoneCountSafe());
            var wedgeBoneMap = new List<int>?[lineageVerts.Count];
            lod = new SkelLodModel { Vertices = lineageVerts };

            if (softSections.Count > 0 && softIndices.Count >= 3)
            {
                foreach (var sec in softSections)
                {
                    int firstIndex = lod.Indices.Count;
                    int facesAdded = 0;
                    for (int f = 0; f < sec.NumFaces; f++)
                    {
                        int baseOff = (sec.FirstFace + f) * 3;
                        if (baseOff + 2 >= softIndices.Count) break;
                        ushort i0 = softIndices[baseOff], i1 = softIndices[baseOff + 1], i2 = softIndices[baseOff + 2];
                        if (i0 >= lineageVerts.Count || i1 >= lineageVerts.Count || i2 >= lineageVerts.Count)
                            continue;
                        lod.Indices.Add(i0); lod.Indices.Add(i1); lod.Indices.Add(i2);
                        wedgeBoneMap[i0] = sec.BoneMap;
                        wedgeBoneMap[i1] = sec.BoneMap;
                        wedgeBoneMap[i2] = sec.BoneMap;
                        facesAdded++;
                    }
                    if (facesAdded > 0)
                    {
                        lod.Sections.Add(new SkelSection
                        {
                            MaterialIndex = sec.MatIndex,
                            FirstIndex = firstIndex,
                            NumFaces = facesAdded,
                            MaxInfluences = 4,
                            BoneMap = sec.BoneMap,
                        });
                    }
                }
            }

            if (lod.Indices.Count < 3)
            {
                // Fallback: consume SoftIndices wholesale (older packages / parse gaps)
                lod.Indices.Clear();
                lod.Sections.Clear();
                foreach (ushort idx in softIndices)
                    if (idx < lineageVerts.Count) lod.Indices.Add(idx);
                TrimIndicesToTriangles(lod);
                if (lod.Indices.Count >= 3)
                {
                    lod.Sections.Add(new SkelSection
                    {
                        MaterialIndex = softSections.Count > 0 ? softSections[0].MatIndex : 0,
                        FirstIndex = 0,
                        NumFaces = lod.Indices.Count / 3,
                        MaxInfluences = 4,
                        BoneMap = softSections.Count > 0 ? softSections[0].BoneMap : new List<int>(),
                    });
                    List<int>? fallbackMap = softSections.Count > 0 ? softSections[0].BoneMap : null;
                    for (int i = 0; i < lineageVerts.Count; i++)
                        if (wedgeBoneMap[i] == null) wedgeBoneMap[i] = fallbackMap;
                }
            }

            for (int i = 0; i < lineageVerts.Count; i++)
            {
                var (b0, b1, b2, b3) = localBones[i];
                lineageVerts[i].BoneIndices = RemapBones(b0, b1, b2, b3, wedgeBoneMap[i], maxBone);
            }

            if (lod.Indices.Count < 3)
            {
                // Do not invent sequential indices on a bad LineageWedge stream — try VertexStream.
                lod = null;
            }
            else
            {
                return true;
            }
        }

        // Classic UE2 path: Points + Wedges + VertInfluences + Faces/SoftIndices (UseNewWedges==0)
        if (meshWedges.Count >= 3 && meshPoints.Count >= 1)
        {
            lod = BuildLodFromClassicWedges(
                meshPoints, meshWedges, vertInfluences,
                softSections, rigidSections, meshFaces, softIndices, rigidIndices);
            if (lod.Vertices.Count >= 3 && lod.Indices.Count >= 3)
                return true;
            lod = null;
        }

        if (vsVerts.Count >= 3)
        {
            int maxBone = Math.Max(0, meshBoneCountSafe());
            lod = new SkelLodModel();
            foreach (var (pos, nrm, uv) in vsVerts)
            {
                lod.Vertices.Add(new SkelVertex
                {
                    Position = ClampPos(pos),
                    Normal = ClampDir(nrm),
                    UV = uv,
                    Weights = new[] { 1f, 0f, 0f, 0f },
                    BoneIndices = new[] { 0, -1, -1, -1 },
                });
            }

            if (rigidSections.Count > 0 && rigidIndices.Count >= 3)
            {
                foreach (var sec in rigidSections)
                {
                    int bone = Math.Clamp(sec.BoneIndex, 0, maxBone);
                    int firstIndex = lod.Indices.Count;
                    int facesAdded = 0;
                    for (int f = 0; f < sec.NumFaces; f++)
                    {
                        int baseOff = (sec.FirstFace + f) * 3;
                        if (baseOff + 2 >= rigidIndices.Count) break;
                        ushort i0 = rigidIndices[baseOff], i1 = rigidIndices[baseOff + 1], i2 = rigidIndices[baseOff + 2];
                        if (i0 >= lod.Vertices.Count || i1 >= lod.Vertices.Count || i2 >= lod.Vertices.Count)
                            continue;
                        lod.Indices.Add(i0); lod.Indices.Add(i1); lod.Indices.Add(i2);
                        lod.Vertices[i0].BoneIndices = new[] { bone, -1, -1, -1 };
                        lod.Vertices[i1].BoneIndices = new[] { bone, -1, -1, -1 };
                        lod.Vertices[i2].BoneIndices = new[] { bone, -1, -1, -1 };
                        facesAdded++;
                    }
                    if (facesAdded > 0)
                    {
                        lod.Sections.Add(new SkelSection
                        {
                            MaterialIndex = sec.MatIndex,
                            FirstIndex = firstIndex,
                            NumFaces = facesAdded,
                            MaxInfluences = 1,
                        });
                    }
                }
            }

            if (lod.Indices.Count < 3)
            {
                int bone = rigidSections.Count > 0 ? Math.Clamp(rigidSections[0].BoneIndex, 0, maxBone) : 0;
                foreach (var v in lod.Vertices)
                    v.BoneIndices = new[] { bone, -1, -1, -1 };
                foreach (ushort idx in rigidIndices)
                    if (idx < lod.Vertices.Count) lod.Indices.Add(idx);
                if (lod.Indices.Count < 3)
                {
                    foreach (ushort idx in softIndices)
                        if (idx < lod.Vertices.Count) lod.Indices.Add(idx);
                }
                TrimIndicesToTriangles(lod);
                lod.Sections.Add(new SkelSection
                {
                    MaterialIndex = rigidSections.Count > 0 ? rigidSections[0].MatIndex : 0,
                    FirstIndex = 0,
                    NumFaces = lod.Indices.Count / 3,
                    MaxInfluences = 1,
                });
            }
            return true;
        }

        // Empty LOD (valid parse, no geom)
        lod = new SkelLodModel();
        return true;
    }

    private int _lodParseBoneCount;

    private int meshBoneCountSafe() => _lodParseBoneCount;

    private static void TrimIndicesToTriangles(SkelLodModel lod)
    {
        int trim = lod.Indices.Count % 3;
        if (trim > 0) lod.Indices.RemoveRange(lod.Indices.Count - trim, trim);
        if (lod.Indices.Count > 65535 * 3)
            lod.Indices.RemoveRange(65535 * 3, lod.Indices.Count - 65535 * 3);
    }

    private bool TryReadLazyHeader(UnrealStream r, out int count)
    {
        count = 0;
        if (_pkg.Summary.Version > 61)
            r.ReadInt32(); // SkipPos ignored
        count = ReadSafeCI(r);
        return count >= 0 && count <= 5_000_000;
    }

    private bool TryReadLazyVertInfluences(UnrealStream r, out List<(float Weight, ushort Point, ushort Bone)> list)
    {
        list = new List<(float, ushort, ushort)>();
        if (!TryReadLazyHeader(r, out int count)) return false;
        if (r.Position + count * 8L > r.Length) return false;
        for (int i = 0; i < count; i++)
            list.Add((r.ReadSingle(), r.ReadUInt16(), r.ReadUInt16()));
        return true;
    }

    private bool TryReadLazyWedges(UnrealStream r, out List<(ushort iVertex, Vector2 UV)> list)
    {
        list = new List<(ushort, Vector2)>();
        if (!TryReadLazyHeader(r, out int count)) return false;
        // FMeshWedge << : uint16 + 2×float (10 bytes, not RAW)
        if (r.Position + count * 10L > r.Length) return false;
        for (int i = 0; i < count; i++)
        {
            ushort iv = r.ReadUInt16();
            float u = r.ReadSingle(), v = r.ReadSingle();
            list.Add((iv, new Vector2(u, v)));
        }
        return true;
    }

    private bool TryReadLazyFaces(UnrealStream r, out List<(ushort w0, ushort w1, ushort w2, ushort mat)> list)
    {
        list = new List<(ushort, ushort, ushort, ushort)>();
        if (!TryReadLazyHeader(r, out int count)) return false;
        if (r.Position + count * 8L > r.Length) return false;
        for (int i = 0; i < count; i++)
            list.Add((r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16()));
        return true;
    }

    private bool TryReadLazyPoints(UnrealStream r, out List<Vector3> list)
    {
        list = new List<Vector3>();
        if (!TryReadLazyHeader(r, out int count)) return false;
        if (r.Position + count * 12L > r.Length) return false;
        for (int i = 0; i < count; i++)
            list.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        return true;
    }

    /// <summary>Port of UModel ConvertWedges + SoftSection face assembly for UseNewWedges==0.</summary>
    private SkelLodModel BuildLodFromClassicWedges(
        List<Vector3> points,
        List<(ushort iVertex, Vector2 UV)> wedges,
        List<(float Weight, ushort Point, ushort Bone)> influences,
        List<(int MatIndex, int FirstFace, int NumFaces, List<int> BoneMap)> softSections,
        List<(int MatIndex, int BoneIndex, int FirstFace, int NumFaces)> rigidSections,
        List<(ushort w0, ushort w1, ushort w2, ushort mat)> faces,
        List<ushort> softIndices,
        List<ushort> rigidIndices)
    {
        const int maxInf = 4;
        int maxBone = Math.Max(0, meshBoneCountSafe());
        var perPoint = new List<(int Bone, float Weight)>[points.Count];
        for (int i = 0; i < points.Count; i++)
            perPoint[i] = new List<(int, float)>(4);

        foreach (var inf in influences)
        {
            if (inf.Point >= points.Count) continue;
            perPoint[inf.Point].Add((Math.Clamp((int)inf.Bone, 0, maxBone), inf.Weight));
        }

        var lod = new SkelLodModel();
        foreach (var (iVertex, uv) in wedges)
        {
            int pi = Math.Clamp((int)iVertex, 0, Math.Max(0, points.Count - 1));
            var bones = new int[] { 0, -1, -1, -1 };
            var weights = new float[] { 1f, 0, 0, 0 };
            var list = perPoint[pi];
            if (list.Count > 0)
            {
                // keep top weights
                list.Sort((a, b) => b.Weight.CompareTo(a.Weight));
                float sum = 0;
                int n = Math.Min(maxInf, list.Count);
                for (int k = 0; k < n; k++) sum += list[k].Weight;
                if (sum < 1e-6f) sum = 1f;
                for (int k = 0; k < n; k++)
                {
                    bones[k] = list[k].Bone;
                    weights[k] = list[k].Weight / sum;
                }
                for (int k = n; k < maxInf; k++) { bones[k] = -1; weights[k] = 0; }
            }
            lod.Vertices.Add(new SkelVertex
            {
                Position = ClampPos(points[pi]),
                Normal = Vector3.UnitY,
                UV = uv,
                BoneIndices = bones,
                Weights = weights,
            });
        }

        void AddTri(ushort a, ushort b, ushort c, ref int facesAdded)
        {
            if (a >= lod.Vertices.Count || b >= lod.Vertices.Count || c >= lod.Vertices.Count) return;
            lod.Indices.Add(a); lod.Indices.Add(b); lod.Indices.Add(c);
            facesAdded++;
        }

        // UModel BuildIndicesForLod:
        //   soft  → Faces[FirstFace + i].iWedge
        //   rigid → RigidIndices[FirstFace*3 ..]
        // Do NOT dump the entire Faces lazy array when SoftSections is empty — Faces often
        // has leftover tris beyond RigidSection.NumFaces (coin_m00: Faces=53 vs rigid=47).
        if (faces.Count > 0 && softSections.Count > 0)
        {
            foreach (var sec in softSections)
            {
                int firstIndex = lod.Indices.Count;
                int facesAdded = 0;
                for (int f = 0; f < sec.NumFaces; f++)
                {
                    int fi = sec.FirstFace + f;
                    if (fi < 0 || fi >= faces.Count) break;
                    var face = faces[fi];
                    AddTri(face.w0, face.w1, face.w2, ref facesAdded);
                }
                if (facesAdded > 0)
                {
                    lod.Sections.Add(new SkelSection
                    {
                        MaterialIndex = sec.MatIndex,
                        FirstIndex = firstIndex,
                        NumFaces = facesAdded,
                        MaxInfluences = 4,
                        BoneMap = sec.BoneMap,
                    });
                }
            }
        }

        if (rigidSections.Count > 0 && rigidIndices.Count >= 3)
        {
            foreach (var sec in rigidSections)
            {
                int bone = Math.Clamp(sec.BoneIndex, 0, maxBone);
                int firstIndex = lod.Indices.Count;
                int facesAdded = 0;
                for (int f = 0; f < sec.NumFaces; f++)
                {
                    int baseOff = (sec.FirstFace + f) * 3;
                    if (baseOff + 2 >= rigidIndices.Count) break;
                    ushort i0 = rigidIndices[baseOff], i1 = rigidIndices[baseOff + 1], i2 = rigidIndices[baseOff + 2];
                    if (i0 >= lod.Vertices.Count || i1 >= lod.Vertices.Count || i2 >= lod.Vertices.Count)
                        continue;
                    lod.Indices.Add(i0); lod.Indices.Add(i1); lod.Indices.Add(i2);
                    lod.Vertices[i0].BoneIndices = new[] { bone, -1, -1, -1 };
                    lod.Vertices[i1].BoneIndices = new[] { bone, -1, -1, -1 };
                    lod.Vertices[i2].BoneIndices = new[] { bone, -1, -1, -1 };
                    lod.Vertices[i0].Weights = new[] { 1f, 0f, 0f, 0f };
                    lod.Vertices[i1].Weights = new[] { 1f, 0f, 0f, 0f };
                    lod.Vertices[i2].Weights = new[] { 1f, 0f, 0f, 0f };
                    facesAdded++;
                }
                if (facesAdded > 0)
                {
                    lod.Sections.Add(new SkelSection
                    {
                        MaterialIndex = sec.MatIndex,
                        FirstIndex = firstIndex,
                        NumFaces = facesAdded,
                        MaxInfluences = 1,
                    });
                }
            }
        }

        if (lod.Indices.Count < 3 && softIndices.Count >= 3 && softSections.Count > 0)
        {
            lod.Indices.Clear();
            lod.Sections.Clear();
            foreach (var sec in softSections)
            {
                int firstIndex = lod.Indices.Count;
                int facesAdded = 0;
                for (int f = 0; f < sec.NumFaces; f++)
                {
                    int baseOff = (sec.FirstFace + f) * 3;
                    if (baseOff + 2 >= softIndices.Count) break;
                    AddTri(softIndices[baseOff], softIndices[baseOff + 1], softIndices[baseOff + 2], ref facesAdded);
                }
                if (facesAdded > 0)
                {
                    lod.Sections.Add(new SkelSection
                    {
                        MaterialIndex = sec.MatIndex,
                        FirstIndex = firstIndex,
                        NumFaces = facesAdded,
                        MaxInfluences = 4,
                        BoneMap = sec.BoneMap,
                    });
                }
            }
        }

        if (lod.Indices.Count < 3 && faces.Count > 0)
        {
            lod.Indices.Clear();
            lod.Sections.Clear();
            int firstIndex = 0;
            int facesAdded = 0;
            foreach (var face in faces)
                AddTri(face.w0, face.w1, face.w2, ref facesAdded);
            if (facesAdded > 0)
            {
                lod.Sections.Add(new SkelSection
                {
                    MaterialIndex = 0,
                    FirstIndex = firstIndex,
                    NumFaces = facesAdded,
                    MaxInfluences = 4,
                });
            }
        }

        // SoftIndices wholesale last resort
        if (lod.Indices.Count < 3 && softIndices.Count >= 3)
        {
            lod.Indices.Clear();
            foreach (ushort idx in softIndices)
                if (idx < lod.Vertices.Count) lod.Indices.Add(idx);
            TrimIndicesToTriangles(lod);
            if (lod.Indices.Count >= 3)
            {
                lod.Sections.Add(new SkelSection
                {
                    MaterialIndex = softSections.Count > 0 ? softSections[0].MatIndex : 0,
                    FirstIndex = 0,
                    NumFaces = lod.Indices.Count / 3,
                    MaxInfluences = 4,
                });
            }
        }

        return lod;
    }

    /// <summary>
    /// UE2 TLazyArray load path matching UModel <c>SerializeLazyArray</c>:
    /// read SkipPos (ignored), then TArray count + payload. Do not seek to SkipPos —
    /// absolute package offsets break when the stream is object-local.
    /// </summary>
    private bool TrySkipLazyArray(UnrealStream r, int serialOffset, int elementSize)
    {
        _ = serialOffset;
        uint arVer = _pkg.Summary.Version;
        if (arVer > 61)
            r.ReadInt32(); // SkipPos (ignored on load)
        int count = ReadSafeCI(r);
        if (count < 0 || count > 5_000_000) return false;
        long need = count * (long)elementSize;
        if (r.Position + need > r.Length) return false;
        r.Position += need;
        return true;
    }

    private static bool IsSaneBindPose(List<SkelVertex> verts)
    {
        if (verts.Count < 3) return false;
        int bad = 0;
        foreach (var v in verts)
        {
            float x = v.Position.X, y = v.Position.Y, z = v.Position.Z;
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z)
                || float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z)
                || Math.Abs(x) > 1e5f || Math.Abs(y) > 1e5f || Math.Abs(z) > 1e5f)
                bad++;
        }
        return bad * 10 < verts.Count; // allow <10% outliers
    }

    private void ReadStaticLODModel(UnrealStream r, SkeletalMeshData mesh)
    {
        _lodParseBoneCount = mesh.RefSkeleton.Count;
        if (TryReadOneStaticLodModel(r, serialOffset: 0, out SkelLodModel? lod) && lod != null
            && lod.Vertices.Count >= 3)
            mesh.LODModels.Add(lod);
    }

    private void ReadSkelMeshSection(UnrealStream r, int boneCount)
    {
        r.Position += 18; // skip MaterialIndex through NumFaces (9 uint16)
        int bmCount = r.ReadCompactIndex();
        r.Position += bmCount * 4;
    }

    private void SkipTLazyArray(UnrealStream r)
    {
        // Legacy incorrect helper — prefer TrySkipLazyArray
        int count = r.ReadCompactIndex();
        if (count > 0)
        {
            int size = r.ReadInt32();
            r.Position += count * (long)size;
        }
    }

    private void ReadLineageWedgesStream(UnrealStream r, int count, SkeletalMeshData mesh)
    {
        if (count <= 0 || count > 100000) return;
        count = Math.Min(count, 65535);

        var lod = new SkelLodModel();
        int maxBone = Math.Max(0, mesh.RefSkeleton.Count - 1);
        for (int w = 0; w < count; w++)
        {
            float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
            float nx = r.ReadSingle(), ny = r.ReadSingle(), nz = r.ReadSingle();
            float u = r.ReadSingle(), v = r.ReadSingle();
            byte b0 = r.ReadByte(), b1 = r.ReadByte(), b2 = r.ReadByte(), b3 = r.ReadByte();
            float w0 = r.ReadSingle(), w1 = r.ReadSingle(), w2 = r.ReadSingle(), w3 = r.ReadSingle();

            lod.Vertices.Add(new SkelVertex
            {
                Position = ClampPos(new Vector3(px, py, pz)),
                Normal = ClampDir(new Vector3(nx / 512f, ny / 512f, nz / 512f)),
                UV = new Vector2(u, v),
                Weights = new[] { w0, w1, w2, w3 },
                BoneIndices = new[] {
                    b0 != 0xFF ? Math.Clamp((int)b0, 0, maxBone) : -1,
                    b1 != 0xFF ? Math.Clamp((int)b1, 0, maxBone) : -1,
                    b2 != 0xFF ? Math.Clamp((int)b2, 0, maxBone) : -1,
                    b3 != 0xFF ? Math.Clamp((int)b3, 0, maxBone) : -1,
                },
            });
        }

        lod.Sections.Add(new SkelSection { MaterialIndex = 0, FirstIndex = 0, NumFaces = lod.Vertices.Count / 3, MaxInfluences = 4 });
        for (int i = 0; i < lod.Vertices.Count; i++) lod.Indices.Add((ushort)i);

        int trim = lod.Vertices.Count % 3;
        if (trim > 0) { lod.Vertices.RemoveRange(lod.Vertices.Count - trim, trim); lod.Indices.RemoveRange(lod.Indices.Count - trim, trim); }
        mesh.LODModels.Add(lod);
    }

    // ---- Legacy binary-scanner methods (kept as fallback / reference) ----

    private long FindSkeleton(byte[] data, long startOffset)
    {
        // Scan for: compact index count followed by valid bone name index
        for (long i = startOffset; i < Math.Min(data.Length - 50, 65536); i++)
        {
            try
            {
                using var ms = new MemoryStream(data, (int)i, data.Length - (int)i);
                using var r = new UnrealStream(ms, _pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);

                int count = r.ReadCompactIndex();
                if (count < 2 || count > 1000) continue;

                // Check first bone name
                int nameIdx = r.ReadCompactIndex();
                if (nameIdx < 0 || nameIdx >= _pkg.Names.Count) continue;
                string name = _pkg.Names[nameIdx].Name;
                if (string.IsNullOrEmpty(name) || name == "None") continue;

                // Check second bone name too for confidence
                r.ReadInt32();
                r.Position += 40; // VJointPos
                r.ReadInt32(); r.ReadInt32(); // NumChildren + ParentIndex
                int nameIdx2 = r.ReadCompactIndex();
                if (nameIdx2 >= 0 && nameIdx2 < _pkg.Names.Count)
                {
                    string name2 = _pkg.Names[nameIdx2].Name;
                    if (!string.IsNullOrEmpty(name2) && name2 != "None")
                        return i;
                }
            }
            catch { continue; }
        }
        return -1;
    }

    private static int CalcSkeletonSize(int boneCount)
    {
        // Each FMeshBone: CI name + 4(Flags) + 40(VJointPos) + 4(NumChildren) + 4(ParentIndex) ≈ 54 bytes
        // Plus 1-2 bytes for CI count header
        return 2 + boneCount * 56;
    }

    private long FindLineageWedges(byte[] data, long startOffset)
    {
        // The wedges are at the END of the FStaticLODModel data, after all standard fields.
        // Scan backward from near the end of the data for UseNewWedges (int32 = 0 or 1).
        long scanEnd = data.Length - 4;
        for (long i = scanEnd; i >= startOffset && i >= 0; i -= 4)
        {
            try
            {
                if (i + 8 > data.Length) continue;
                // Require at least room for UseNewWedges(4) + CI(5 max) + 52 (min 1 wedge)
                if (data.Length - i < 4 + 5 + 52) continue;
                int useNew = BitConverter.ToInt32(data, (int)i);
                if (useNew != 0 && useNew != 1) continue;

                // Read CI count after UseNewWedges
                using var ms = new MemoryStream(data, (int)i + 4, (int)(data.Length - i - 4));
                using var r = new UnrealStream(ms, _pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);
                int count = r.ReadCompactIndex();
                if (count < 3 || count > 100000) continue;

                // Verify we have enough data: CI (max 5B) + count*52 must fit
                if (4 + 5 + count * 52L > data.Length - i) continue;
                if (count < 3) continue;

                return i;
            }
            catch { continue; }
        }
        return -1;
    }

    private void ReadLineageWedges(byte[] data, long wedgeStart, SkeletalMeshData mesh, List<int>? boneMap = null)
    {
        int useNew = BitConverter.ToInt32(data, (int)wedgeStart);
        using var ms = new MemoryStream(data, (int)wedgeStart + 4, data.Length - (int)wedgeStart - 4);
        using var r = new UnrealStream(ms, _pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);

        int count = r.ReadCompactIndex();
        if (count <= 0 || count > 100000) return;
        count = Math.Min(count, 65535); // ushort index limit

        var lod = new SkelLodModel();
        int maxBone = Math.Max(0, mesh.RefSkeleton.Count - 1);
        for (int w = 0; w < count; w++)
        {
            float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
            float nx = r.ReadSingle(), ny = r.ReadSingle(), nz = r.ReadSingle();
            float u = r.ReadSingle(), v = r.ReadSingle();
            byte b0 = r.ReadByte(), b1 = r.ReadByte(), b2 = r.ReadByte(), b3 = r.ReadByte();
            float w0 = r.ReadSingle(), w1 = r.ReadSingle(), w2 = r.ReadSingle(), w3 = r.ReadSingle();

            lod.Vertices.Add(new SkelVertex
            {
                Position = ClampPos(new Vector3(px, py, pz)),
                Normal = ClampDir(new Vector3(nx / 512f, ny / 512f, nz / 512f)),
                UV = new Vector2(u, v),
                Weights = new[] { w0, w1, w2, w3 },
                BoneIndices = RemapBones(b0, b1, b2, b3, boneMap, maxBone),
            });
        }

        lod.Sections.Add(new SkelSection
        {
            MaterialIndex = 0,
            FirstIndex = 0,
            NumFaces = lod.Vertices.Count / 3,
            MaxInfluences = 4,
        });

        // Generate triangle indices (sequential — each wedge is per-face)
        for (int i = 0; i < lod.Vertices.Count; i++)
            lod.Indices.Add((ushort)i);

        // Trim to multiple of 3 and enforce ushort index limit
        if (lod.Vertices.Count > 65535)
        {
            lod.Vertices.RemoveRange(65535, lod.Vertices.Count - 65535);
        }
        int trim = lod.Vertices.Count % 3;
        if (trim > 0)
        {
            lod.Vertices.RemoveRange(lod.Vertices.Count - trim, trim);
            lod.Indices.RemoveRange(lod.Indices.Count - trim, trim);
        }

        mesh.LODModels.Add(lod);
    }

    /// <summary>
    /// Scans backward from wedgeStart to find SoftIndices (TArray&lt;uint16&gt;).
    /// Looks for a compact index count followed by count*2 bytes of uint16 data.
    /// </summary>
    private static List<ushort>? FindSoftIndices(byte[] data, long wedgeStart)
    {
        // Scan backward from just before the UseNewWedges marker
        long scanEnd = wedgeStart - 4; // before UseNewWedges int32
        long scanStart = Math.Max(0, scanEnd - 65536); // scan up to 64KB back

        for (long i = scanEnd - 1; i >= scanStart; i--)
        {
            try
            {
                using var ms = new MemoryStream(data, (int)i, (int)(scanEnd - i + 4));
                using var r = new UnrealStream(ms, ByteOrder.LittleEndian);
                int idxCount = r.ReadCompactIndex();
                long dataStart = i + (r.Position);
                long dataEnd = dataStart + idxCount * 2L;

                // Valid SoftIndices: count must be reasonable (matching wedge count range)
                if (idxCount < 3 || idxCount > 200000) continue;
                if (dataEnd > wedgeStart + 4) continue; // shouldn't extend past our data

                // Verify: indices should be within reasonable range
                var indices = new List<ushort>(idxCount);
                bool valid = true;
                for (int j = 0; j < Math.Min(idxCount, 100); j++)
                {
                    long pos = dataStart + j * 2;
                    if (pos + 2 > data.Length) { valid = false; break; }
                    ushort val = BitConverter.ToUInt16(data, (int)pos);
                    if (val > 65534) { valid = false; break; }
                    indices.Add(val);
                }
                if (!valid) continue;

                // Read full array
                indices.Clear();
                for (int j = 0; j < idxCount; j++)
                    indices.Add(BitConverter.ToUInt16(data, (int)(dataStart + j * 2)));
                return indices;
            }
            catch { continue; }
        }
        return null;
    }

    private static Vector3 ClampPos(Vector3 v) => new(
        Math.Clamp(v.X, -1e6f, 1e6f),
        Math.Clamp(v.Y, -1e6f, 1e6f),
        Math.Clamp(v.Z, -1e6f, 1e6f));
    private static Vector3 ClampDir(Vector3 v)
    {
        float len = v.Length();
        if (len < 0.001f || float.IsNaN(len)) return Vector3.UnitZ;
        return v / len;
    }
    private static Vector3 SafeVec(Vector3 v) => new(
        float.IsNaN(v.X) || float.IsInfinity(v.X) ? 0f : Math.Clamp(v.X, -1e6f, 1e6f),
        float.IsNaN(v.Y) || float.IsInfinity(v.Y) ? 0f : Math.Clamp(v.Y, -1e6f, 1e6f),
        float.IsNaN(v.Z) || float.IsInfinity(v.Z) ? 0f : Math.Clamp(v.Z, -1e6f, 1e6f));
    private static Quaternion SafeQuat(Quaternion q)
    {
        if (float.IsNaN(q.X) || float.IsNaN(q.Y) || float.IsNaN(q.Z) || float.IsNaN(q.W)
            || float.IsInfinity(q.X) || float.IsInfinity(q.Y) || float.IsInfinity(q.Z) || float.IsInfinity(q.W))
            return Quaternion.Identity;
        float len = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        return len < 0.0001f ? Quaternion.Identity : new Quaternion(q.X / len, q.Y / len, q.Z / len, q.W / len);
    }

    /// <summary>Remap local bone indices (bytes 0-254) to global skeleton indices using bone map.</summary>
    private static int[] RemapBones(byte b0, byte b1, byte b2, byte b3, List<int>? boneMap, int maxBone)
    {
        int Remap(byte b) {
            if (b == 0xFF) return -1;
            int local = b;
            if (boneMap != null && local < boneMap.Count)
            {
                int global = boneMap[local];
                return global >= 0 && global <= maxBone ? global : Math.Clamp(local, 0, maxBone);
            }
            return Math.Clamp(local, 0, maxBone);
        }
        return new[] { Remap(b0), Remap(b1), Remap(b2), Remap(b3) };
    }

    /// <summary>
    /// Scans the binary between skeleton end and wedge start for a LineageBoneMap
    /// (TArray&lt;int&gt; with values in [0, boneCount)).
    /// </summary>
    private static List<int>? FindBoneMap(byte[] data, long skelEnd, long wedgeStart, int boneCount)
    {
        long scanEnd = Math.Min(wedgeStart - 4, data.Length - 4);
        for (long i = skelEnd; i < scanEnd - 8; i++)
        {
            try
            {
                using var ms = new MemoryStream(data, (int)i, (int)(scanEnd - i));
                using var r = new UnrealStream(ms, ByteOrder.LittleEndian);
                int count = r.ReadCompactIndex();
                long dataStart = i + r.Position;
                if (count < 2 || count > boneCount * 2 || count > 500) continue;
                if (dataStart + count * 4L > data.Length) continue;

                bool valid = true; var map = new List<int>(count);
                for (int j = 0; j < count; j++)
                {
                    int val = BitConverter.ToInt32(data, (int)(dataStart + j * 4));
                    if (val < -1 || val >= boneCount * 2) { valid = false; break; }
                    map.Add(Math.Max(-1, val));
                }
                if (valid) return map;
            }
            catch { continue; }
        }
        return null;
    }

    // ---- UMeshAnimation Reader (ported from UEViewer UnAnim2.cpp) ----

    public AnimationSetData ReadMeshAnimation(ExportTableEntry export, List<SkelBone> meshBones)
    {
        var data = _pkg.ReadObjectData(export);
        using var ms = new MemoryStream(data);
        using var r = new UnrealStream(ms, _pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);

        var anim = new AnimationSetData();

        // Skip tagged properties
        if (!TrySkipPropertyTags(r)) return anim;

        // Version (int32)
        int version = r.ReadInt32();

        // RefBones: TArray<FNamedBone>
        // FNamedBone: FName(CI) + unsigned Flags + int ParentIndex
        int refBoneCount = r.ReadCompactIndex();
        if (refBoneCount < 0 || refBoneCount > 10000) return anim;
        for (int i = 0; i < refBoneCount; i++)
        {
            int nameIdx = r.ReadCompactIndex();
            string name = nameIdx >= 0 && nameIdx < _pkg.Names.Count
                ? _pkg.Names[nameIdx].Name : $"Bone_{i}";
            r.ReadInt32(); // Flags
            int parentIdx = r.ReadInt32();
            anim.RefBones.Add(new AnimBoneRef { Name = name, ParentIndex = parentIdx });
        }

        // Lineage2 moves format (ArVer >= 123, ArLicenseeVer >= 0x19 = 25):
        //   pos (int32) — global end position
        //   count (CompactIndex) — number of moves
        //   For each: localPos (int32) + MotionChunk
        int pos = r.ReadInt32();
        int moveCount = r.ReadCompactIndex();
        if (moveCount < 0 || moveCount > 10000) return anim;

        for (int mi = 0; mi < moveCount; mi++)
        {
            try
            {
                int localPos = r.ReadInt32(); // end position of this chunk
                var seq = ReadMotionChunkL2(r);
                if (seq != null) anim.Sequences.Add(seq);
            }
            catch (Exception ex) { Console.Error.WriteLine($"  Anim chunk {mi} error: {ex.Message}"); break; }
        }

        // AnimSeqs: TArray<FMeshAnimSeq>
        // FMeshAnimSeq for L2 (ArVer=123, LicenseeVer=30):
        //   [ArVer>=115]: f28 (float)
        //   Name (FName/CI)
        //   Groups (TArray<FName>)
        //   StartFrame (int32), NumFrames (int32)
        //   Notifys (TArray<FMeshAnimNotify>) — each: Time(float)+Function(FName)+NotifyObj(CI)
        //   Rate (float)
        //   L2 extras: f2C,f30,f34,f38,f3C,f40,f44
        // AnimSeqs: TArray<FMeshAnimSeq>
        int seqCount = r.ReadCompactIndex();
        if (seqCount >= 0 && seqCount <= 10000)
        {
            for (int si = 0; si < seqCount; si++)
            {
                try
                {
                    // f28 (float) — present for L2 ArVer=123 >= 115
                    r.ReadSingle();

                    int nameIdx = r.ReadCompactIndex();
                    string seqName = nameIdx >= 0 && nameIdx < _pkg.Names.Count
                        ? _pkg.Names[nameIdx].Name : $"Anim_{si}";

                    int groupCount = r.ReadCompactIndex();
                    if (groupCount < 0 || groupCount > 200) break; // safety clamp
                    for (int g = 0; g < groupCount; g++) r.ReadCompactIndex();

                    r.ReadInt32(); // StartFrame
                    int numFrames = r.ReadInt32();

                    int notifyCount = r.ReadCompactIndex();
                    if (notifyCount < 0 || notifyCount > 200) break; // safety clamp
                    for (int n = 0; n < notifyCount; n++)
                    {
                        r.ReadSingle();       // Time
                        r.ReadCompactIndex();  // Function (FName)
                        r.ReadCompactIndex();  // NotifyObj (UObject*)
                    }

                    float rate = r.ReadSingle();

                    // Lineage2 FMeshAnimSeq extras (UnMesh2.h) — gated by LicenseeVer.
                    uint lic = _pkg.Summary.LicenseeVersion;
                    if (lic >= 1)
                    {
                        r.ReadInt32(); // f2C
                        r.ReadInt32(); // f30
                        if (lic >= 2) r.ReadInt32(); // f34
                        r.ReadCompactIndex(); // f38 UObject*
                        if (lic >= 0x14) r.ReadInt32(); // f3C
                        if (lic >= 0x19) r.ReadInt32(); // f40
                        if (lic >= 0x1A) SkipLineageUnk4(r);
                    }

                    // Assign name/frames/rate to the corresponding sequence
                    if (si < anim.Sequences.Count)
                    {
                        var seq = anim.Sequences[si];
                        seq.Name = seqName;
                        seq.NumFrames = numFrames;
                        seq.Rate = rate;
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine($"  AnimSeq {si} error: {ex.Message}"); break; }
            }
        }

        return anim;
    }

    /// <summary>Read MotionChunk for Lineage2 (standard AnalogTrack format).</summary>
    private AnimSequence? ReadMotionChunkL2(UnrealStream r)
    {
        var seq = new AnimSequence();

        // RootSpeed3D (FVector = 3 floats = 12 bytes)
        seq.RootSpeed3D = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        // TrackTime (float)
        seq.TrackTime = r.ReadSingle();

        // StartBone (int32), Flags (uint32)
        r.ReadInt32(); // StartBone
        r.ReadInt32(); // Flags

        // BoneIndices: TArray<int>
        int biCount = r.ReadCompactIndex();
        if (biCount < 0 || biCount > 10000) return seq;
        var boneIndices = new int[biCount];
        for (int i = 0; i < biCount; i++) boneIndices[i] = r.ReadInt32();

        // AnimTracks: TArray<AnalogTrack>
        // AnalogTrack: Flags(uint32) + KeyQuat(TArray<FQuat>) + KeyPos(TArray<FVector>) + KeyTime(TArray<float>)
        int trackCount = r.ReadCompactIndex();
        if (trackCount < 0 || trackCount > 10000) return seq;
            // Keep boneIndices loaded (UE2 remap table); tracks are ordered like UModel TrackBoneNames.
            _ = boneIndices;
            for (int t = 0; t < trackCount; t++)
            {
                var track = new AnimTrack();
                track.BoneIndex = t; // UModel Convert: AnimTracks[j] ↔ RefBones[j]
                r.ReadInt32(); // Flags

                int qc = r.ReadCompactIndex();
                if (qc < 0 || qc > 100_000) return seq;
                for (int k = 0; k < qc; k++)
                    track.KeyQuat.Add(SafeQuat(new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle())));

                int pc = r.ReadCompactIndex();
                if (pc < 0 || pc > 100_000) return seq;
                for (int k = 0; k < pc; k++)
                    track.KeyPos.Add(SafeVec(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())));

                int tc = r.ReadCompactIndex();
                if (tc < 0 || tc > 100_000) return seq;
                for (int k = 0; k < tc; k++)
                    track.KeyTime.Add(r.ReadSingle());

                seq.Tracks.Add(track);
            }

        // RootTrack: AnalogTrack (same format as above)
        r.ReadInt32(); // Flags
        int rqc = r.ReadCompactIndex();
        for (int k = 0; k < rqc; k++) { r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); }
        int rpc = r.ReadCompactIndex();
        for (int k = 0; k < rpc; k++) { r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); }
        int rtc = r.ReadCompactIndex();
        for (int k = 0; k < rtc; k++) r.ReadSingle();

        return seq;
    }

    private void SkipTArrayLineageUnk2(UnrealStream r)
    {
        int n = ReadSafeCI(r);
        if (n < 0 || n > 100_000) throw new InvalidDataException("bad FLineageUnk2 array");
        r.Position += n * 8L; // two int32s
    }

    /// <summary>Skip FLineageUnk4 per UnMesh2.h (LicenseeVer gated by caller).</summary>
    private void SkipLineageUnk4(UnrealStream r)
    {
        uint lic = _pkg.Summary.LicenseeVersion;
        if (lic == 0x1A)
        {
            SkipTArrayLineageUnk2(r);
            return;
        }
        if (lic < 0x1B) return;

        r.ReadByte(); // f0
        SkipTArrayLineageUnk2(r); // f4
        int n3 = ReadSafeCI(r); // f10 TArray<FLineageUnk3>
        if (n3 < 0 || n3 > 100_000) throw new InvalidDataException("bad FLineageUnk3 array");
        for (int i = 0; i < n3; i++)
        {
            r.ReadInt32(); // Unk3.f0
            SkipTArrayLineageUnk2(r); // Unk3.f4
        }
        r.ReadInt32(); // f1C
        r.ReadInt32(); // f20
        SkipTArrayLineageUnk2(r); // f24
    }
}