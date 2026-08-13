using System.Collections.Generic;
using L2.Rendering;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.Editor.Maps
{
    /// <summary>
    /// Bakes Interlude <c>SampleIntensity</c> into mesh UV2 (TEXCOORD2) and a terrain lightmap.
    /// Static ALights are not URP Lights — Interlude baked them (D3D has 8 dynamic slots).
    /// Visibility: UT2 <c>UStaticMesh.cpp</c> line check. Same-mesh BSP faces occlude
    /// (ignoring the baked collider let maze lamps bleed through walls).
    /// Ambient: SMA batch = full <c>FGetHSV</c>; BSP lightmaps = ×0.5 (<c>UnRenderLight.cpp</c>).
    /// </summary>
    public static class MapSceneLightBaker
    {
        const float CellSize = 8f;
        /// <summary>UT2 <c>UnStaticMesh.cpp</c> start offset: 4 Unreal units.</summary>
        const float LineStartMeters = 0.04f;
        /// <summary>Skip the originating surface after the 4 UU nudge (still the same BSP mesh).</summary>
        const float SelfHitMeters = 0.12f;

        struct ZoneSample
        {
            public Vector3 Position;
            public bool HasPosition;
            public Color Ambient;
            public float SunAffect;
            public bool Nearest;
        }

        public static int Bake(Transform mapRoot, L2Ue2LightEval.Source[] sources, MapSceneJson sceneData)
        {
            if (mapRoot == null)
                return 0;

            var staticSources = new List<L2Ue2LightEval.Source>();
            if (sources != null)
            {
                for (int i = 0; i < sources.Length; i++)
                {
                    if (!sources[i].Realtime && sources[i].Radius > 0.01f)
                        staticSources.Add(sources[i]);
                }
            }

            var zones = BuildZoneSamples(sceneData, out Color defaultAmbient, out float defaultSun);
            var grid = BuildGrid(staticSources);
            var vcLit = Shader.Find(Ue2UrpMaterialApplicator.VertexColorLitShaderName);
            var addedColliders = new List<MeshCollider>();
            var tempMeshes = new List<Mesh>();
            int meshes = 0;
            bool prevBackfaces = Physics.queriesHitBackfaces;

            try
            {
                Physics.queriesHitBackfaces = true;
                int occluders = AddBakeOccluders(mapRoot, addedColliders, tempMeshes);
                Physics.SyncTransforms();
                Debug.Log($"[{mapRoot.name}] Light-bake occluders={occluders} (temp meshes={tempMeshes.Count}).");

                var renderers = mapRoot.GetComponentsInChildren<MeshRenderer>(true);
                for (int r = 0; r < renderers.Length; r++)
                {
                    var renderer = renderers[r];
                    if (renderer == null || !renderer.enabled) continue;
                    if (ShouldSkipRenderer(renderer.transform, mapRoot)) continue;

                    if (EditorUtility.DisplayCancelableProgressBar(
                            "L2 light bake",
                            $"{renderer.name} ({r + 1}/{renderers.Length})",
                            (float)r / renderers.Length))
                        break;

                    if (BakeMeshRenderer(
                            renderer, staticSources, grid, vcLit, zones, defaultAmbient, defaultSun))
                        meshes++;
                }

                BakeTerrain(mapRoot, staticSources, grid, zones, defaultAmbient);
            }
            finally
            {
                Physics.queriesHitBackfaces = prevBackfaces;
                for (int i = 0; i < addedColliders.Count; i++)
                {
                    if (addedColliders[i] != null)
                        UnityEngine.Object.DestroyImmediate(addedColliders[i]);
                }

                for (int i = 0; i < tempMeshes.Count; i++)
                {
                    if (tempMeshes[i] != null)
                        UnityEngine.Object.DestroyImmediate(tempMeshes[i]);
                }

                EditorUtility.ClearProgressBar();
            }

            Debug.Log(
                $"[{mapRoot.name}] Baked UnrealAttenuation onto {meshes} mesh renderer(s), " +
                $"{staticSources.Count} static light(s), visibility line-checks on.");
            return meshes;
        }

        static ZoneSample[] BuildZoneSamples(
            MapSceneJson sceneData, out Color defaultAmbient, out float defaultSun)
        {
            defaultAmbient = Color.black;
            defaultSun = 1f;
            if (sceneData?.zones == null || sceneData.zones.Length == 0)
                return System.Array.Empty<ZoneSample>();

            var list = new List<ZoneSample>(sceneData.zones.Length);
            for (int i = 0; i < sceneData.zones.Length; i++)
            {
                var z = sceneData.zones[i];
                if (z == null || string.IsNullOrEmpty(z.actorClass)) continue;
                string cls = z.actorClass;
                bool isLevel = cls.Equals("LevelInfo", System.StringComparison.OrdinalIgnoreCase);
                bool isSky = cls.IndexOf("SkyZoneInfo", System.StringComparison.OrdinalIgnoreCase) >= 0;
                bool isZoneInfo = cls.IndexOf("ZoneInfo", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isLevel && !isZoneInfo) continue;

                int sat = Mathf.Clamp(z.ambientSaturation, 0, 255);
                Color amb = L2Ue2LightColor.HsvToRgb(
                    (byte)Mathf.Clamp(z.ambientHue, 0, 255),
                    (byte)sat,
                    (byte)Mathf.Clamp(z.ambientBrightness, 0, 255));
                float sun = z.sunAffect ? 1f : 0f;

                if (isLevel)
                {
                    defaultAmbient = amb;
                    defaultSun = sun;
                }

                var sample = new ZoneSample
                {
                    Ambient = amb,
                    SunAffect = sun,
                    Nearest = isZoneInfo && !isSky,
                    HasPosition = z.locationUnity != null,
                    Position = z.locationUnity != null ? z.locationUnity.ToVector3() : Vector3.zero,
                };
                list.Add(sample);
            }

            return list.ToArray();
        }

        static void ResolveZone(
            Vector3 wp,
            ZoneSample[] zones,
            Color defaultAmbient,
            float defaultSun,
            out Color ambient,
            out float sunAffect)
        {
            ambient = defaultAmbient;
            sunAffect = defaultSun;
            if (zones == null || zones.Length == 0) return;

            float best = float.MaxValue;
            for (int i = 0; i < zones.Length; i++)
            {
                var z = zones[i];
                if (!z.Nearest || !z.HasPosition) continue;
                float d = (z.Position - wp).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    ambient = z.Ambient;
                    sunAffect = z.SunAffect;
                }
            }
        }

        static int AddBakeOccluders(Transform mapRoot, List<MeshCollider> added, List<Mesh> tempMeshes)
        {
            int count = 0;
            var filters = mapRoot.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (ShouldSkipOccluder(mf.transform, mapRoot)) continue;
                if (mf.GetComponent<Collider>() != null) continue;

                var renderer = mf.GetComponent<MeshRenderer>();
                if (renderer != null && renderer.sharedMaterial != null
                    && renderer.sharedMaterial.renderQueue >= (int)UnityEngine.Rendering.RenderQueue.Transparent)
                    continue;

                Mesh mesh = mf.sharedMesh;
                if (!mesh.isReadable)
                {
                    mesh = CopyMeshForCollider(mf.sharedMesh);
                    if (mesh == null) continue;
                    tempMeshes.Add(mesh);
                }

                var mc = mf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                added.Add(mc);
                count++;
            }

            return count;
        }

        static Mesh CopyMeshForCollider(Mesh src)
        {
            var dataArray = Mesh.AcquireReadOnlyMeshData(src);
            try
            {
                var data = dataArray[0];
                int vcount = data.vertexCount;
                if (vcount <= 0) return null;

                var verts = new NativeArray<Vector3>(vcount, Allocator.Temp);
                try
                {
                    data.GetVertices(verts);
                    var dst = new Mesh { name = src.name + "_L2Occ" };
                    dst.indexFormat = vcount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                    dst.SetVertices(verts);
                    dst.subMeshCount = data.subMeshCount;
                    for (int s = 0; s < data.subMeshCount; s++)
                    {
                        var sub = data.GetSubMesh(s);
                        var indices = new NativeArray<int>(sub.indexCount, Allocator.Temp);
                        try
                        {
                            data.GetIndices(indices, s);
                            dst.SetIndices(indices, sub.topology, s, false);
                        }
                        finally
                        {
                            if (indices.IsCreated) indices.Dispose();
                        }
                    }

                    dst.RecalculateBounds();
                    return dst;
                }
                finally
                {
                    if (verts.IsCreated) verts.Dispose();
                }
            }
            finally
            {
                dataArray.Dispose();
            }
        }

        static bool ShouldSkipOccluder(Transform t, Transform mapRoot)
        {
            while (t != null && t != mapRoot)
            {
                string n = t.name;
                if (n == "Sky" || n == "Lights" || n == "Zones")
                    return true;
                t = t.parent;
            }

            return false;
        }

        static bool ShouldSkipRenderer(Transform t, Transform mapRoot)
        {
            while (t != null && t != mapRoot)
            {
                string n = t.name;
                if (n == "Sky" || n == "Lights" || n == "Zones" || n == "Brushes")
                    return true;
                t = t.parent;
            }

            return false;
        }

        static bool BakeMeshRenderer(
            MeshRenderer renderer,
            List<L2Ue2LightEval.Source> sources,
            Dictionary<long, List<int>> grid,
            Shader vcLit,
            ZoneSample[] zones,
            Color defaultAmbient,
            float defaultSun)
        {
            var mf = renderer.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return false;
            Mesh mesh = mf.sharedMesh;
            int vcount = mesh.vertexCount;
            if (vcount <= 0) return false;

            var baked = new List<Vector4>(vcount);
            Vector3[] streamVerts = null;
            Matrix4x4 l2w = renderer.transform.localToWorldMatrix;
            Matrix4x4 n2w = renderer.transform.worldToLocalMatrix.transpose;
            bool bspAmbientHalf = IsUnderNamedParent(renderer.transform, "BSP");

            var meshData = Mesh.AcquireReadOnlyMeshData(mesh);
            try
            {
                var data = meshData[0];
                var verts = new NativeArray<Vector3>(vcount, Allocator.Temp);
                var norms = new NativeArray<Vector3>(vcount, Allocator.Temp);
                try
                {
                    data.GetVertices(verts);
                    if (!data.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal))
                        return false;
                    data.GetNormals(norms);

                    streamVerts = new Vector3[vcount];
                    verts.CopyTo(streamVerts);

                    for (int i = 0; i < vcount; i++)
                    {
                        Vector3 wp = l2w.MultiplyPoint3x4(verts[i]);
                        Vector3 wn = n2w.MultiplyVector(norms[i]);
                        if (wn.sqrMagnitude > 1e-8f) wn.Normalize();
                        // Per-vertex zone: Level BSP is one mesh spanning outdoor + maze.
                        // Renderer-center sunAffect left the dungeon on the outdoor directional
                        // (no URP shadows → sun through the earth).
                        ResolveZone(wp, zones, defaultAmbient, defaultSun, out Color zoneAmb, out float sunAffect);
                        if (bspAmbientHalf)
                        {
                            // UnRenderLight.cpp lightmap clear: FGetHSV(ambient) * 0.5
                            zoneAmb.r *= 0.5f;
                            zoneAmb.g *= 0.5f;
                            zoneAmb.b *= 0.5f;
                        }

                        Vector3 rgb = Accumulate(wp, wn, sources, grid, zoneAmb);
                        baked.Add(new Vector4(rgb.x, rgb.y, rgb.z, sunAffect));
                    }
                }
                finally
                {
                    if (verts.IsCreated) verts.Dispose();
                    if (norms.IsCreated) norms.Dispose();
                }
            }
            finally
            {
                meshData.Dispose();
            }

            var stream = new Mesh { name = mesh.name + "_L2Light" };
            stream.vertices = streamVerts;
            stream.SetUVs(2, baked);
            renderer.additionalVertexStreams = stream;

            EnsureVertexColorLit(renderer, vcLit);
            return true;
        }

        static bool IsUnderNamedParent(Transform t, string name)
        {
            while (t != null)
            {
                if (t.name == name) return true;
                t = t.parent;
            }

            return false;
        }

        static void EnsureVertexColorLit(MeshRenderer renderer, Shader vcLit)
        {
            if (vcLit == null) return;
            var mats = renderer.sharedMaterials;
            if (mats == null) return;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null || m.shader == null) continue;
                if (Ue2UrpMaterialApplicator.IsEnvAddMaterial(m)) continue;
                if (m.renderQueue >= (int)UnityEngine.Rendering.RenderQueue.Transparent) continue;
                if (m.shader == vcLit) continue;
                if (m.shader.name.IndexOf("Lit", System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                m.shader = vcLit;
                changed = true;
            }

            if (changed)
                renderer.sharedMaterials = mats;
        }

        static void BakeTerrain(
            Transform mapRoot,
            List<L2Ue2LightEval.Source> sources,
            Dictionary<long, List<int>> grid,
            ZoneSample[] zones,
            Color defaultAmbient)
        {
            var terrain = mapRoot.GetComponentInChildren<Terrain>(true);
            if (terrain == null || terrain.terrainData == null) return;

            var data = terrain.terrainData;
            Vector3 pos = terrain.transform.position;
            Vector3 size = data.size;
            int res = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Min(data.heightmapResolution, 256)), 64, 256);

            var tex = new Texture2D(res, res, TextureFormat.RGB24, false, true)
            {
                name = terrain.name + "_Ue2Light",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };

            for (int y = 0; y < res; y++)
            {
                if (y % 16 == 0)
                    EditorUtility.DisplayProgressBar("L2 light bake", $"Terrain {y}/{res}", (float)y / res);
                float v = (y + 0.5f) / res;
                for (int x = 0; x < res; x++)
                {
                    float u = (x + 0.5f) / res;
                    Vector3 wp = pos + new Vector3(u * size.x, 0f, v * size.z);
                    wp.y = pos.y + data.GetInterpolatedHeight(u, v);
                    Vector3 n = data.GetInterpolatedNormal(u, v);
                    ResolveZone(wp, zones, defaultAmbient, 1f, out Color zoneAmb, out _);
                    Vector3 c = Accumulate(wp, n, sources, grid, zoneAmb);
                    tex.SetPixel(x, y, new Color(c.x, c.y, c.z, 1f));
                }
            }

            tex.Apply(false, false);

            string dir = "Assets/_Project/Scenes/Maps/Lightmaps";
            if (!AssetDatabase.IsValidFolder(dir))
            {
                if (!AssetDatabase.IsValidFolder("Assets/_Project/Scenes/Maps"))
                    AssetDatabase.CreateFolder("Assets/_Project/Scenes", "Maps");
                AssetDatabase.CreateFolder("Assets/_Project/Scenes/Maps", "Lightmaps");
            }

            string path = $"{dir}/{mapRoot.name}_terrain_light.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null)
                AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(tex, path);

            var lightmaps = new List<LightmapData>(LightmapSettings.lightmaps ?? System.Array.Empty<LightmapData>());
            int idx = lightmaps.Count;
            lightmaps.Add(new LightmapData { lightmapColor = tex });
            LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
            LightmapSettings.lightmaps = lightmaps.ToArray();
            terrain.lightmapIndex = idx;
            terrain.lightmapScaleOffset = new Vector4(1f, 1f, 0f, 0f);
        }

        static Vector3 Accumulate(
            Vector3 wp,
            Vector3 wn,
            List<L2Ue2LightEval.Source> sources,
            Dictionary<long, List<int>> grid,
            Color ambient)
        {
            float r = ambient.r, g = ambient.g, b = ambient.b;
            if (sources.Count > 0)
            {
                long key = CellKey(wp.x, wp.z);
                if (grid.TryGetValue(key, out var list) && list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var s = sources[list[i]];
                        Color c = L2Ue2LightEval.SampleLightFColor(in s, wp, wn);
                        if (c.r + c.g + c.b <= 1e-5f) continue;
                        if (!LineVisible(wp, s.Position)) continue;
                        r += c.r;
                        g += c.g;
                        b += c.b;
                    }
                }
            }

            return new Vector3(Mathf.Min(r, 1f), Mathf.Min(g, 1f), Mathf.Min(b, 1f));
        }

        /// <summary>
        /// UT2 <c>SingleLineCheck</c> from <c>Sample + normalize(L-P)*4</c> to the light.
        /// Closest hit occludes — including other faces of the same Level BSP
        /// (do not ignore the mesh being baked; that let dungeon lights bleed through walls).
        /// </summary>
        static bool LineVisible(Vector3 sample, Vector3 lightPos)
        {
            Vector3 delta = lightPos - sample;
            float dist = delta.magnitude;
            if (dist <= LineStartMeters) return true;
            Vector3 dir = delta / dist;
            Vector3 start = sample + dir * LineStartMeters;
            Vector3 end = lightPos;
            int mask = Physics.DefaultRaycastLayers;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!Physics.Linecast(start, end, out RaycastHit hit, mask, QueryTriggerInteraction.Ignore))
                    return true;
                if ((hit.point - lightPos).sqrMagnitude <= 0.08f * 0.08f)
                    return true;
                if (hit.distance > SelfHitMeters)
                    return false;
                start = hit.point + dir * 0.02f;
            }

            return true;
        }

        static Dictionary<long, List<int>> BuildGrid(List<L2Ue2LightEval.Source> sources)
        {
            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < sources.Count; i++)
            {
                var s = sources[i];
                float r = s.Radius;
                int x0 = Mathf.FloorToInt((s.Position.x - r) / CellSize);
                int x1 = Mathf.FloorToInt((s.Position.x + r) / CellSize);
                int z0 = Mathf.FloorToInt((s.Position.z - r) / CellSize);
                int z1 = Mathf.FloorToInt((s.Position.z + r) / CellSize);
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    long key = ((long)x << 32) ^ (uint)z;
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<int>(4);
                        grid[key] = list;
                    }

                    list.Add(i);
                }
            }

            return grid;
        }

        static long CellKey(float x, float z)
        {
            int cx = Mathf.FloorToInt(x / CellSize);
            int cz = Mathf.FloorToInt(z / CellSize);
            return ((long)cx << 32) ^ (uint)z;
        }
    }
}
