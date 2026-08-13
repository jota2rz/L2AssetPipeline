using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using L2.Core.Coords;

namespace L2.Convert.Animation;

/// <summary>
/// Writes <see cref="SkeletalMeshData"/> as a glTF 2.0 Binary (.glb) with skinning.
/// Vertex/bone data is converted UE2 Z-up cm → glTF Y-up meters (Y↔Z, ×0.01).
/// Textures are referenced via external PNG URIs (not embedded).
/// </summary>
public static class SkelGltfWriter
{
    private const int TriangleArity = 3;

    /// <summary>
    /// Writes one skeletal mesh GLB. Returns true if a file was written.
    /// </summary>
    /// <param name="textureUriLookup">Basename (no ext) → relative URI from the GLB path.</param>
    /// <param name="animation">Optional package MeshAnimation; embedded as glTF animations[] (UModel ExportAnimations port).</param>
    public static bool Write(
        string outputPath,
        SkeletalMeshData mesh,
        IReadOnlyDictionary<string, string>? textureUriLookup = null,
        AnimationSetData? animation = null)
    {
        if (mesh.LODModels.Count == 0 || mesh.LODModels[0].Vertices.Count < 3)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        using var stream = File.Create(outputPath);
        WriteGlb(stream, mesh, textureUriLookup, animation);
        return true;
    }

    private static void WriteGlb(
        Stream stream,
        SkeletalMeshData mesh,
        IReadOnlyDictionary<string, string>? textureUriLookup,
        AnimationSetData? animation)
    {
        var lod = mesh.LODModels[0];
        int vertCount = lod.Vertices.Count;
        int boneCount = mesh.RefSkeleton.Count;

        using var binMs = new MemoryStream();
        var binWriter = new BinaryWriter(binMs);
        var bufferViews = new List<object>();
        var accessors = new List<object>();

        // ── Materials / images / textures ──
        var materials = new List<object>();
        var images = new List<object>();
        var textures = new List<object>();
        var texIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int matCount = Math.Max(1, mesh.TextureUris.Count);
        if (mesh.TextureUris.Count == 0)
        {
            materials.Add(MakeGrayMaterial("Default"));
        }
        else
        {
            for (int ti = 0; ti < mesh.TextureUris.Count; ti++)
            {
                string diffuse = mesh.TextureUris[ti];
                string baseName = Path.GetFileNameWithoutExtension(diffuse);
                int? texIdx = null;
                if (textureUriLookup != null
                    && !string.IsNullOrWhiteSpace(baseName)
                    && TryResolveUri(baseName, textureUriLookup, out string uri))
                {
                    if (!texIndexByName.TryGetValue(baseName, out int existing))
                    {
                        existing = textures.Count;
                        images.Add(new Dictionary<string, object> { ["uri"] = uri });
                        textures.Add(new Dictionary<string, object> { ["source"] = existing });
                        texIndexByName[baseName] = existing;
                    }
                    texIdx = existing;
                }

                var pbr = new Dictionary<string, object>
                {
                    ["baseColorFactor"] = new[] { 1f, 1f, 1f, 1f },
                    ["metallicFactor"] = 0f,
                    ["roughnessFactor"] = 1f,
                };
                if (texIdx.HasValue)
                    pbr["baseColorTexture"] = new Dictionary<string, object> { ["index"] = texIdx.Value };

                materials.Add(new Dictionary<string, object>
                {
                    ["name"] = baseName,
                    ["pbrMetallicRoughness"] = pbr,
                });
            }
        }

        // ── Positions ──
        Align(binMs, 4);
        int posOffset = (int)binMs.Position;
        var posMin = new float[] { float.MaxValue, float.MaxValue, float.MaxValue };
        var posMax = new float[] { float.MinValue, float.MinValue, float.MinValue };
        for (int i = 0; i < vertCount; i++)
        {
            var p = lod.Vertices[i].Position;
            UeCoords.PositionToGltfMeters(p.X, p.Y, p.Z, out float ux, out float uy, out float uz);
            ux = Sanitize(ux); uy = Sanitize(uy); uz = Sanitize(uz);
            binWriter.Write(ux); binWriter.Write(uy); binWriter.Write(uz);
            if (ux < posMin[0]) posMin[0] = ux;
            if (uy < posMin[1]) posMin[1] = uy;
            if (uz < posMin[2]) posMin[2] = uz;
            if (ux > posMax[0]) posMax[0] = ux;
            if (uy > posMax[1]) posMax[1] = uy;
            if (uz > posMax[2]) posMax[2] = uz;
        }
        int posBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = posOffset, ["byteLength"] = vertCount * 12, ["target"] = 34962
        });
        int posAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = posBv, ["componentType"] = 5126, ["count"] = vertCount,
            ["type"] = "VEC3", ["min"] = posMin, ["max"] = posMax
        });

        // ── Normals ──
        Align(binMs, 4);
        int nrmOffset = (int)binMs.Position;
        for (int i = 0; i < vertCount; i++)
        {
            var n = lod.Vertices[i].Normal;
            UeCoords.DirectionToGltf(n.X, n.Y, n.Z, out float ux, out float uy, out float uz);
            binWriter.Write(Sanitize(ux)); binWriter.Write(Sanitize(uy)); binWriter.Write(Sanitize(uz));
        }
        int nrmBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = nrmOffset, ["byteLength"] = vertCount * 12, ["target"] = 34962
        });
        int nrmAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = nrmBv, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC3"
        });

        // ── UVs ──
        Align(binMs, 4);
        int uvOffset = (int)binMs.Position;
        for (int i = 0; i < vertCount; i++)
        {
            var uv = lod.Vertices[i].UV;
            binWriter.Write(Sanitize(uv.X)); binWriter.Write(Sanitize(uv.Y));
        }
        int uvBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = uvOffset, ["byteLength"] = vertCount * 8, ["target"] = 34962
        });
        int uvAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = uvBv, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC2"
        });

        // ── JOINTS_0 / WEIGHTS_0 ──
        int jointsAcc = -1, weightsAcc = -1;
        if (boneCount > 0)
        {
            bool useUShort = boneCount > 255;
            Align(binMs, 4);
            int jointsOffset = (int)binMs.Position;
            for (int i = 0; i < vertCount; i++)
            {
                var v = lod.Vertices[i];
                NormalizeWeights(v.Weights, v.BoneIndices, boneCount);
                for (int j = 0; j < 4; j++)
                {
                    int bi = v.BoneIndices[j];
                    if (bi < 0 || bi >= boneCount) bi = 0;
                    if (useUShort) binWriter.Write((ushort)bi);
                    else binWriter.Write((byte)bi);
                }
            }
            int jointsStride = useUShort ? 8 : 4;
            // Pad UNSIGNED_BYTE joints to 4-byte alignment for next view
            if (!useUShort)
            {
                int pad = (4 - ((vertCount * 4) % 4)) % 4;
                for (int p = 0; p < pad; p++) binWriter.Write((byte)0);
            }
            int jointsBv = bufferViews.Count;
            var jointsBvObj = new Dictionary<string, object>
            {
                ["buffer"] = 0, ["byteOffset"] = jointsOffset,
                ["byteLength"] = vertCount * jointsStride, ["target"] = 34962
            };
            if (useUShort) jointsBvObj["byteStride"] = 8;
            bufferViews.Add(jointsBvObj);
            jointsAcc = accessors.Count;
            accessors.Add(new Dictionary<string, object>
            {
                ["bufferView"] = jointsBv,
                ["componentType"] = useUShort ? 5123 : 5121,
                ["count"] = vertCount, ["type"] = "VEC4"
            });

            Align(binMs, 4);
            int weightsOffset = (int)binMs.Position;
            for (int i = 0; i < vertCount; i++)
            {
                var wt = lod.Vertices[i].Weights;
                binWriter.Write(Sanitize(wt[0])); binWriter.Write(Sanitize(wt[1]));
                binWriter.Write(Sanitize(wt[2])); binWriter.Write(Sanitize(wt[3]));
            }
            int weightsBv = bufferViews.Count;
            bufferViews.Add(new Dictionary<string, object>
            {
                ["buffer"] = 0, ["byteOffset"] = weightsOffset,
                ["byteLength"] = vertCount * 16, ["target"] = 34962
            });
            weightsAcc = accessors.Count;
            accessors.Add(new Dictionary<string, object>
            {
                ["bufferView"] = weightsBv, ["componentType"] = 5126, ["count"] = vertCount, ["type"] = "VEC4"
            });
        }

        // ── Indices (UE winding; glTFast −X + a,c,b preserve fronts) ──
        int indexCount = AlignDownToTriangles(lod.Indices.Count);
        Align(binMs, 4);
        int idxOffset = (int)binMs.Position;
        bool useUint32 = vertCount > 65535;
        for (int i = 0; i < indexCount; i++)
        {
            if (useUint32) binWriter.Write((uint)lod.Indices[i]);
            else binWriter.Write(lod.Indices[i]);
        }
        int idxBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = idxOffset,
            ["byteLength"] = indexCount * (useUint32 ? 4 : 2), ["target"] = 34963
        });
        int idxAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = idxBv,
            ["componentType"] = useUint32 ? 5125 : 5123,
            ["count"] = indexCount, ["type"] = "SCALAR"
        });

        // ── Primitives (one per section, or single) ──
        var attrs = new Dictionary<string, object>
        {
            ["POSITION"] = posAcc,
            ["NORMAL"] = nrmAcc,
            ["TEXCOORD_0"] = uvAcc,
        };
        if (jointsAcc >= 0)
        {
            attrs["JOINTS_0"] = jointsAcc;
            attrs["WEIGHTS_0"] = weightsAcc;
        }

        var primitives = new List<object>();
        if (lod.Sections.Count <= 1)
        {
            primitives.Add(new Dictionary<string, object>
            {
                ["attributes"] = attrs,
                ["indices"] = idxAcc,
                ["material"] = 0,
            });
        }
        else
        {
            // Per-section index ranges as separate accessors sharing the same bufferView
            for (int si = 0; si < lod.Sections.Count; si++)
            {
                var sec = lod.Sections[si];
                int first = Math.Max(0, sec.FirstIndex);
                int faceIdxCount = AlignDownToTriangles(sec.NumFaces * 3);
                if (faceIdxCount <= 0) continue;
                if (first + faceIdxCount > indexCount)
                    faceIdxCount = AlignDownToTriangles(indexCount - first);
                if (faceIdxCount <= 0) continue;

                int bytePerIdx = useUint32 ? 4 : 2;
                int secAcc = accessors.Count;
                accessors.Add(new Dictionary<string, object>
                {
                    ["bufferView"] = idxBv,
                    ["byteOffset"] = first * bytePerIdx,
                    ["componentType"] = useUint32 ? 5125 : 5123,
                    ["count"] = faceIdxCount,
                    ["type"] = "SCALAR"
                });

                int matIdx = Math.Clamp(sec.MaterialIndex, 0, materials.Count - 1);

                primitives.Add(new Dictionary<string, object>
                {
                    ["attributes"] = attrs,
                    ["indices"] = secAcc,
                    ["material"] = matIdx,
                });
            }
            if (primitives.Count == 0)
            {
                primitives.Add(new Dictionary<string, object>
                {
                    ["attributes"] = attrs,
                    ["indices"] = idxAcc,
                    ["material"] = 0,
                });
            }
        }

        var gltfMeshes = new List<object>
        {
            new Dictionary<string, object>
            {
                ["name"] = mesh.Name,
                ["primitives"] = primitives,
            }
        };

        // ── Nodes: mesh node + joint hierarchy ──
        var nodes = new List<object>();
        int meshNodeIndex = 0;
        int skinIndex = -1;
        int[]? jointNodeIndices = null;
        int ibmAcc = -1;

        if (boneCount > 0)
        {
            // Node 0 = skinned mesh; nodes 1..N = bones (UModel ExportGLTF layout)
            jointNodeIndices = new int[boneCount];
            var childrenOf = new List<int>[boneCount];
            for (int b = 0; b < boneCount; b++) childrenOf[b] = new List<int>();

            int rootBone = 0;
            for (int b = 0; b < boneCount; b++)
            {
                int parent = mesh.RefSkeleton[b].ParentIndex;
                if (parent >= 0 && parent < boneCount && parent != b)
                    childrenOf[parent].Add(b);
                else
                    rootBone = b;
            }

            for (int b = 0; b < boneCount; b++)
                jointNodeIndices[b] = b + 1;

            // Port of UEViewer ExportGLTF.cpp ExportSkinData — node TRS + IBM.
            var boneCoords = new UeCoords3[boneCount];
            Align(binMs, 4);
            int ibmOffset = (int)binMs.Position;

            nodes.Add(new Dictionary<string, object>()); // mesh placeholder
            for (int b = 0; b < boneCount; b++)
            {
                var bone = mesh.RefSkeleton[b];
                Vector3 bonePos = bone.Position;
                Quaternion boneRot = bone.Orientation;
                // UModel: root orientation is conjugated before axis conversion
                if (b == 0)
                    boneRot = new Quaternion(-boneRot.X, -boneRot.Y, -boneRot.Z, boneRot.W);

                TransformPositionGltf(ref bonePos);
                TransformRotationGltf(ref boneRot);

                var node = new Dictionary<string, object>
                {
                    ["name"] = bone.Name,
                    ["translation"] = new[] { Sanitize(bonePos.X), Sanitize(bonePos.Y), Sanitize(bonePos.Z) },
                    ["rotation"] = new[] { Sanitize(boneRot.X), Sanitize(boneRot.Y), Sanitize(boneRot.Z), Sanitize(boneRot.W) },
                };
                if (childrenOf[b].Count > 0)
                {
                    var kids = new List<int>(childrenOf[b].Count);
                    foreach (int c in childrenOf[b]) kids.Add(jointNodeIndices[c]);
                    node["children"] = kids;
                }
                nodes.Add(node);

                // IBM uses W *= -1 after the node rotation is written (UModel)
                Quaternion ibmRot = new Quaternion(boneRot.X, boneRot.Y, boneRot.Z, -boneRot.W);
                boneCoords[b] = UeCoords3.FromQuatOrigin(ibmRot, bonePos);
                if (b != 0)
                {
                    int p = mesh.RefSkeleton[b].ParentIndex;
                    if (p >= 0 && p < boneCount && p != b)
                        boneCoords[p].UnTransformCoords(boneCoords[b], out boneCoords[b]);
                }
                UeCoords3.Invert(boneCoords[b], out UeCoords3 inv);
                WriteUModelMat4(binWriter, inv);
            }

            int ibmBv = bufferViews.Count;
            bufferViews.Add(new Dictionary<string, object>
            {
                ["buffer"] = 0, ["byteOffset"] = ibmOffset, ["byteLength"] = boneCount * 64
            });
            ibmAcc = accessors.Count;
            accessors.Add(new Dictionary<string, object>
            {
                ["bufferView"] = ibmBv, ["componentType"] = 5126, ["count"] = boneCount, ["type"] = "MAT4"
            });

            skinIndex = 0;
            // Mesh node parents the skeleton root(s) — same as UModel scene graph
            var meshChildren = new List<int>();
            for (int b = 0; b < boneCount; b++)
            {
                int p = mesh.RefSkeleton[b].ParentIndex;
                if (p < 0 || p >= boneCount || p == b)
                    meshChildren.Add(jointNodeIndices[b]);
            }
            if (meshChildren.Count == 0)
                meshChildren.Add(jointNodeIndices[rootBone]);

            nodes[0] = new Dictionary<string, object>
            {
                ["name"] = mesh.Name,
                ["mesh"] = 0,
                ["skin"] = 0,
                ["children"] = meshChildren,
            };
        }
        else
        {
            nodes.Add(new Dictionary<string, object>
            {
                ["name"] = mesh.Name,
                ["mesh"] = 0,
            });
        }

        var skins = new List<object>();
        if (skinIndex >= 0 && jointNodeIndices != null && ibmAcc >= 0)
        {
            var joints = new List<int>(boneCount);
            for (int b = 0; b < boneCount; b++) joints.Add(jointNodeIndices[b]);

            int skeletonRoot = joints[0];
            for (int b = 0; b < boneCount; b++)
            {
                int p = mesh.RefSkeleton[b].ParentIndex;
                if (p < 0 || p >= boneCount || p == b)
                { skeletonRoot = jointNodeIndices[b]; break; }
            }

            skins.Add(new Dictionary<string, object>
            {
                ["name"] = mesh.Name + "_skin",
                ["inverseBindMatrices"] = ibmAcc,
                ["joints"] = joints,
                ["skeleton"] = skeletonRoot,
            });
        }

        // Scene: single root (mesh), matching UModel
        var sceneNodes = new List<int> { meshNodeIndex };

        // Embed AnimSeq clips (port of UModel ExportAnimations). UModel CLI skips this;
        // mesh-viewer export uses the same TransformPosition/Rotation + root Conjugate.
        var animations = new List<object>();
        if (animation != null && animation.Sequences.Count > 0
            && jointNodeIndices != null && boneCount > 0)
        {
            WriteAnimations(
                animation, mesh, jointNodeIndices,
                binWriter, binMs, bufferViews, accessors, animations);
        }

        byte[] binBuffer = binMs.ToArray();
        int binLength = binBuffer.Length;

        var root = new Dictionary<string, object>
        {
            ["asset"] = new Dictionary<string, object>
            {
                ["version"] = "2.0",
                ["generator"] = "L2.Convert.Animation SkelGltfWriter",
            },
            ["scene"] = 0,
            ["scenes"] = new[]
            {
                new Dictionary<string, object> { ["nodes"] = sceneNodes }
            },
            ["nodes"] = nodes,
            ["meshes"] = gltfMeshes,
            ["accessors"] = accessors,
            ["bufferViews"] = bufferViews,
            ["buffers"] = new[]
            {
                new Dictionary<string, object> { ["byteLength"] = binLength }
            },
            ["materials"] = materials,
        };
        if (skins.Count > 0) root["skins"] = skins;
        if (animations.Count > 0) root["animations"] = animations;
        if (images.Count > 0) root["images"] = images;
        if (textures.Count > 0) root["textures"] = textures;

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
        string json = JsonSerializer.Serialize(root, jsonOptions);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        int jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
        if (jsonPad > 0)
        {
            Array.Resize(ref jsonBytes, jsonBytes.Length + jsonPad);
            for (int i = jsonBytes.Length - jsonPad; i < jsonBytes.Length; i++)
                jsonBytes[i] = 0x20;
        }

        int binPad = (4 - (binLength % 4)) % 4;
        if (binPad > 0)
            Array.Resize(ref binBuffer, binLength + binPad);
        int paddedBin = binLength + binPad;

        uint magic = 0x46546C67;
        uint version = 2;
        uint totalLength = (uint)(12 + 8 + jsonBytes.Length + 8 + paddedBin);

        var w = new BinaryWriter(stream);
        w.Write(magic);
        w.Write(version);
        w.Write(totalLength);
        w.Write((uint)jsonBytes.Length);
        w.Write(0x4E4F534Au);
        w.Write(jsonBytes);
        w.Write((uint)paddedBin);
        w.Write(0x004E4942u);
        w.Write(binBuffer);
    }

    /// <summary>Port of UEViewer ExportGLTF ExportAnimations (keys + axis convert).</summary>
    private static void WriteAnimations(
        AnimationSetData animation,
        SkeletalMeshData mesh,
        int[] jointNodeIndices,
        BinaryWriter binWriter,
        MemoryStream binMs,
        List<object> bufferViews,
        List<object> accessors,
        List<object> animations)
    {
        // Map anim RefBones[i] → mesh bone index by name (UModel TrackBoneNames).
        var animToMesh = new int[animation.RefBones.Count];
        for (int i = 0; i < animToMesh.Length; i++) animToMesh[i] = -1;
        for (int ai = 0; ai < animation.RefBones.Count; ai++)
        {
            string an = animation.RefBones[ai].Name;
            for (int mb = 0; mb < mesh.RefSkeleton.Count; mb++)
            {
                if (string.Equals(an, mesh.RefSkeleton[mb].Name, StringComparison.OrdinalIgnoreCase))
                {
                    animToMesh[ai] = mb;
                    break;
                }
            }
        }

        foreach (var seq in animation.Sequences)
        {
            if (seq.Tracks.Count == 0) continue;
            string name = string.IsNullOrWhiteSpace(seq.Name) ? "Anim" : seq.Name;
            float rate = seq.Rate > 0.001f ? seq.Rate : 30f;
            float timeScale = (seq.TrackTime > 0 && seq.NumFrames > 0)
                ? seq.NumFrames / seq.TrackTime
                : 1f;

            var channels = new List<object>();
            var samplers = new List<object>();

            for (int ti = 0; ti < seq.Tracks.Count; ti++)
            {
                var track = seq.Tracks[ti];
                int animBone = track.BoneIndex >= 0 ? track.BoneIndex : ti;
                if (animBone < 0 || animBone >= animToMesh.Length) continue;
                int meshBone = animToMesh[animBone];
                if (meshBone < 0 || meshBone >= jointNodeIndices.Length) continue;
                if (track.KeyPos.Count == 0 && track.KeyQuat.Count == 0) continue;

                int nodeIdx = jointNodeIndices[meshBone];

                if (track.KeyPos.Count > 0)
                {
                    int sampIdx = samplers.Count;
                    object sampler = BuildAnimSampler(
                        track.KeyTime, track.KeyPos.Count, timeScale, rate,
                        binWriter, binMs, bufferViews, accessors,
                        writeData: () =>
                        {
                            Align(binMs, 4);
                            int off = (int)binMs.Position;
                            for (int k = 0; k < track.KeyPos.Count; k++)
                            {
                                Vector3 p = track.KeyPos[k];
                                TransformPositionGltf(ref p);
                                binWriter.Write(Sanitize(p.X));
                                binWriter.Write(Sanitize(p.Y));
                                binWriter.Write(Sanitize(p.Z));
                            }
                            return (off, track.KeyPos.Count, "VEC3");
                        });
                    samplers.Add(sampler);
                    channels.Add(new Dictionary<string, object>
                    {
                        ["sampler"] = sampIdx,
                        ["target"] = new Dictionary<string, object>
                        {
                            ["node"] = nodeIdx,
                            ["path"] = "translation",
                        },
                    });
                }

                if (track.KeyQuat.Count > 0)
                {
                    int meshBoneLocal = meshBone;
                    int sampIdx = samplers.Count;
                    object sampler = BuildAnimSampler(
                        track.KeyTime, track.KeyQuat.Count, timeScale, rate,
                        binWriter, binMs, bufferViews, accessors,
                        writeData: () =>
                        {
                            Align(binMs, 4);
                            int off = (int)binMs.Position;
                            for (int k = 0; k < track.KeyQuat.Count; k++)
                            {
                                Quaternion q = track.KeyQuat[k];
                                TransformRotationGltf(ref q);
                                if (meshBoneLocal == 0)
                                    q = new Quaternion(-q.X, -q.Y, -q.Z, q.W);
                                binWriter.Write(Sanitize(q.X));
                                binWriter.Write(Sanitize(q.Y));
                                binWriter.Write(Sanitize(q.Z));
                                binWriter.Write(Sanitize(q.W));
                            }
                            return (off, track.KeyQuat.Count, "VEC4");
                        });
                    samplers.Add(sampler);
                    channels.Add(new Dictionary<string, object>
                    {
                        ["sampler"] = sampIdx,
                        ["target"] = new Dictionary<string, object>
                        {
                            ["node"] = nodeIdx,
                            ["path"] = "rotation",
                        },
                    });
                }
            }

            if (channels.Count == 0) continue;
            animations.Add(new Dictionary<string, object>
            {
                ["name"] = name,
                ["channels"] = channels,
                ["samplers"] = samplers,
            });
        }
    }

    private static object BuildAnimSampler(
        List<float> keyTime,
        int numKeys,
        float timeScale,
        float rate,
        BinaryWriter binWriter,
        MemoryStream binMs,
        List<object> bufferViews,
        List<object> accessors,
        Func<(int offset, int count, string type)> writeData)
    {
        float rateScale = 1f / rate;
        Align(binMs, 4);
        int timeOff = (int)binMs.Position;
        float tMin = 0, tMax = 0;
        for (int i = 0; i < numKeys; i++)
        {
            float frame;
            if (keyTime.Count == numKeys)
                frame = keyTime[i] * timeScale;
            else if (keyTime.Count > 0 && i < keyTime.Count)
                frame = keyTime[i] * timeScale;
            else
                frame = i;
            float t = frame * rateScale;
            if (i == 0) tMin = t;
            tMax = t;
            binWriter.Write(Sanitize(t));
        }
        int timeBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = timeOff, ["byteLength"] = numKeys * 4
        });
        int timeAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = timeBv,
            ["componentType"] = 5126,
            ["count"] = numKeys,
            ["type"] = "SCALAR",
            ["min"] = new[] { Sanitize(tMin) },
            ["max"] = new[] { Sanitize(tMax) },
        });

        var (dataOff, dataCount, dataType) = writeData();
        int nComp = dataType == "VEC4" ? 4 : 3;
        int dataBv = bufferViews.Count;
        bufferViews.Add(new Dictionary<string, object>
        {
            ["buffer"] = 0, ["byteOffset"] = dataOff, ["byteLength"] = dataCount * nComp * 4
        });
        int dataAcc = accessors.Count;
        accessors.Add(new Dictionary<string, object>
        {
            ["bufferView"] = dataBv,
            ["componentType"] = 5126,
            ["count"] = dataCount,
            ["type"] = dataType,
        });

        return new Dictionary<string, object>
        {
            ["input"] = timeAcc,
            ["output"] = dataAcc,
            ["interpolation"] = "LINEAR",
        };
    }

    private static object MakeGrayMaterial(string name) => new Dictionary<string, object>
    {
        ["name"] = name,
        ["pbrMetallicRoughness"] = new Dictionary<string, object>
        {
            ["baseColorFactor"] = new[] { 0.3f, 0.3f, 0.3f, 1f },
            ["metallicFactor"] = 0f,
            ["roughnessFactor"] = 1f,
        }
    };

    private static bool TryResolveUri(
        string baseName,
        IReadOnlyDictionary<string, string> lookup,
        out string uri)
    {
        if (lookup.TryGetValue(baseName, out uri!))
            return true;
        // Trailing-space only (literal UE export names) — no _m strip aliases.
        string trimmed = baseName.Trim();
        if (!string.Equals(trimmed, baseName, StringComparison.Ordinal)
            && lookup.TryGetValue(trimmed, out uri!))
            return true;
        uri = "";
        return false;
    }

    private static void NormalizeWeights(float[] weights, int[] bones, int boneCount)
    {
        for (int i = 0; i < 4; i++)
        {
            if (bones[i] < 0 || bones[i] >= boneCount || float.IsNaN(weights[i]) || float.IsInfinity(weights[i]))
            {
                bones[i] = 0;
                weights[i] = 0;
            }
        }
        float sum = weights[0] + weights[1] + weights[2] + weights[3];
        if (sum <= 1e-6f)
        {
            weights[0] = 1f; weights[1] = 0; weights[2] = 0; weights[3] = 0;
            bones[0] = Math.Clamp(bones[0], 0, Math.Max(0, boneCount - 1));
            return;
        }
        for (int i = 0; i < 4; i++) weights[i] /= sum;
    }

    /// <summary>UE → glTF file: Y↔Z + cm→m + −X (glTFast restores Unity axes).</summary>
    private static void TransformPositionGltf(ref Vector3 pos)
    {
        UeCoords.PositionToGltfMeters(pos.X, pos.Y, pos.Z, out float gx, out float gy, out float gz);
        pos.X = gx;
        pos.Y = gy;
        pos.Z = gz;
    }

    /// <summary>UEViewer ExportGLTF TransformRotation: exchange quat Y/Z.</summary>
    private static void TransformRotationGltf(ref Quaternion q)
    {
        float y = q.Y;
        q.Y = q.Z;
        q.Z = y;
    }

    /// <summary>
    /// Minimal port of UEViewer CCoords used by ExportGLTF skin IBM path.
    /// </summary>
    private struct UeCoords3
    {
        public Vector3 Origin;
        public Vector3 Axis0, Axis1, Axis2;

        public static UeCoords3 FromQuatOrigin(Quaternion q, Vector3 origin)
        {
            // CQuat::ToAxis (UEViewer Math3D.cpp) — axis rows, not columns
            float x2 = q.X * 2, y2 = q.Y * 2, z2 = q.Z * 2;
            float xx = q.X * x2, xy = q.X * y2, xz = q.X * z2;
            float yy = q.Y * y2, yz = q.Y * z2, zz = q.Z * z2;
            float wx = q.W * x2, wy = q.W * y2, wz = q.W * z2;
            return new UeCoords3
            {
                Origin = origin,
                Axis0 = new Vector3(1f - (yy + zz), xy - wz, xz + wy),
                Axis1 = new Vector3(xy + wz, 1f - (xx + zz), yz - wx),
                Axis2 = new Vector3(xz - wy, yz + wx, 1f - (xx + yy)),
            };
        }

        public void UnTransformCoords(in UeCoords3 src, out UeCoords3 dst)
        {
            // UnTransformPoint(src.origin) + UnTransformAxis(src.axis)
            dst.Origin = Origin
                + src.Origin.X * Axis0
                + src.Origin.Y * Axis1
                + src.Origin.Z * Axis2;
            dst.Axis0 = src.Axis0.X * Axis0 + src.Axis0.Y * Axis1 + src.Axis0.Z * Axis2;
            dst.Axis1 = src.Axis1.X * Axis0 + src.Axis1.Y * Axis1 + src.Axis1.Z * Axis2;
            dst.Axis2 = src.Axis2.X * Axis0 + src.Axis2.Y * Axis1 + src.Axis2.Z * Axis2;
        }

        public static void Invert(in UeCoords3 s, out UeCoords3 d)
        {
            // InvertCoords: transpose axis, origin = -axis*origin
            d.Axis0 = new Vector3(s.Axis0.X, s.Axis1.X, s.Axis2.X);
            d.Axis1 = new Vector3(s.Axis0.Y, s.Axis1.Y, s.Axis2.Y);
            d.Axis2 = new Vector3(s.Axis0.Z, s.Axis1.Z, s.Axis2.Z);
            d.Origin = -(s.Origin.X * d.Axis0 + s.Origin.Y * d.Axis1 + s.Origin.Z * d.Axis2);
        }
    }

    /// <summary>UEViewer ExportGLTF CMat4(const CCoords&) buffer layout.</summary>
    private static void WriteUModelMat4(BinaryWriter w, in UeCoords3 c)
    {
        w.Write(c.Axis0.X); w.Write(c.Axis0.Y); w.Write(c.Axis0.Z); w.Write(0f);
        w.Write(c.Axis1.X); w.Write(c.Axis1.Y); w.Write(c.Axis1.Z); w.Write(0f);
        w.Write(c.Axis2.X); w.Write(c.Axis2.Y); w.Write(c.Axis2.Z); w.Write(0f);
        w.Write(c.Origin.X); w.Write(c.Origin.Y); w.Write(c.Origin.Z); w.Write(1f);
    }

    private static float Sanitize(float v) =>
        float.IsNaN(v) || float.IsInfinity(v) ? 0f : v;

    private static int AlignDownToTriangles(int count) =>
        count <= 0 ? 0 : count - (count % TriangleArity);

    private static void Align(MemoryStream ms, int alignment)
    {
        long pos = ms.Position;
        int pad = (int)((alignment - (pos % alignment)) % alignment);
        if (pad > 0) ms.Write(new byte[pad], 0, pad);
    }
}
