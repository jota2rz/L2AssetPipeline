using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using L2.Gameplay.Maps;
using L2.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace L2.Editor.Maps
{
    /// <summary>
    /// Builds editable Unity scenes from P1.8 map <c>*.scene.json</c> + GLB meshes.
    /// Hierarchy mirrors UnrealEd actors: StaticMeshes / Brushes (metadata) / BSP (Level Model) / Terrain.
    /// </summary>
    public static class MapSceneBuilder
    {
        public const string MapsArtRoot = "Assets/_Project/Art/Maps";
        public const string ScenesOutputRoot = "Assets/_Project/Scenes/Maps";

        public static readonly string[] TalkingIslandTiles =
        {
            "16_24",
            "16_25",
            "17_24",
            "17_25",
        };

        public sealed class BuildReport
        {
            public string MapName;
            public string ScenePath;
            public int ActorsPlaced;
            public int ActorsMissingMesh;
            public int BrushesPlaced;
            public int BrushesSkipped;
            public int BspPlaced;
            public int SkyPlaced;
            public int ZonesPlaced;
            public int TerrainPlaced;
            public int SkinsApplied;
            public int SkinsMissingTexture;
            public int SkinsSlotOutOfRange;
            public bool Success;
            public string Message;
        }

        // UE2 EPolyFlags — match Gawric L2BrushBuilder skip set.
        private const uint PfInvisible = 0x00000001;
        private const uint PfNotSolid = 0x00000008;

        /// <summary>
        /// Batch entry for Unity <c>-executeMethod L2.Editor.Maps.MapSceneBuilder.BuildTalkingIslandScenesBatch</c>.
        /// </summary>
        public static void BuildTalkingIslandScenesBatch()
        {
            var reports = BuildTalkingIslandScenesInternal(showDialog: false);
            int fail = 0;
            foreach (var r in reports)
            {
                if (!r.Success) fail++;
            }

            if (fail > 0)
                throw new InvalidOperationException($"Map scene build failed for {fail} tile(s). See Editor.log.");
        }

        [MenuItem("L2/Maps/Build 18_24 Scene")]
        public static void Build1824SceneMenu()
        {
            BuildNamedMapScene("18_24", showDialog: true);
        }

        [MenuItem("L2/Maps/Bake Lights On Open Scene")]
        public static void BakeLightsOnOpenSceneMenu()
        {
            var scene = EditorSceneManager.GetActiveScene();
            if (!scene.IsValid() || string.IsNullOrEmpty(scene.name))
            {
                EditorUtility.DisplayDialog("L2 Lights", "Open a map scene first.", "OK");
                return;
            }

            string jsonPath = $"{MapsArtRoot}/{scene.name}/{scene.name}.scene.json";
            string abs = ToAbsolutePath(jsonPath);
            if (!File.Exists(abs))
            {
                EditorUtility.DisplayDialog("L2 Lights", $"Missing {jsonPath}", "OK");
                return;
            }

            var sceneData = JsonUtility.FromJson<MapSceneJson>(File.ReadAllText(abs));
            var mapRoot = GameObject.Find($"Map_{scene.name}");
            Transform lightsRoot = mapRoot != null ? mapRoot.transform.Find("Lights") : null;
            if (lightsRoot == null)
            {
                EditorUtility.DisplayDialog("L2 Lights", "Map_*/Lights not found.", "OK");
                return;
            }

            int n = PlaceMapLights(sceneData, lightsRoot);
            EditorSceneManager.SaveOpenScenes();
            EditorUtility.DisplayDialog("L2 Lights", $"Baked {n} light source(s) into {scene.name}.", "OK");
        }

        /// <summary>Batch/MCP entry: rebuild one tile with no cancel dialog.</summary>
        public static void Build1824SceneBatch()
        {
            var report = BuildNamedMapScene("18_24", showDialog: false);
            if (report == null || !report.Success)
                throw new InvalidOperationException(report?.Message ?? "18_24 scene build failed.");
        }

        public static BuildReport BuildNamedMapScene(string tile, bool showDialog)
        {
            string jsonPath = $"{MapsArtRoot}/{tile}/{tile}.scene.json";
            var report = BuildSceneFromJsonAsset(jsonPath, saveAndClose: false);
            AssetDatabase.SaveAssets();
            if (showDialog)
            {
                if (report.Success)
                {
                    EditorUtility.DisplayDialog(
                        "L2 Map Scene Builder",
                        $"Built {report.MapName}\n{report.ScenePath}\nActors: {report.ActorsPlaced} (missing mesh: {report.ActorsMissingMesh})",
                        "OK");
                }
                else
                {
                    EditorUtility.DisplayDialog("L2 Map Scene Builder", report.Message, "OK");
                }
            }

            return report;
        }

        [MenuItem("L2/Maps/Build Talking Island Scenes")]
        public static void BuildTalkingIslandScenesMenu()
        {
            BuildTalkingIslandScenesInternal(showDialog: true);
        }

        /// <summary>
        /// Batch entry for Unity <c>-executeMethod L2.Editor.Maps.MapSceneBuilder.BuildAllMapScenesBatch</c>.
        /// </summary>
        public static void BuildAllMapScenesBatch()
        {
            var reports = BuildAllMapScenesInternal(showDialog: false);
            int fail = 0;
            foreach (var r in reports)
            {
                if (!r.Success) fail++;
            }

            if (fail > 0)
                throw new InvalidOperationException($"Map scene build failed for {fail} tile(s). See Editor.log.");
        }

        [MenuItem("L2/Maps/Build All Map Scenes")]
        public static void BuildAllMapScenesMenu()
        {
            BuildAllMapScenesInternal(showDialog: true);
        }

        private static List<BuildReport> BuildAllMapScenesInternal(bool showDialog)
        {
            string absRoot = ToAbsolutePath(MapsArtRoot);
            var jsonPaths = new List<string>();
            if (Directory.Exists(absRoot))
            {
                foreach (string abs in Directory.GetFiles(absRoot, "*.scene.json", SearchOption.AllDirectories))
                {
                    string asset = abs.Replace('\\', '/');
                    int idx = asset.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                        jsonPaths.Add(asset.Substring(idx));
                }
            }

            jsonPaths.Sort(StringComparer.OrdinalIgnoreCase);

            var reports = new List<BuildReport>();
            foreach (string jsonPath in jsonPaths)
                reports.Add(BuildSceneFromJsonAsset(jsonPath, saveAndClose: true));

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var sb = new StringBuilder();
            sb.AppendLine($"All map scenes ({reports.Count}):");
            int ok = 0;
            foreach (var r in reports)
            {
                sb.AppendLine(
                    $"  {(r.Success ? "OK" : "FAIL")} {r.MapName}: actors={r.ActorsPlaced} missing={r.ActorsMissingMesh} brushes={r.BrushesPlaced} bsp={r.BspPlaced} terrain={r.TerrainPlaced} → {r.ScenePath}");
                if (!string.IsNullOrEmpty(r.Message))
                    sb.AppendLine($"       {r.Message}");
                if (r.Success) ok++;
            }

            sb.AppendLine($"Done: {ok}/{reports.Count} scenes under {ScenesOutputRoot}");
            Debug.Log(sb.ToString());

            if (showDialog)
            {
                EditorUtility.DisplayDialog(
                    "L2 Map Scene Builder",
                    $"{ok}/{reports.Count} map scenes written to:\n{ScenesOutputRoot}",
                    "OK");
            }

            return reports;
        }

        private static List<BuildReport> BuildTalkingIslandScenesInternal(bool showDialog)
        {
            var reports = new List<BuildReport>();
            foreach (string tile in TalkingIslandTiles)
            {
                string jsonPath = $"{MapsArtRoot}/{tile}/{tile}.scene.json";
                reports.Add(BuildSceneFromJsonAsset(jsonPath, saveAndClose: true));
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            var sb = new StringBuilder();
            sb.AppendLine("Talking Island map scenes:");
            int ok = 0;
            foreach (var r in reports)
            {
                sb.AppendLine(
                    $"  {(r.Success ? "OK" : "FAIL")} {r.MapName}: actors={r.ActorsPlaced} missing={r.ActorsMissingMesh} brushes={r.BrushesPlaced} bsp={r.BspPlaced} terrain={r.TerrainPlaced} → {r.ScenePath}");
                if (!string.IsNullOrEmpty(r.Message))
                    sb.AppendLine($"       {r.Message}");
                if (r.Success) ok++;
            }

            sb.AppendLine($"Done: {ok}/{reports.Count} scenes under {ScenesOutputRoot}");
            Debug.Log(sb.ToString());

            if (showDialog)
            {
                EditorUtility.DisplayDialog(
                    "L2 Map Scene Builder",
                    $"{ok}/{reports.Count} Talking Island scenes written to:\n{ScenesOutputRoot}",
                    "OK");
            }

            return reports;
        }

        [MenuItem("L2/Maps/Build Scene From Selected .scene.json")]
        public static void BuildSelectedSceneJsonMenu()
        {
            string path = GetSelectedSceneJsonPath();
            if (string.IsNullOrEmpty(path))
            {
                EditorUtility.DisplayDialog(
                    "L2 Map Scene Builder",
                    "Select a *.scene.json under Assets/_Project/Art/Maps/.",
                    "OK");
                return;
            }

            var report = BuildSceneFromJsonAsset(path, saveAndClose: false);
            AssetDatabase.SaveAssets();
            if (report.Success)
            {
                Debug.Log(
                    $"Map scene built: {report.ScenePath} (actors={report.ActorsPlaced}, missing={report.ActorsMissingMesh}, brushes={report.BrushesPlaced}, bsp={report.BspPlaced})");
                EditorUtility.DisplayDialog(
                    "L2 Map Scene Builder",
                    $"Built {report.MapName}\n{report.ScenePath}\nActors: {report.ActorsPlaced} (missing mesh: {report.ActorsMissingMesh})\nBrushes: {report.BrushesPlaced}",
                    "OK");
            }
            else
            {
                Debug.LogError($"Map scene build failed: {report.Message}");
                EditorUtility.DisplayDialog("L2 Map Scene Builder", report.Message, "OK");
            }
        }

        [MenuItem("L2/Maps/Build Scene From Selected .scene.json", true)]
        private static bool BuildSelectedSceneJsonMenuValidate() =>
            !string.IsNullOrEmpty(GetSelectedSceneJsonPath());

        public static BuildReport BuildSceneFromJsonAsset(string sceneJsonAssetPath, bool saveAndClose)
        {
            var report = new BuildReport
            {
                ScenePath = "",
                MapName = Path.GetFileNameWithoutExtension(sceneJsonAssetPath),
            };

            if (string.IsNullOrEmpty(sceneJsonAssetPath) || !sceneJsonAssetPath.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase))
            {
                report.Message = "Expected a *.scene.json asset path.";
                return report;
            }

            string absJson = ToAbsolutePath(sceneJsonAssetPath);
            if (!File.Exists(absJson))
            {
                report.Message = $"File not found: {sceneJsonAssetPath}";
                return report;
            }

            MapSceneJson sceneData;
            try
            {
                string json = File.ReadAllText(absJson);
                sceneData = JsonUtility.FromJson<MapSceneJson>(json);
            }
            catch (Exception ex)
            {
                report.Message = $"JSON parse failed: {ex.Message}";
                return report;
            }

            if (sceneData == null)
            {
                report.Message = "JSON parsed to null.";
                return report;
            }

            if (!string.IsNullOrEmpty(sceneData.mapName))
                report.MapName = sceneData.mapName;

            string mapFolderAsset = Path.GetDirectoryName(sceneJsonAssetPath)!.Replace('\\', '/');
            EnsureFolder(ScenesOutputRoot);
            string savePath = $"{ScenesOutputRoot}/{report.MapName}.unity";

            EditorSceneManager.SaveOpenScenes();

            var unityScene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            try
            {
                var root = new GameObject($"Map_{report.MapName}");
                var staticRoot = new GameObject("StaticMeshes");
                staticRoot.transform.SetParent(root.transform, false);
                var brushRoot = new GameObject("Brushes");
                brushRoot.transform.SetParent(root.transform, false);
                var bspRoot = new GameObject("BSP");
                bspRoot.transform.SetParent(root.transform, false);
                var skyRoot = new GameObject("Sky");
                skyRoot.transform.SetParent(root.transform, false);
                var zonesRoot = new GameObject("Zones");
                zonesRoot.transform.SetParent(root.transform, false);
                var terrainRoot = new GameObject("Terrain");
                terrainRoot.transform.SetParent(root.transform, false);
                var lightsRoot = new GameObject("Lights");
                lightsRoot.transform.SetParent(root.transform, false);

                var meshCache = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
                var skinResolver = new MapSkinMaterialResolver();
                int placed = 0;
                int missing = 0;
                int brushesPlaced = 0;
                int brushesSkipped = 0;
                int terrainCount = 0;
                int skyCount = 0;
                int zonesCount = 0;
                int lightsPlaced = 0;

                if (sceneData.staticMeshes != null)
                {
                    foreach (var actor in sceneData.staticMeshes)
                    {
                        if (actor == null) continue;

                        string glbAssetPath = ResolveGlbAssetPath(mapFolderAsset, actor.meshGlb, actor.staticMesh);
                        GameObject prefab = LoadGlbPrefab(glbAssetPath, meshCache);

                        GameObject instance;
                        if (prefab != null)
                        {
                            instance = PrefabUtility.InstantiatePrefab(prefab, staticRoot.transform) as GameObject;
                            if (instance == null)
                            {
                                instance = UnityEngine.Object.Instantiate(prefab, staticRoot.transform);
                            }

                            placed++;
                        }
                        else
                        {
                            instance = GameObject.CreatePrimitive(PrimitiveType.Cube);
                            instance.transform.SetParent(staticRoot.transform, false);
                            instance.transform.localScale = Vector3.one * 0.5f;
                            missing++;
                            var marker = instance.GetComponent<MeshRenderer>();
                            if (marker != null)
                            {
                                var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")
                                                       ?? Shader.Find("Standard"));
                                mat.color = Color.magenta;
                                marker.sharedMaterial = mat;
                            }
                        }

                        // UnrealEd actor ObjectName (e.g. StaticMeshActor731) — not the mesh leaf.
                        ApplyUnrealObjectName(instance, actor.name, "StaticMeshActor");
                        ApplyActorTransform(instance.transform, actor);

                        // P6.0: full UE2 Shader channels on default GLB mats, then skin overrides.
                        skinResolver.ApplyAllChannels(instance);
                        if (actor.skins is { Length: > 0 })
                            skinResolver.ApplySkins(instance, actor.skins);

                        ApplyTexModifyInfo(instance, actor.texModifyInfo);
                        // UE2: opaque BSP/terrain first, then StaticMeshes (FINDINGS.md sky draw order).
                        // Coplanar ceiling (SMA deco vs BSP ground01 underside) needs stable LEqual
                        // win for the later draw — URP same-queue opaque sort flickers.
                        ApplyStaticMeshOpaqueAfterBsp(instance);

                        // UE bHidden: keep hierarchy object for later unhide; start invisible.
                        if (actor.hidden)
                        {
                            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
                                renderer.enabled = false;
                        }
                    }
                }

                // World brush visuals = compiled Level UModel BSP (one mesh under BSP/).
                // Brush actors stay under Brushes/ as metadata-only empties (UnrealEd actor list).
                int bspCount = 0;
                if (!string.IsNullOrEmpty(sceneData.bspMesh))
                {
                    string bspAssetPath = ResolveRelativeAssetPath(mapFolderAsset, sceneData.bspMesh);
                    GameObject bspPrefab = LoadGlbPrefab(bspAssetPath, meshCache);
                    if (bspPrefab != null)
                    {
                        GameObject bspInstance =
                            PrefabUtility.InstantiatePrefab(bspPrefab, bspRoot.transform) as GameObject;
                        if (bspInstance == null)
                        {
                            bspInstance = UnityEngine.Object.Instantiate(bspPrefab, bspRoot.transform);
                        }

                        // UE Level UModel ObjectName (almost always "Model").
                        string modelName = string.IsNullOrWhiteSpace(sceneData.bspModelName)
                            ? "Model"
                            : sceneData.bspModelName;
                        ApplyUnrealObjectName(bspInstance, modelName, "Model");
                        bspInstance.transform.localPosition = Vector3.zero;
                        bspInstance.transform.localRotation = Quaternion.identity;
                        bspInstance.transform.localScale = Vector3.one;
                        // Same exact Package.Material refs as MapGltfWriter `l2MaterialRef`.
                        skinResolver.ApplyAllChannels(bspInstance);
                        // UE2: solid BSP first, then TranslucentDrawList (UnRenderVisibility.cpp).
                        // One Unity renderer with 2k mixed queues lets water (ZWrite=0) sort over terrain.
                        SplitTranslucentBsp(bspInstance);
                        bspCount = 1;
                    }
                    else
                    {
                        Debug.LogWarning(
                            $"[{report.MapName}] Level BSP mesh missing '{bspAssetPath}'");
                    }

                    // Metadata-only Brush actors (CSG inputs) — location markers, no Polys mesh.
                    if (sceneData.brushes != null)
                    {
                        foreach (var brush in sceneData.brushes)
                        {
                            if (brush == null) continue;
                            var marker = new GameObject();
                            marker.transform.SetParent(brushRoot.transform, false);
                            ApplyUnrealObjectName(marker, brush.name, "Brush");
                            if (brush.locationUnity != null)
                                ApplyBrushTransform(marker.transform, brush);
                            brushesPlaced++;
                        }
                    }
                }
                else if (sceneData.brushes != null)
                {
                    // Legacy fallback: older scene.json with per-brush GeometryGlb only.
                    foreach (var brush in sceneData.brushes)
                    {
                        if (brush == null) continue;
                        if ((brush.polyFlags & PfInvisible) != 0 || (brush.polyFlags & PfNotSolid) != 0)
                        {
                            brushesSkipped++;
                            continue;
                        }

                        if (brush.locationUnity == null)
                        {
                            brushesSkipped++;
                            continue;
                        }

                        string glbRel = !string.IsNullOrEmpty(brush.geometryGlb)
                            ? brush.geometryGlb
                            : (!string.IsNullOrEmpty(brush.polys) ? $"Geometry/{brush.polys}.glb" : null);
                        if (string.IsNullOrEmpty(glbRel))
                        {
                            brushesSkipped++;
                            continue;
                        }

                        string glbAssetPath = ResolveRelativeAssetPath(mapFolderAsset, glbRel);
                        GameObject prefab = LoadGlbPrefab(glbAssetPath, meshCache);
                        if (prefab == null)
                        {
                            brushesSkipped++;
                            Debug.LogWarning(
                                $"[{report.MapName}] Brush '{brush.name}' missing GLB '{glbAssetPath}'");
                            continue;
                        }

                        GameObject instance =
                            PrefabUtility.InstantiatePrefab(prefab, brushRoot.transform) as GameObject;
                        if (instance == null)
                        {
                            instance = UnityEngine.Object.Instantiate(prefab, brushRoot.transform);
                        }

                        ApplyUnrealObjectName(instance, brush.name, "Brush");
                        ApplyBrushTransform(instance.transform, brush);
                        brushesPlaced++;
                    }
                }

                // ZoneInfo / SkyZoneInfo / volumes — empties with KillZ for gameplay (no mesh cull).
                Vector3? skyZoneAnchor = null;
                L2ZoneInfoMarker viewZoneFog = null;
                if (sceneData.zones != null)
                {
                    foreach (var zone in sceneData.zones)
                    {
                        if (zone == null) continue;
                        var markerGo = new GameObject();
                        markerGo.transform.SetParent(zonesRoot.transform, false);
                        ApplyUnrealObjectName(markerGo, zone.name, "Zone");
                        if (zone.locationUnity != null)
                            markerGo.transform.position = zone.locationUnity.ToVector3();

                        var marker = markerGo.AddComponent<L2ZoneInfoMarker>();
                        marker.actorClass = zone.actorClass ?? "";
                        marker.zoneName = zone.name ?? "";
                        bool isZoneInfo = !string.IsNullOrEmpty(zone.actorClass)
                            && zone.actorClass.IndexOf("ZoneInfo", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isLevelInfo = !string.IsNullOrEmpty(zone.actorClass)
                            && zone.actorClass.Equals("LevelInfo", StringComparison.OrdinalIgnoreCase);
                        marker.hasKillZ = isZoneInfo;
                        if (isZoneInfo || isLevelInfo)
                        {
                            int sat = Mathf.Clamp(zone.ambientSaturation, 0, 255);
                            marker.ambientColor = L2Ue2LightColor.HsvToRgb(
                                (byte)Mathf.Clamp(zone.ambientHue, 0, 255),
                                (byte)sat,
                                (byte)Mathf.Clamp(zone.ambientBrightness, 0, 255));
                            marker.sunAffect = zone.sunAffect;
                        }

                        if (isZoneInfo)
                        {
                            marker.killZ = zone.killZ;
                            // Missing field → JsonUtility 0; UE default is −10000.
                            if (Mathf.Approximately(marker.killZ, 0f))
                                marker.killZ = -10000f;
                            marker.softKillZ = zone.softKillZ;
                            marker.distanceFog = zone.distanceFog;
                            marker.clearToFogColor = zone.clearToFogColor;
                            marker.distanceFogColor = new Color(
                                zone.distanceFogColorR,
                                zone.distanceFogColorG,
                                zone.distanceFogColorB,
                                1f);
                            marker.distanceFogStart = zone.distanceFogStart > 0f ? zone.distanceFogStart : 3000f;
                            marker.distanceFogEnd = zone.distanceFogEnd > 0f ? zone.distanceFogEnd : 8000f;

                            // Prefer ZoneInfo0 (not SkyZone) for view-zone fog.
                            bool isSkyZone = zone.actorClass.IndexOf("SkyZoneInfo", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!isSkyZone && (viewZoneFog == null || zone.name == "ZoneInfo0"))
                                viewZoneFog = marker;
                        }

                        if (skyZoneAnchor == null
                            && !string.IsNullOrEmpty(zone.actorClass)
                            && zone.actorClass.IndexOf("SkyZoneInfo", StringComparison.OrdinalIgnoreCase) >= 0
                            && zone.locationUnity != null)
                        {
                            skyZoneAnchor = zone.locationUnity.ToVector3();
                        }

                        zonesCount++;
                    }
                }

                // SkyZone backdrop mesh (FakeBackdrop / L2_Skies) — camera-followed shell.
                if (!string.IsNullOrEmpty(sceneData.skyMesh))
                {
                    string skyAssetPath = ResolveRelativeAssetPath(mapFolderAsset, sceneData.skyMesh);
                    GameObject skyPrefab = LoadGlbPrefab(skyAssetPath, meshCache);
                    if (skyPrefab != null)
                    {
                        GameObject skyInstance =
                            PrefabUtility.InstantiatePrefab(skyPrefab, skyRoot.transform) as GameObject;
                        if (skyInstance == null)
                            skyInstance = UnityEngine.Object.Instantiate(skyPrefab, skyRoot.transform);

                        // Parent folder is already named "Sky" and holds L2SkyBackdrop.
                        // Don't name the mesh instance "Sky" too — Hierarchy confusion.
                        ApplyUnrealObjectName(skyInstance, "FakeBackdrop", "FakeBackdrop");
                        skyInstance.transform.localPosition = Vector3.zero;
                        skyInstance.transform.localRotation = Quaternion.identity;
                        skyInstance.transform.localScale = Vector3.one;
                        skinResolver.ApplyAllChannels(skyInstance);

                        var backdrop = skyRoot.AddComponent<L2SkyBackdrop>();
                        if (skyZoneAnchor.HasValue)
                            backdrop.skyZoneAnchorUnity = skyZoneAnchor.Value;

                        backdrop.RebuildGradientDome();
                        backdrop.envJson = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(
                            L2EnvFile.DefaultAssetPath);
                        backdrop.LoadEnv();
                        if (backdrop.envJson != null && !string.IsNullOrEmpty(backdrop.envJson.text))
                        {
                            var envFile = JsonUtility.FromJson<L2EnvFile>(backdrop.envJson.text);
                            if (envFile?.setup != null)
                                backdrop.hourOfDay = envFile.setup.startTime;
                        }

                        backdrop.ConfigureBackdropRenderers();
                        PlaceSkyCelestials(sceneData, skyRoot.transform, backdrop);
                        var skyRend = skyInstance.GetComponentInChildren<Renderer>();
                        backdrop.AutoConfigureFollowFromBounds(skyRend);

                        if (viewZoneFog != null)
                        {
                            backdrop.ApplyDistanceFog(
                                viewZoneFog.distanceFog,
                                viewZoneFog.clearToFogColor,
                                viewZoneFog.distanceFogColor,
                                viewZoneFog.distanceFogStart,
                                viewZoneFog.distanceFogEnd);
                        }

                        skyCount = 1;
                    }
                    else
                    {
                        Debug.LogWarning(
                            $"[{report.MapName}] Sky mesh missing '{skyAssetPath}'");
                    }
                }

                if (sceneData.terrain != null
                    && TryPlaceTerrain(sceneData.terrain, mapFolderAsset, report.MapName, terrainRoot.transform))
                {
                    terrainCount = 1;
                }

                lightsPlaced = PlaceMapLights(sceneData, lightsRoot.transform);

                FrameDefaultCamera(sceneData);

                bool saved = EditorSceneManager.SaveScene(unityScene, savePath);
                if (!saved)
                {
                    report.Message = $"SaveScene failed for {savePath}";
                    return report;
                }

                report.Success = true;
                report.ScenePath = savePath;
                report.ActorsPlaced = placed;
                report.ActorsMissingMesh = missing;
                report.BrushesPlaced = brushesPlaced;
                report.BrushesSkipped = brushesSkipped;
                report.BspPlaced = bspCount;
                report.SkyPlaced = skyCount;
                report.ZonesPlaced = zonesCount;
                report.TerrainPlaced = terrainCount;
                report.SkinsApplied = skinResolver.Applied;
                report.SkinsMissingTexture = skinResolver.MissingTexture;
                report.SkinsSlotOutOfRange = skinResolver.SlotOutOfRange;
                var msgParts = new List<string>();
                if (missing > 0)
                    msgParts.Add($"{missing} actors used magenta placeholders (missing GLB).");
                if (brushesPlaced > 0 || brushesSkipped > 0)
                    msgParts.Add($"brushes placed={brushesPlaced} skipped={brushesSkipped}.");
                if (skyCount > 0)
                    msgParts.Add("sky=1.");
                if (zonesCount > 0)
                    msgParts.Add($"zones={zonesCount}.");
                if (skinResolver.ChannelsApplied > 0)
                    msgParts.Add($"ue2Channels={skinResolver.ChannelsApplied}.");
                if (skinResolver.Applied > 0 || skinResolver.MissingTexture > 0 || skinResolver.SlotOutOfRange > 0)
                {
                    msgParts.Add(
                        $"skins applied={skinResolver.Applied} missingTex={skinResolver.MissingTexture} " +
                        $"slotOob={skinResolver.SlotOutOfRange}.");
                }

                report.Message = string.Join(" ", msgParts);

                if (saveAndClose)
                {
                    // Keep last scene open; intermediate builds can stay loaded until batch ends.
                }
            }
            catch (Exception ex)
            {
                report.Message = ex.ToString();
                report.Success = false;
            }

            return report;
        }

        private static bool TryPlaceTerrain(
            MapTerrainJson terrain,
            string mapFolderAsset,
            string mapName,
            Transform parent)
        {
            if (terrain == null)
                return false;

            string r16Asset = ResolveRelativeAssetPath(mapFolderAsset, terrain.heightmapR16);
            string r16Abs = ToAbsolutePath(r16Asset);
            if (string.IsNullOrEmpty(terrain.heightmapR16) || !File.Exists(r16Abs))
            {
                Debug.LogWarning($"[{mapName}] Terrain meta present but height.r16 missing — re-run map converter.");
                return false;
            }

            int resolution = terrain.heightmapResolution;
            if (resolution <= 0)
            {
                long bytes = new FileInfo(r16Abs).Length;
                resolution = (int)Mathf.Sqrt(bytes / 2f);
            }

            if (resolution < 2)
            {
                Debug.LogWarning($"[{mapName}] Invalid heightmap resolution {resolution}");
                return false;
            }

            byte[] raw = File.ReadAllBytes(r16Abs);
            int expected = resolution * resolution * 2;
            if (raw.Length < expected)
            {
                Debug.LogWarning($"[{mapName}] height.r16 too short ({raw.Length} < {expected})");
                return false;
            }

            // Unity requires 2^n+1. UE G16 is HxH samples (typically 256).
            int hmRes = resolution + 1;
            var heights = new float[hmRes, hmRes];

            // r16 is UE top-down: row y=0 first. Unity heights[y,x] y=terrain Z ← UE Y.
            // FIX-P3-01-18: terrain origin is UE (maxX−SX) = sample Hx−1 after X-flip;
            // flip X so sample 0 matches that corner (UE X decreases as Unity X increases).
            for (int y = 0; y < resolution; y++)
            {
                for (int x = 0; x < resolution; x++)
                {
                    int ueX = resolution - 1 - x;
                    int idx = (y * resolution + ueX) * 2;
                    ushort h = (ushort)(raw[idx] | (raw[idx + 1] << 8));
                    heights[y, x] = h / (float)ushort.MaxValue;
                }
            }

            for (int i = 0; i < hmRes; i++)
            {
                heights[i, resolution] = heights[i, resolution - 1];
                heights[resolution, i] = heights[resolution - 1, i];
            }

            heights[resolution, resolution] = heights[resolution - 1, resolution - 1];

            Vector3 size = terrain.sizeUnityMeters != null
                ? terrain.sizeUnityMeters.ToVector3()
                : new Vector3(326.4f, 194.55f, 326.4f);
            Vector3 pos = terrain.positionUnityMeters != null
                ? terrain.positionUnityMeters.ToVector3()
                : Vector3.zero;

            string terrainDataDir = $"{ScenesOutputRoot}/TerrainData";
            EnsureFolder(terrainDataDir);
            string terrainDataPath = $"{terrainDataDir}/{mapName}.asset";

            // Always recreate — reused TerrainData can keep a stale holes texture.
            var existing = AssetDatabase.LoadAssetAtPath<TerrainData>(terrainDataPath);
            if (existing != null)
                AssetDatabase.DeleteAsset(terrainDataPath);

            var terrainData = new TerrainData();
            AssetDatabase.CreateAsset(terrainData, terrainDataPath);

            terrainData.heightmapResolution = hmRes;
            terrainData.size = size;
            terrainData.SetHeights(0, 0, heights);

            int layerCount = ApplyTerrainLayers(terrain, mapName, terrainDataDir, terrainData);
            // Prefer uncompressed holes — compressed holes textures have been flaky after rebuild.
            terrainData.enableHolesTextureCompression = false;
            int holeCount = ApplyTerrainHoles(
                terrain, mapFolderAsset, mapName, resolution, terrainData, pos, size);

            EditorUtility.SetDirty(terrainData);
            AssetDatabase.SaveAssets();

            GameObject terrainGo = Terrain.CreateTerrainGameObject(terrainData);
            terrainGo.name = string.IsNullOrEmpty(terrain.name) ? mapName : terrain.name;
            terrainGo.transform.SetParent(parent, false);
            terrainGo.transform.position = pos;

            var terrainComp = terrainGo.GetComponent<Terrain>();
            if (terrainComp != null)
            {
                terrainComp.heightmapPixelError = 5f;
                terrainComp.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                // Force GPU refresh of hole map after CreateTerrainGameObject.
                terrainComp.Flush();
            }

            PlaceTerrainHoleDebugMarkers(
                terrain, mapFolderAsset, mapName, resolution, pos, size, terrainGo.transform);

            Debug.Log(
                $"[{mapName}] Terrain placed size={size} pos={pos} hm={hmRes} layers={layerCount} holes={holeCount}");

            PlaceTerrainDecoLayers(terrain, mapFolderAsset, mapName, terrainGo, terrainComp);
            return true;
        }

        /// <summary>
        /// Applies UE2 <c>DecoLayers[]</c> as Unity Terrain detail prototypes (P6.5-01).
        /// Density PNG → detail map; MaxPerQuad clamped to Unity's 16-per-cell; scale is unitless mesh multiply.
        /// </summary>
        private static void PlaceTerrainDecoLayers(
            MapTerrainJson terrain,
            string mapFolderAsset,
            string mapName,
            GameObject terrainGo,
            Terrain terrainComp)
        {
            if (terrain?.decoLayers == null || terrain.decoLayers.Length == 0 || terrainComp == null)
                return;

            var terrainData = terrainComp.terrainData;
            if (terrainData == null)
                return;

            var meshCache = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
            var prototypes = new List<DetailPrototype>();
            var maps = new List<int[,]>();
            int hx = terrain.heightmapResolution > 1 ? terrain.heightmapResolution : 256;
            int detailRes = hx;
            float maxFadeMeters = 50f;

            for (int li = 0; li < terrain.decoLayers.Length; li++)
            {
                var layer = terrain.decoLayers[li];
                if (layer == null || !layer.showOnTerrain)
                    continue;
                if (string.IsNullOrEmpty(layer.densityPng) || string.IsNullOrEmpty(layer.staticMesh))
                    continue;

                string densityAsset = layer.densityPng.StartsWith("Assets/", StringComparison.Ordinal)
                    ? layer.densityPng
                    : ResolveRelativeAssetPath(mapFolderAsset, layer.densityPng);
                var densityTex = AssetDatabase.LoadAssetAtPath<Texture2D>(densityAsset);
                if (densityTex == null)
                {
                    Debug.LogWarning($"[{mapName}] Deco layer {li}: density PNG missing at {densityAsset}");
                    continue;
                }

                string glbPath = ResolveGlbAssetPath(mapFolderAsset, layer.meshGlb, layer.staticMesh);
                GameObject meshPrefab = LoadGlbPrefab(glbPath, meshCache);
                if (meshPrefab == null)
                {
                    Debug.LogWarning($"[{mapName}] Deco layer {li}: mesh missing at {glbPath}");
                    continue;
                }

                Texture2D readable = MakeReadableTexture(densityTex);
                if (readable == null)
                    continue;

                int maxPer = layer.maxPerQuad > 0 ? Mathf.Min(layer.maxPerQuad, 16) : 8;
                float dMul = layer.densityMax > 0.0001f
                    ? (layer.densityMin + layer.densityMax) * 0.5f
                    : (layer.densityMultiplier > 0.0001f ? layer.densityMultiplier : 1f);

                Color32[] pixels = readable.GetPixels32();
                int w = readable.width;
                int h = readable.height;
                var detail = new int[detailRes, detailRes];
                int painted = 0;
                for (int ueY = 0; ueY < detailRes; ueY++)
                {
                    for (int ueX = 0; ueX < detailRes; ueX++)
                    {
                        int px = w <= 1 ? 0 : Mathf.Clamp(ueX * w / hx, 0, w - 1);
                        int py = h <= 1 ? 0 : Mathf.Clamp(ueY * h / hx, 0, h - 1);
                        Color32 c = pixels[py * w + px];
                        float alpha = Mathf.Max(c.a, Mathf.Max(c.r, Mathf.Max(c.g, c.b))) / 255f;
                        float p = Mathf.Clamp01(alpha * dMul);
                        int count = Mathf.RoundToInt(p * maxPer);
                        if (count <= 0)
                            continue;
                        int ux = (detailRes - 1) - ueX;
                        detail[ueY, ux] = count;
                        painted++;
                    }
                }

                if (readable != densityTex)
                    UnityEngine.Object.DestroyImmediate(readable);

                if (painted == 0)
                {
                    Debug.LogWarning($"[{mapName}] Deco layer {li}: density map had no painted texels.");
                    continue;
                }

                float minW = layer.scaleMinX > 0.0001f ? layer.scaleMinX : 1f;
                float maxW = layer.scaleMaxX > 0.0001f ? layer.scaleMaxX : minW;
                float minH = layer.scaleMinY > 0.0001f ? layer.scaleMinY : 1f;
                float maxH = layer.scaleMaxY > 0.0001f ? layer.scaleMaxY : minH;

                var proto = new DetailPrototype
                {
                    prototype = meshPrefab,
                    usePrototypeMesh = true,
                    renderMode = DetailRenderMode.VertexLit,
                    useInstancing = true,
                    minWidth = minW,
                    maxWidth = maxW,
                    minHeight = minH,
                    maxHeight = maxH,
                    noiseSpread = 0.1f,
                    healthyColor = Color.white,
                    dryColor = Color.white,
                };
                prototypes.Add(proto);
                maps.Add(detail);
                if (layer.fadeoutRadius > 0f)
                    maxFadeMeters = Mathf.Max(maxFadeMeters, layer.fadeoutRadius * L2.Core.Coords.UeCoords.UnrealUnitToMeter);

                Debug.Log($"[{mapName}] Deco layer {li}: {meshPrefab.name} paintedCells={painted} maxPer={maxPer}");
            }

            if (prototypes.Count == 0)
                return;

            terrainData.SetDetailResolution(detailRes, 16);
            terrainData.detailPrototypes = prototypes.ToArray();
            for (int i = 0; i < maps.Count; i++)
                terrainData.SetDetailLayer(0, 0, i, maps[i]);

            terrainComp.detailObjectDistance = Mathf.Max(maxFadeMeters, 50f);
            terrainComp.detailObjectDensity = 1f;
            EditorUtility.SetDirty(terrainData);
            Debug.Log($"[{mapName}] Terrain deco: {prototypes.Count} detail layer(s), fade={terrainComp.detailObjectDistance:0}m");
        }

        static Texture2D MakeReadableTexture(Texture2D src)
        {
            if (src == null) return null;
            if (src.isReadable)
                return src;

            var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
            tex.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }

        /// <summary>
        /// Static ALights → UnrealAttenuation vertex/terrain bake (Interlude lightmaps).
        /// <c>bDynamicLight</c> → URP Light with cubic atten in L2 shaders (D3D max 8).
        /// </summary>
        public static int PlaceMapLights(MapSceneJson sceneData, Transform lightsRoot)
        {
            if (sceneData?.lights == null || lightsRoot == null)
                return 0;

            for (int i = lightsRoot.childCount - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(lightsRoot.GetChild(i).gameObject);

            var existingBake = lightsRoot.GetComponent<L2Ue2MapLightBake>();
            if (existingBake != null)
                UnityEngine.Object.DestroyImmediate(existingBake);

            var bakeSources = new List<L2Ue2LightEval.Source>();
            int realtimePlaced = 0;

            for (int i = 0; i < sceneData.lights.Length; i++)
            {
                var src = sceneData.lights[i];
                if (src == null || string.IsNullOrEmpty(src.actorClass))
                    continue;

                string cls = src.actorClass;
                if (cls.IndexOf("NSun", StringComparison.OrdinalIgnoreCase) >= 0
                    || cls.IndexOf("NMoon", StringComparison.OrdinalIgnoreCase) >= 0
                    || cls.IndexOf("NMovableSun", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                bool omittedType = src.lightType == L2Ue2LightColor.LtNone;
                if (src.lightType == L2Ue2LightColor.LtBackdropLight)
                    continue;
                if (src.lightEffect == L2Ue2LightColor.LeSunlight)
                    continue;
                if (omittedType && src.lightBrightness <= 0.01f && src.lightRadius <= 0.01f)
                    continue;

                Vector3 pos = src.locationUnity != null
                    ? src.locationUnity.ToVector3()
                    : Vector3.zero;
                Quaternion rot = L2.Core.Coords.UeCoords.RotatorToUnityQuaternion(
                    src.pitch, src.yaw, src.roll);
                Color c = L2Ue2LightColor.SteadyLightColor(
                    (byte)Mathf.Clamp(src.lightHue, 0, 255),
                    (byte)Mathf.Clamp(src.lightSaturation, 0, 255),
                    src.lightBrightness > 0.01f ? src.lightBrightness : 255f);
                float radius = L2Ue2LightColor.WorldLightRadiusMeters(src.lightRadius);

                // Actor.uc bDynamicLight defaults false. Older JSON wrote true for every
                // LightType≠0 (invented); treat map ALights as bake sources. Honor the flag
                // only when it is the rare explicit UNR true after converter fix — still
                // skip realtime here so 2k lights cannot return. Gameplay spawns dynamics.
                bool realtime = false;

                bakeSources.Add(L2Ue2LightEval.FromMapLight(
                    pos, rot, c, radius, src.lightEffect, src.lightCone, realtime));

                if (!realtime)
                    continue;

                string goName = string.IsNullOrEmpty(src.name) ? $"Light_{i}" : src.name;
                var go = new GameObject(goName);
                go.transform.SetParent(lightsRoot, false);
                go.transform.position = pos;
                go.transform.rotation = rot;

                var light = go.AddComponent<Light>();
                bool isSpot = src.lightEffect == L2Ue2LightColor.LeSpotlight
                              || src.lightEffect == L2Ue2LightColor.LeStaticSpot;
                light.type = isSpot ? LightType.Spot : LightType.Point;
                light.range = radius;
                if (isSpot)
                    light.spotAngle = L2Ue2LightColor.SpotOuterAngleDegrees(src.lightCone);

                float peak = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                if (peak > 0.0001f)
                {
                    light.color = new Color(c.r / peak, c.g / peak, c.b / peak, 1f);
                    light.intensity = L2Ue2LightColor.UrpPunctualIntensity(c);
                }
                else
                {
                    light.color = Color.white;
                    light.intensity = 1f;
                }

                light.shadows = LightShadows.None;
                realtimePlaced++;
            }

            var bake = lightsRoot.gameObject.AddComponent<L2Ue2MapLightBake>();
            bake.sources = bakeSources.ToArray();

            Transform mapRoot = lightsRoot.parent;
            int meshes = MapSceneLightBaker.Bake(mapRoot, bake.sources, sceneData);

            Debug.Log(
                $"[{sceneData.mapName}] Light bake sources={bakeSources.Count} " +
                $"realtime URP={realtimePlaced} meshes={meshes}.");
            return bakeSources.Count;
        }

        private static int ApplyTerrainHoles(
            MapTerrainJson terrain,
            string mapFolderAsset,
            string mapName,
            int heightmapX,
            TerrainData terrainData,
            Vector3 terrainPos,
            Vector3 terrainSize)
        {
            if (string.IsNullOrEmpty(terrain.quadVisibilityI32) || heightmapX < 2)
                return 0;

            string i32Asset = ResolveRelativeAssetPath(mapFolderAsset, terrain.quadVisibilityI32);
            string i32Abs = ToAbsolutePath(i32Asset);
            if (!File.Exists(i32Abs))
            {
                Debug.LogWarning($"[{mapName}] quadVisibility.i32 missing at {i32Asset}");
                return 0;
            }

            byte[] raw = File.ReadAllBytes(i32Abs);
            int dwordCount = raw.Length / 4;
            if (dwordCount <= 0)
                return 0;

            int holesRes = terrainData.heightmapResolution - 1;
            if (holesRes < 1)
                return 0;

            var holes = new bool[holesRes, holesRes];
            for (int z = 0; z < holesRes; z++)
            {
                for (int x = 0; x < holesRes; x++)
                    holes[z, x] = true; // true = surface
            }

            // UE quads are between samples → coords in [0, Hx-2].
            int maxQuad = heightmapX - 1;
            int applied = 0;
            int ueInvisible = 0;
            for (int ueY = 0; ueY < maxQuad; ueY++)
            {
                for (int ueX = 0; ueX < maxQuad; ueX++)
                {
                    int bitIndex = ueX + ueY * heightmapX;
                    int dwordIndex = bitIndex >> 5;
                    if (dwordIndex >= dwordCount)
                        continue;

                    int dword = BitConverter.ToInt32(raw, dwordIndex * 4);
                    bool surface = (dword & (1 << (bitIndex & 0x1f))) != 0;
                    if (surface)
                        continue;

                    ueInvisible++;

                    // One cell per UE quad (matches height X-flip geometry).
                    int hx = (heightmapX - 2) - ueX;
                    int hy = ueY;
                    if (hx < 0 || hy < 0 || hx >= holesRes || hy >= holesRes)
                        continue;
                    if (!holes[hy, hx])
                        continue;
                    holes[hy, hx] = false;
                    applied++;
                }
            }

            if (applied == 0 && terrain.invisibleQuadCount <= 0 && ueInvisible == 0)
                return 0;

            terrainData.SetHoles(0, 0, holes);

            if (applied > 0)
            {
                Debug.Log(
                    $"[{mapName}] Terrain holes applied: {applied} cell(s) " +
                    $"(UE invisible={ueInvisible}, meta={terrain.invisibleQuadCount}); " +
                    $"pos={terrainPos} size={terrainSize}");
            }
            else if (ueInvisible > 0 || terrain.invisibleQuadCount > 0)
            {
                Debug.LogWarning(
                    $"[{mapName}] Terrain had {ueInvisible} invisible UE quad(s) but 0 Unity hole cells mapped");
            }

            return applied;
        }

        /// <summary>
        /// Empty markers at UE invisible-quad centers (after X-mirror) so Scene view can confirm
        /// aperture alignment vs StaticMeshActor1484 without guessing hole indices.
        /// </summary>
        private static void PlaceTerrainHoleDebugMarkers(
            MapTerrainJson terrain,
            string mapFolderAsset,
            string mapName,
            int heightmapX,
            Vector3 terrainPos,
            Vector3 terrainSize,
            Transform terrainGo)
        {
            if (terrain.invisibleQuadCount <= 0
                || string.IsNullOrEmpty(terrain.quadVisibilityI32)
                || terrain.locationUe == null
                || terrain.terrainScaleUe == null
                || heightmapX < 2)
                return;

            string i32Asset = ResolveRelativeAssetPath(mapFolderAsset, terrain.quadVisibilityI32);
            string i32Abs = ToAbsolutePath(i32Asset);
            if (!File.Exists(i32Abs))
                return;

            byte[] raw = File.ReadAllBytes(i32Abs);
            int dwordCount = raw.Length / 4;
            float locX = terrain.locationUe.x;
            float locY = terrain.locationUe.y;
            float locZ = terrain.locationUe.z;
            float scx = terrain.terrainScaleUe.x;
            float scy = terrain.terrainScaleUe.y;

            var root = new GameObject("_TerrainHoleDebug");
            root.transform.SetParent(terrainGo, false);

            int maxQuad = heightmapX - 1;
            int n = 0;
            for (int ueY = 0; ueY < maxQuad; ueY++)
            {
                for (int ueX = 0; ueX < maxQuad; ueX++)
                {
                    int bitIndex = ueX + ueY * heightmapX;
                    int dwordIndex = bitIndex >> 5;
                    if (dwordIndex >= dwordCount)
                        continue;
                    int dword = BitConverter.ToInt32(raw, dwordIndex * 4);
                    if ((dword & (1 << (bitIndex & 0x1f))) != 0)
                        continue;

                    float ueXc = locX + (ueX + 0.5f - heightmapX * 0.5f) * scx;
                    float ueYc = locY + (ueY + 0.5f - heightmapX * 0.5f) * scy;
                    // Approximate surface Z from mid-height so markers aren't at height-0.
                    float ueZc = locZ;
                    Vector3 unity = L2.Core.Coords.UeCoords.PositionToUnityMeters(ueXc, ueYc, ueZc);

                    int hx = (heightmapX - 2) - ueX;
                    var marker = new GameObject($"hole_ue_{ueX}_{ueY}_hx_{hx}_{ueY}");
                    marker.transform.SetParent(root.transform, false);
                    marker.transform.position = unity;
                    n++;
                }
            }

            if (n > 0)
                Debug.Log($"[{mapName}] Terrain hole debug markers: {n} under {root.name} (terrainPos={terrainPos} size={terrainSize})");
        }

        /// <summary>
        /// Assign diffuse layers + alphamap weights (UE back-to-front remaining-weight blend).
        /// </summary>
        private static int ApplyTerrainLayers(
            MapTerrainJson terrain,
            string mapName,
            string terrainDataDir,
            TerrainData terrainData)
        {
            if (terrain.layers == null || terrain.layers.Length == 0)
                return 0;

            const float uvTileMeters = 5f;
            var layers = new List<TerrainLayer>();
            var alphaTex = new List<Texture2D>();

            for (int i = 0; i < terrain.layers.Length; i++)
            {
                var src = terrain.layers[i];
                if (src == null || string.IsNullOrEmpty(src.diffusePng))
                    continue;

                string diffusePath = FindTextureAsset(src.diffusePng);
                Texture2D diffuse = !string.IsNullOrEmpty(diffusePath)
                    ? AssetDatabase.LoadAssetAtPath<Texture2D>(diffusePath)
                    : null;
                if (diffuse == null)
                {
                    Debug.LogWarning($"[{mapName}] Missing terrain diffuse: {src.diffusePng}");
                    continue;
                }

                Texture2D alpha = null;
                if (!string.IsNullOrEmpty(src.alphaPng))
                {
                    string alphaPath = FindTextureAsset(src.alphaPng);
                    if (!string.IsNullOrEmpty(alphaPath))
                    {
                        alpha = LoadTextureReadable(alphaPath);
                        if (alpha != null)
                            alpha = FlipTextureVertically(alpha);
                    }
                }

                var tl = new TerrainLayer
                {
                    diffuseTexture = diffuse,
                    metallic = 0f,
                    specular = Color.black,
                    smoothness = 0f,
                    tileOffset = Vector2.zero,
                    tileSize = new Vector2(
                        Mathf.Max(0.01f, src.uScale) * uvTileMeters,
                        Mathf.Max(0.01f, src.vScale) * uvTileMeters),
                };

                string layerAsset = $"{terrainDataDir}/{mapName}_layer_{layers.Count}_{diffuse.name}.asset";
                var existing = AssetDatabase.LoadAssetAtPath<TerrainLayer>(layerAsset);
                if (existing != null)
                {
                    EditorUtility.CopySerialized(tl, existing);
                    tl = existing;
                }
                else
                {
                    AssetDatabase.CreateAsset(tl, layerAsset);
                }

                layers.Add(tl);
                alphaTex.Add(alpha);
            }

            if (layers.Count == 0)
                return 0;

            terrainData.terrainLayers = layers.ToArray();

            int alphaRes = 256;
            foreach (var a in alphaTex)
            {
                if (a != null)
                    alphaRes = Mathf.Max(alphaRes, Mathf.Max(a.width, a.height));
            }

            // Clamp to Unity-friendly power-of-two.
            alphaRes = Mathf.ClosestPowerOfTwo(alphaRes);
            alphaRes = Mathf.Clamp(alphaRes, 32, 1024);
            terrainData.alphamapResolution = alphaRes;
            terrainData.baseMapResolution = alphaRes;

            float[,,] map = new float[alphaRes, alphaRes, layers.Count];
            float uvMul = resolutionSafeMul(alphaRes);

            for (int y = 0; y < alphaRes; y++)
            {
                for (int x = 0; x < alphaRes; x++)
                {
                    // Flip U for FIX-P3-01-18 (terrain origin = UE max-X).
                    float u = (alphaRes - 1 - x) / (float)alphaRes;
                    float v = y / (float)alphaRes;
                    float remaining = 1f;

                    for (int i = layers.Count - 1; i >= 0; i--)
                    {
                        float weight = 0f;
                        if (alphaTex[i] != null)
                        {
                            float mask = alphaTex[i].GetPixelBilinear(u * uvMul, v * uvMul).grayscale;
                            weight = Mathf.Min(mask, remaining);
                        }
                        else if (i == 0)
                        {
                            weight = remaining;
                        }

                        map[y, x, i] = weight;
                        remaining = Mathf.Max(0f, remaining - weight);
                    }

                    if (remaining > 0.0001f)
                        map[y, x, 0] += remaining;
                }
            }

            terrainData.SetAlphamaps(0, 0, map);
            return layers.Count;

            static float resolutionSafeMul(int res) => res > 1 ? (res - 1f) / res : 1f;
        }

        private static string FindTextureAsset(string preferredPath)
        {
            if (string.IsNullOrEmpty(preferredPath))
                return null;

            preferredPath = preferredPath.Replace('\\', '/');
            if (File.Exists(ToAbsolutePath(preferredPath)))
                return preferredPath;

            // Case-insensitive package folder search under Art/Textures.
            string fileName = Path.GetFileName(preferredPath);
            string texturesRoot = ToAbsolutePath("Assets/_Project/Art/Textures");
            if (!Directory.Exists(texturesRoot))
                return null;

            foreach (string file in Directory.EnumerateFiles(texturesRoot, fileName, SearchOption.AllDirectories))
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.GetRelativePath(projectRoot, file).Replace('\\', '/');
            }

            return null;
        }

        private static Texture2D LoadTextureReadable(string assetPath)
        {
            string abs = ToAbsolutePath(assetPath);
            if (!File.Exists(abs))
                return null;

            // Load PNG bytes directly so we don't depend on importer isReadable.
            byte[] bytes = File.ReadAllBytes(abs);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(bytes))
            {
                UnityEngine.Object.DestroyImmediate(tex);
                return null;
            }

            return tex;
        }

        private static Texture2D FlipTextureVertically(Texture2D src)
        {
            int w = src.width;
            int h = src.height;
            var flipped = new Texture2D(w, h, src.format, false);
            Color[] pixels = src.GetPixels();
            var outPixels = new Color[pixels.Length];
            for (int y = 0; y < h; y++)
            {
                int srcRow = (h - 1 - y) * w;
                int dstRow = y * w;
                Array.Copy(pixels, srcRow, outPixels, dstRow, w);
            }

            flipped.SetPixels(outPixels);
            flipped.Apply(false, false);
            UnityEngine.Object.DestroyImmediate(src);
            return flipped;
        }

        /// <summary>
        /// L2 <c>TextureModifyinfo</c>: TwoSide → double-sided; AlphaBlend → URP transparent;
        /// Color tint when UseModify and not white.
        /// </summary>
        private static void ApplyTexModifyInfo(GameObject instance, MapTexModifyJson info)
        {
            if (info == null || instance == null)
                return;
            if (!info.useModify && !info.twoSide && !info.alphaBlend)
                return;

            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                var shared = renderer.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;

                var instanced = new Material[shared.Length];
                for (int i = 0; i < shared.Length; i++)
                {
                    Material src = shared[i];
                    if (src == null)
                    {
                        instanced[i] = null;
                        continue;
                    }

                    var mat = new Material(src);
                    if (info.twoSide)
                        mat.doubleSidedGI = true;
                    if (info.twoSide && mat.HasProperty("_Cull"))
                        mat.SetFloat("_Cull", 0f); // Cull Off
                    if (info.alphaBlend)
                    {
                        mat.SetFloat("_Surface", 1f); // Transparent
                        mat.SetOverrideTag("RenderType", "Transparent");
                        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                        if (mat.HasProperty("_AlphaClip"))
                            mat.SetFloat("_AlphaClip", 0f);
                    }

                    if (info.useModify
                        && (info.colorR != 255 || info.colorG != 255 || info.colorB != 255 || info.colorA != 255))
                    {
                        var tint = new Color32(info.colorR, info.colorG, info.colorB, info.colorA);
                        if (mat.HasProperty("_BaseColor"))
                            mat.SetColor("_BaseColor", tint);
                        else if (mat.HasProperty("_Color"))
                            mat.SetColor("_Color", tint);
                    }

                    instanced[i] = mat;
                }

                renderer.sharedMaterials = instanced;
            }
        }

        /// <summary>
        /// Opaque StaticMeshes after Level BSP at equal/near-equal depth.
        /// <list type="bullet">
        /// <item>Queue Geometry+1 / AlphaTest+1 — UE BSP→actor order; LEqual later wins when Z matches.</item>
        /// <item><c>_ZBias=-1</c> Offset — separate glTF converts leave coplanar faces near-equal, not
        /// bit-identical (TI ceiling: SMA deco vs BSP ground01). Same lever as sky Haze/Cloud.</item>
        /// </list>
        /// Stock URP Lit has no Offset; swap those opaques to <c>L2/Ue2VertexColorLit</c> (white COLOR ok).
        /// Idempotent. Transparent / env overlays unchanged.
        /// </summary>
        private static void ApplyStaticMeshOpaqueAfterBsp(GameObject instance)
        {
            if (instance == null) return;
            const int geometry = (int)UnityEngine.Rendering.RenderQueue.Geometry;
            const int alphaTest = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            const int transparent = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            var vcLit = Shader.Find(L2.Rendering.Ue2UrpMaterialApplicator.VertexColorLitShaderName);
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (L2.Editor.Rendering.Ue2EnvOverlaySync.IsOverlayRenderer(renderer))
                    continue;
                var mats = renderer.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    if (m.renderQueue >= transparent) continue;
                    if (L2.Rendering.Ue2UrpMaterialApplicator.IsEnvAddMaterial(m)) continue;

                    // Remember masked vs opaque before shader swap (Lit default resets queue).
                    bool masked = (m.HasProperty("_AlphaClip") && m.GetFloat("_AlphaClip") > 0.5f)
                                  || m.IsKeywordEnabled("_ALPHATEST_ON")
                                  || m.renderQueue >= alphaTest;

                    if (vcLit != null && m.shader != null
                        && m.shader != vcLit
                        && m.shader.name.IndexOf("Lit", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        m.shader = vcLit;
                        changed = true;
                    }

                    // Offset only on solid opaques (ceiling coplanar). Masked foliage keeps
                    // unbiased depth — ZBias on leaves made DistanceFog look like punch-through.
                    float wantBias = masked ? 0f : -1f;
                    if (m.HasProperty("_ZBias") && !Mathf.Approximately(m.GetFloat("_ZBias"), wantBias))
                    {
                        m.SetFloat("_ZBias", wantBias);
                        changed = true;
                    }

                    int want = masked ? alphaTest + 1 : geometry + 1;
                    if (m.renderQueue != want)
                    {
                        m.renderQueue = want;
                        changed = true;
                    }
                }
                if (changed)
                    renderer.sharedMaterials = mats;
            }
        }

        private static void ApplyActorTransform(Transform t, MapStaticMeshJson actor)
        {
            Vector3 pos = actor.locationUnity != null
                ? actor.locationUnity.ToVector3()
                : Vector3.zero;
            t.position = pos;

            // Prefer raw UE rotator ints — prebaked euler was gawric-axis and wrong for our meters basis.
            t.rotation = L2.Core.Coords.UeCoords.RotatorToUnityQuaternion(actor.pitch, actor.yaw, actor.roll);

            // UE: final scale = DrawScale * DrawScale3D (both default to 1).
            float uniform = actor.drawScale > 0.0001f ? actor.drawScale : 1f;
            if (actor.drawScale3D != null
                && (Mathf.Abs(actor.drawScale3D.x) > 0.0001f
                    || Mathf.Abs(actor.drawScale3D.y) > 0.0001f
                    || Mathf.Abs(actor.drawScale3D.z) > 0.0001f))
            {
                // DrawScale3D is UE (X,Y,Z); after (−X,Z,Y) → Unity (X,Z,Y) scale components.
                t.localScale = new Vector3(
                    uniform * actor.drawScale3D.x,
                    uniform * actor.drawScale3D.z,
                    uniform * actor.drawScale3D.y);
            }
            else
            {
                t.localScale = Vector3.one * uniform;
            }
        }

        /// <summary>
        /// Hierarchy name = UnrealEd package ObjectName (strip Unity "(Clone)" noise).
        /// </summary>
        private static void ApplyUnrealObjectName(GameObject go, string unrealName, string fallback)
        {
            string name = string.IsNullOrWhiteSpace(unrealName) ? fallback : unrealName.Trim();
            if (name.EndsWith("(Clone)", StringComparison.Ordinal))
                name = name[..^"(Clone)".Length].TrimEnd();
            go.name = name;
        }

        /// <summary>
        /// Gawric: <c>ConvertPos(Location) - ConvertPos(PrePivot)</c>. Brush Polys verts are
        /// model-local; PrePivot shifts the mesh so Location is the brush origin.
        /// </summary>
        private static void ApplyBrushTransform(Transform t, MapBrushJson brush)
        {
            Vector3 loc = brush.locationUnity != null
                ? brush.locationUnity.ToVector3()
                : Vector3.zero;

            Vector3 prePivot = Vector3.zero;
            if (brush.prePivotUe != null)
            {
                prePivot = L2.Core.Coords.UeCoords.PositionToUnityMeters(
                    brush.prePivotUe.x, brush.prePivotUe.y, brush.prePivotUe.z);
            }

            t.position = loc - prePivot;
            t.rotation = Quaternion.identity;
            t.localScale = Vector3.one;
        }

        /// <summary>
        /// Place <c>NSun</c> / <c>NMoon</c> DT_Sun billboards under the sky root.
        /// Props from scene.json when present; else authored TI values
        /// (NSun0 Radius=350, NMoon0 Radius=245 — 18_24.unr ActorPropDump).
        /// The moon has no Tick: it stays at Location − SkyZoneInfo.Location.
        /// </summary>
        private static void PlaceSkyCelestials(MapSceneJson sceneData, Transform skyRoot, L2SkyBackdrop backdrop)
        {
            if (sceneData?.lights == null || skyRoot == null || backdrop == null)
                return;

            Texture2D sunTex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                "Assets/_Project/Art/Textures/l2_skies/Sun01.png");
            // NMoon0.Skins = L2_Skies.moon.moon (UNR dump) — not Default_Moon.
            Texture2D moonTex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                "Assets/_Project/Art/Textures/l2_skies/moon.png");
            if (moonTex == null)
                moonTex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    "Assets/_Project/Art/Textures/l2_skies/Default_Moon.png");

            int placed = 0;
            for (int i = 0; i < sceneData.lights.Length; i++)
            {
                var light = sceneData.lights[i];
                if (light == null || string.IsNullOrEmpty(light.actorClass))
                    continue;

                bool isSun = light.actorClass.IndexOf("NSun", StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(light.actorClass, "Sun", StringComparison.OrdinalIgnoreCase);
                bool isMoon = light.actorClass.IndexOf("NMoon", StringComparison.OrdinalIgnoreCase) >= 0
                    || string.Equals(light.actorClass, "Moon", StringComparison.OrdinalIgnoreCase);
                if (!isSun && !isMoon)
                    continue;

                string goName = string.IsNullOrEmpty(light.name)
                    ? (isSun ? "NSun" : "NMoon")
                    : light.name;
                var existing = skyRoot.Find(goName);
                if (existing != null)
                    UnityEngine.Object.DestroyImmediate(existing.gameObject);

                var go = new GameObject(goName);
                go.transform.SetParent(skyRoot, false);
                var celestial = go.AddComponent<L2SkyCelestial>();
                celestial.kind = isSun ? L2SkyCelestial.Kind.Sun : L2SkyCelestial.Kind.Moon;
                celestial.sky = backdrop;
                // Older scene.json exports carry the NSun.uc default 32768 instead of
                // the authored map Radius (TI: sun 350 / moon 245) — clamp to authored.
                float radius = light.radius;
                if (radius <= 1f || radius >= L2SkyCelestial.DefaultRadiusUeCm)
                    radius = isSun ? L2SkyCelestial.TiSunRadiusUeCm : L2SkyCelestial.TiMoonRadiusUeCm;
                celestial.radiusUeCm = radius;
                celestial.actorScale = light.celestialScale > 0f ? light.celestialScale : 1f;
                // NMoon never ticks — static at authored Location − SkyZoneInfo.Location.
                if (isMoon && light.locationUnity != null)
                    celestial.staticOffsetUnity =
                        light.locationUnity.ToVector3() - backdrop.skyZoneAnchorUnity;
                Texture2D tex = isSun ? sunTex : moonTex;
                // Both are FinalBlend FB_Brighten (SRCALPHA/ONE) on the celestial shader.
                celestial.EnsureMesh(tex, additive: true);
                placed++;
            }

            backdrop.RefreshCelestialCache();
            if (placed > 0)
                Debug.Log($"[{sceneData.mapName}] Placed {placed} sky celestial(s) (NSun/NMoon).");
        }

        static void FrameDefaultCamera(MapSceneJson sceneData)
        {
            Vector3 lookAt = sceneData.originUnityMeters != null
                ? sceneData.originUnityMeters.ToVector3()
                : Vector3.zero;

            if (sceneData.staticMeshes is { Length: > 0 }
                && sceneData.staticMeshes[0]?.locationUnity != null)
            {
                // Prefer first actor cluster for TI village tiles (origin can be far from content).
                lookAt = sceneData.staticMeshes[0].locationUnity.ToVector3();
            }

            var cam = Camera.main;
            if (cam == null)
                return;

            cam.transform.position = lookAt + new Vector3(40f, 60f, -40f);
            cam.transform.LookAt(lookAt);

            // Solid clear under sky-shell silhouette (UT2 UnRenderVisibility clear /
            // DistanceFogColor). Sky materials draw via L2SkyBackdrop — no Unity skybox.
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = L2.Gameplay.Maps.L2SkyBackdrop.SkyBackgroundBlue;
            if (cam.nearClipPlane > L2.Gameplay.Maps.L2SkyBackdrop.UeNearClipMeters)
                cam.nearClipPlane = L2.Gameplay.Maps.L2SkyBackdrop.UeNearClipMeters;
        }

        /// <summary>
        /// UE2 draws solid BSP, then <c>TranslucentDrawList</c> (<c>UnRenderVisibility.cpp</c>).
        /// WaterShader* is OB_Normal+Opacity, ZWrite=0, ZTest on (<c>FUN_1000ae10</c>).
        /// Keeping those submeshes on the same MeshRenderer as opaque BSP lets URP sort the
        /// whole bounds as transparent — water draws over terrain that is closer in Z.
        /// </summary>
        public static void SplitTranslucentBsp(GameObject bspInstance)
        {
            if (bspInstance == null)
                return;

            var mf = bspInstance.GetComponentInChildren<MeshFilter>();
            var mr = mf != null ? mf.GetComponent<MeshRenderer>() : null;
            if (mf == null || mr == null || mf.sharedMesh == null)
                return;

            var mesh = mf.sharedMesh;
            var mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0)
                return;

            var transIdx = new List<int>();
            for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
            {
                if (IsTranslucentBspMaterial(mats[i]))
                    transIdx.Add(i);
            }

            if (transIdx.Count == 0)
                return;

            // Rebuild: drop a previous split child so we don't stack duplicates.
            var parent = mf.transform.parent;
            if (parent != null)
            {
                Transform old = parent.Find(bspInstance.name + "_Translucent");
                if (old != null)
                    UnityEngine.Object.DestroyImmediate(old.gameObject);
            }

            var combine = new CombineInstance[transIdx.Count];
            var transMats = new Material[transIdx.Count];
            for (int i = 0; i < transIdx.Count; i++)
            {
                // ExtractSubMesh drops unused BSP verts so bounds match water only
                // (CombineMeshes kept the full 18k vertex buffer → huge false AABB).
                combine[i] = new CombineInstance
                {
                    mesh = ExtractSubMesh(mesh, transIdx[i]),
                    subMeshIndex = 0,
                    transform = Matrix4x4.identity,
                };
                transMats[i] = mats[transIdx[i]];
            }

            var transMesh = new Mesh { name = mesh.name + "_Translucent", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            transMesh.CombineMeshes(combine, mergeSubMeshes: false, useMatrices: false, hasLightmapData: false);
            transMesh.RecalculateBounds();

            var go = new GameObject(bspInstance.name + "_Translucent");
            go.transform.SetParent(mf.transform.parent, false);
            go.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
            go.transform.localScale = mf.transform.localScale;

            var nMf = go.AddComponent<MeshFilter>();
            nMf.sharedMesh = transMesh;
            var nMr = go.AddComponent<MeshRenderer>();
            var opacitySh = Shader.Find("L2/Ue2Opacity");
            if (opacitySh != null)
            {
                for (int i = 0; i < transMats.Length; i++)
                {
                    if (transMats[i] == null)
                        continue;
                    var copy = new Material(transMats[i]) { shader = opacitySh };
                    copy.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                    // Material(src) copies URP Lit keywords; Ue2Opacity only needs SRCALPHA.
                    // Keep _ALPHATEST_ON — Interlude Opacity sets AlphaTest (AlphaRef often 0).
                    copy.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    copy.SetShaderPassEnabled("DepthOnly", false);
                    copy.SetShaderPassEnabled("DepthNormals", false);
                    copy.SetShaderPassEnabled("SHADOWCASTER", false);
                    transMats[i] = copy;
                }
            }

            nMr.sharedMaterials = transMats;
            nMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            nMr.receiveShadows = mr.receiveShadows;
            nMr.lightProbeUsage = mr.lightProbeUsage;

            var skip = Shader.Find("L2/Ue2EnvInvisible");
            if (skip != null)
            {
                var skipMat = new Material(skip) { name = "BspTranslucentMoved" };
                var solid = (Material[])mats.Clone();
                for (int i = 0; i < transIdx.Count; i++)
                    solid[transIdx[i]] = skipMat;
                mr.sharedMaterials = solid;
            }
        }

        static bool IsTranslucentBspMaterial(Material mat)
        {
            if (mat == null)
                return false;
            if (mat.renderQueue >= (int)UnityEngine.Rendering.RenderQueue.Transparent)
                return true;
            if (mat.HasProperty("_Surface") && mat.GetFloat("_Surface") > 0.5f)
                return true;
            string n = mat.name ?? string.Empty;
            // Authored water shaders only — do not match arbitrary substrings.
            return n.IndexOf("WaterShader", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("WaterSurface", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("eva_effect_water", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Copy one submesh with remapped verts so the AABB is the water sheet, not Level BSP.
        /// </summary>
        static Mesh ExtractSubMesh(Mesh source, int subMeshIndex)
        {
            var dst = new Mesh
            {
                name = source.name + "_sub" + subMeshIndex,
                indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
            };
            int[] indices = source.GetIndices(subMeshIndex);
            Vector3[] srcV = source.vertices;
            Vector3[] srcN = source.normals;
            Vector2[] srcUv = source.uv;
            var remap = new Dictionary<int, int>(indices.Length / 2);
            var verts = new List<Vector3>(indices.Length);
            var norms = new List<Vector3>(indices.Length);
            var uvs = new List<Vector2>(indices.Length);
            var newIdx = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                int old = indices[i];
                if (!remap.TryGetValue(old, out int ni))
                {
                    ni = verts.Count;
                    remap[old] = ni;
                    verts.Add(srcV[old]);
                    norms.Add(srcN != null && old < srcN.Length ? srcN[old] : Vector3.up);
                    uvs.Add(srcUv != null && old < srcUv.Length ? srcUv[old] : Vector2.zero);
                }

                newIdx[i] = ni;
            }

            dst.SetVertices(verts);
            dst.SetNormals(norms);
            dst.SetUVs(0, uvs);
            dst.SetTriangles(newIdx, 0, true);
            dst.RecalculateBounds();
            return dst;
        }

        private static GameObject LoadGlbPrefab(string assetPath, Dictionary<string, GameObject> cache)
        {
            if (string.IsNullOrEmpty(assetPath))
                return null;

            assetPath = assetPath.Replace('\\', '/');
            if (cache.TryGetValue(assetPath, out GameObject cached))
                return cached;

            if (!File.Exists(ToAbsolutePath(assetPath)))
            {
                cache[assetPath] = null;
                return null;
            }

            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            cache[assetPath] = go;
            return go;
        }

        /// <summary>
        /// Prefer explicit meshGlb; fall back to StaticMeshes/&lt;pkg&gt;/&lt;mesh&gt;.glb from dotted staticMesh path.
        /// </summary>
        private static string ResolveGlbAssetPath(string mapFolderAsset, string meshGlb, string staticMesh)
        {
            if (!string.IsNullOrEmpty(meshGlb))
            {
                string resolved = ResolveRelativeAssetPath(mapFolderAsset, meshGlb);
                if (File.Exists(ToAbsolutePath(resolved)))
                    return resolved;
            }

            if (string.IsNullOrEmpty(staticMesh))
                return null;

            string[] parts = staticMesh.Split('.');
            if (parts.Length < 2)
                return null;

            string pkg = parts[0];
            string mesh = parts[^1];
            return $"Assets/_Project/Art/StaticMeshes/{pkg}/{mesh}.glb";
        }

        private static string ResolveRelativeAssetPath(string mapFolderAsset, string relative)
        {
            if (string.IsNullOrEmpty(relative))
                return null;

            relative = relative.Replace('\\', '/');
            if (relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return relative;

            string combined = Path.GetFullPath(Path.Combine(ToAbsolutePath(mapFolderAsset), relative));
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string rel = Path.GetRelativePath(projectRoot, combined).Replace('\\', '/');
            return rel;
        }

        private static string ToAbsolutePath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return assetPath;

            assetPath = assetPath.Replace('\\', '/');
            if (assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            }

            return Path.GetFullPath(assetPath);
        }

        private static void EnsureFolder(string assetFolder)
        {
            assetFolder = assetFolder.Replace('\\', '/');
            if (AssetDatabase.IsValidFolder(assetFolder))
                return;

            string[] parts = assetFolder.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        private static string GetSelectedSceneJsonPath()
        {
            foreach (var obj in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(obj);
                if (!string.IsNullOrEmpty(path)
                    && path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase))
                    return path.Replace('\\', '/');
            }

            return null;
        }
    }
}
