using System.Globalization;
using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// Converts Interlude .unr maps to scene JSON + brush/BSP GLB under Art/Maps.
/// </summary>
public sealed class MapConverter
{
    /// <summary>Default Talking Island verification tiles (match gawric fixtures).</summary>
    public static readonly string[] TalkingIslandTiles = ["16_24", "16_25", "17_24", "17_25"];

    public MapConvertResult Convert(MapConvertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string inputPath = Path.GetFullPath(request.InputPath);
        string outputPath = Path.GetFullPath(request.OutputPath);

        if (!File.Exists(inputPath) && !Directory.Exists(inputPath))
            return MapConvertResult.Fail(inputPath, outputPath, "Input path not found.");

        try
        {
            if (File.Exists(inputPath))
            {
                var one = ConvertUnr(inputPath, outputPath, request.Overwrite);
                return one.Success
                    ? MapConvertResult.Ok(inputPath, outputPath, one.Message,
                        1, 0, 0, one.StaticMeshActors, one.BrushActors, one.PolysMeshes, one.SkinOverrides)
                    : MapConvertResult.Fail(inputPath, outputPath, one.Message);
            }

            return ConvertDirectory(inputPath, outputPath, request.Overwrite, request.Filter);
        }
        catch (Exception ex)
        {
            return MapConvertResult.Fail(inputPath, outputPath, ex.Message);
        }
    }

    private MapConvertResult ConvertDirectory(
        string inputDir, string outputRoot, bool overwrite, IReadOnlyList<string>? filter)
    {
        string mapsDir = inputDir;
        if (Directory.Exists(Path.Combine(inputDir, "maps")))
            mapsDir = Path.Combine(inputDir, "maps");

        var files = Directory.EnumerateFiles(mapsDir, "*.unr", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (filter is { Count: > 0 })
        {
            var set = new HashSet<string>(filter.Select(NormalizeFilter), StringComparer.OrdinalIgnoreCase);
            files = files.Where(f => set.Contains(Path.GetFileNameWithoutExtension(f))).ToList();
        }

        int converted = 0, skipped = 0, failed = 0;
        int sma = 0, brushes = 0, polys = 0, skins = 0;

        foreach (string file in files)
        {
            var r = ConvertUnr(file, outputRoot, overwrite);
            if (!r.Success)
            {
                failed++;
                Console.WriteLine($"  FAIL {Path.GetFileName(file)}: {r.Message}");
                continue;
            }

            if (r.Message.Contains("skipped", StringComparison.OrdinalIgnoreCase))
                skipped++;
            else
                converted++;

            sma += r.StaticMeshActors;
            brushes += r.BrushActors;
            polys += r.PolysMeshes;
            skins += r.SkinOverrides;
            Console.WriteLine($"  OK {Path.GetFileNameWithoutExtension(file)}: SMA={r.StaticMeshActors} brushes={r.BrushActors} polysGLB={r.PolysMeshes} skins={r.SkinOverrides}");
        }

        string msg =
            $"Map convert: {converted} written, {skipped} skipped, {failed} failed; " +
            $"SMA={sma}, brushes={brushes}, polysGLB={polys}, skinOverrides={skins} → {outputRoot}";
        bool ok = failed == 0 || converted > 0;
        return ok
            ? MapConvertResult.Ok(inputDir, outputRoot, msg, converted, skipped, failed, sma, brushes, polys, skins)
            : MapConvertResult.Fail(inputDir, outputRoot, msg);
    }

    private sealed class UnrResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = "";
        public int StaticMeshActors { get; init; }
        public int BrushActors { get; init; }
        public int PolysMeshes { get; init; }
        public int SkinOverrides { get; init; }
    }

    private UnrResult ConvertUnr(string unrPath, string outputRoot, bool overwrite)
    {
        string mapName = Path.GetFileNameWithoutExtension(unrPath);
        string mapOut = Path.Combine(outputRoot, mapName);
        string scenePath = Path.Combine(mapOut, $"{mapName}.scene.json");

        if (!overwrite && File.Exists(scenePath))
        {
            return new UnrResult
            {
                Success = true,
                Message = $"skipped existing {mapName}",
            };
        }

        using var pkg = UnrealLoader.LoadPackage(unrPath);
        var scene = new MapSceneDto
        {
            MapName = mapName,
            PackageVersion = $"{pkg.Summary.Version}/{pkg.Summary.LicenseeVersion}",
        };

        if (TryMapOrigin(mapName, out float ox, out float oy, out float oz))
        {
            scene.OriginUe = UeVec.Ue(ox, oy, oz);
            scene.OriginUnityMeters = UeVec.ToUnityMeters(ox, oy, oz);
        }

        // Model export index → name; Polys linked via Model binary when possible
        var modelNames = new Dictionary<int, string>();
        var modelToPolys = new Dictionary<int, string>();
        var polysByName = new Dictionary<string, PolysData>(StringComparer.OrdinalIgnoreCase);

        foreach (var export in pkg.Exports)
        {
            string cls = UnrActorReader.ClassShortName(pkg, export);
            if (cls.Equals("Polys", StringComparison.OrdinalIgnoreCase))
            {
                var pdata = UnrPolysReader.Read(pkg, export);
                if (pdata != null)
                    polysByName[pdata.Name] = pdata;
            }
            else if (cls.Equals("Model", StringComparison.OrdinalIgnoreCase))
            {
                modelNames[export.Index] = pkg.GetName(export.ObjectNameIndex);
                if (TryReadModelPolysName(pkg, export, out string? polysName) && polysName != null)
                    modelToPolys[export.Index] = polysName;
            }
        }

        string geomDir = Path.Combine(mapOut, "Geometry");
        Directory.CreateDirectory(geomDir);
        Directory.CreateDirectory(Path.Combine(mapOut, "Meta"));

        // Polys GLBs written after brushes so CSG_Subtract can invert face winding.
        int polysWritten = 0;
        int skinCount = 0;
        int deletedSkipped = 0;
        foreach (var export in pkg.Exports)
        {
            string cls = UnrActorReader.ClassShortName(pkg, export);
            string name = pkg.GetName(export.ObjectNameIndex);

            if (cls.Equals("StaticMeshActor", StringComparison.OrdinalIgnoreCase)
                || cls.Equals("StaticMeshInstance", StringComparison.OrdinalIgnoreCase))
            {
                // Prefer StaticMeshActor; still accept Instance as placement
                if (cls.Equals("StaticMeshInstance", StringComparison.OrdinalIgnoreCase))
                    continue; // lighting instances — skip for v1 placements

                var props = UnrActorReader.ReadProperties(pkg, export);

                // UE2 deleted actors remain in the package; live client never draws them
                // (bDeleteMe / bPendingDelete). Omit from scene — do not place.
                if (UnrActorReader.TryGetBool(props, "bDeleteMe", out bool deleteMe) && deleteMe)
                {
                    deletedSkipped++;
                    continue;
                }

                if (UnrActorReader.TryGetBool(props, "bPendingDelete", out bool pendingDelete) && pendingDelete)
                {
                    deletedSkipped++;
                    continue;
                }

                var actor = new StaticMeshActorDto
                {
                    Name = name,
                    ActorClass = $"Engine.{cls}",
                };

                if (UnrActorReader.TryGetObject(props, "StaticMesh", pkg, out _, out string meshPath))
                    actor.StaticMesh = meshPath;

                if (UnrActorReader.TryGetVector(props, "Location", out float lx, out float ly, out float lz))
                {
                    actor.LocationUe = UeVec.Ue(lx, ly, lz);
                    actor.LocationUnity = UeVec.ToUnityMeters(lx, ly, lz);
                }

                if (UnrActorReader.TryGetRotator(props, "Rotation", out int pitch, out int yaw, out int roll))
                {
                    actor.Pitch = pitch;
                    actor.Yaw = yaw;
                    actor.Roll = roll;
                    actor.RotationUnityEuler = UeRotator.ToUnityEulerDto(pitch, yaw, roll);
                }

                if (UnrActorReader.TryGetFloat(props, "DrawScale", out float ds))
                    actor.DrawScale = ds;

                if (UnrActorReader.TryGetVector(props, "DrawScale3D", out float sx, out float sy, out float sz))
                    actor.DrawScale3D = UeVec.Ue(sx, sy, sz);

                // bHidden: keep placed; builder starts renderers disabled (runtime may unhide).
                if (UnrActorReader.TryGetBool(props, "bHidden", out bool hidden) && hidden)
                    actor.Hidden = true;

                actor.Skins = UnrActorReader.ReadSkins(props, pkg);
                skinCount += actor.Skins.Count(s => !string.IsNullOrEmpty(s.Material));
                actor.TexModifyInfo = UnrActorReader.TryReadTexModifyInfo(props, pkg);

                // Relative GLB hint for already-converted static meshes
                if (!string.IsNullOrEmpty(actor.StaticMesh))
                {
                    string[] parts = actor.StaticMesh.Split('.');
                    if (parts.Length >= 2)
                    {
                        string pkgName = parts[0];
                        string meshShort = parts[^1];
                        actor.MeshGlb = $"../../StaticMeshes/{pkgName}/{meshShort}.glb";
                    }
                }

                scene.StaticMeshes.Add(actor);
            }
            else if (cls.Equals("Brush", StringComparison.OrdinalIgnoreCase))
            {
                var props = UnrActorReader.ReadProperties(pkg, export);
                var brush = new BrushActorDto { Name = name };

                if (UnrActorReader.TryGetObject(props, "Brush", pkg, out ObjectIndex modelIdx, out string modelPath))
                {
                    brush.Model = modelPath;
                    // Polys name kept for metadata/debug; visuals come from Level BSP (bsp.glb).
                    if (modelIdx.IsExport && modelToPolys.TryGetValue(modelIdx.ExportIndex, out string? pn))
                        brush.Polys = pn;
                }

                if (UnrActorReader.TryGetInt(props, "CsgOper", out int csg))
                    brush.CsgOper = CsgOperName(csg);

                if (UnrActorReader.TryGetInt(props, "PolyFlags", out int pf))
                    brush.PolyFlags = unchecked((uint)pf);

                if (UnrActorReader.TryGetVector(props, "Location", out float lx, out float ly, out float lz))
                {
                    brush.LocationUe = UeVec.Ue(lx, ly, lz);
                    brush.LocationUnity = UeVec.ToUnityMeters(lx, ly, lz);
                }

                if (UnrActorReader.TryGetVector(props, "PrePivot", out float px, out float py, out float pz))
                    brush.PrePivotUe = UeVec.Ue(px, py, pz);

                scene.Brushes.Add(brush);
            }
            else if (cls.Equals("LevelInfo", StringComparison.OrdinalIgnoreCase)
                     || cls.Contains("Zone", StringComparison.OrdinalIgnoreCase)
                     || cls.Contains("Volume", StringComparison.OrdinalIgnoreCase)
                     || cls.Equals("PhysicsVolume", StringComparison.OrdinalIgnoreCase)
                     || cls.Equals("WaterVolume", StringComparison.OrdinalIgnoreCase))
            {
                var props = UnrActorReader.ReadProperties(pkg, export);
                if (UnrActorReader.TryGetBool(props, "bDeleteMe", out bool zoneDel) && zoneDel)
                    continue;
                if (UnrActorReader.TryGetBool(props, "bPendingDelete", out bool zonePend) && zonePend)
                    continue;

                var zone = new ZoneActorDto { Name = name, ActorClass = cls };
                if (UnrActorReader.TryGetVector(props, "Location", out float lx, out float ly, out float lz))
                {
                    zone.LocationUe = UeVec.Ue(lx, ly, lz);
                    zone.LocationUnity = UeVec.ToUnityMeters(lx, ly, lz);
                }

                // ZoneInfo / SkyZoneInfo / LevelInfo: KillZ is gameplay fell-out (default −10000), not a mesh cull.
                bool isLevelInfo = cls.Equals("LevelInfo", StringComparison.OrdinalIgnoreCase);
                bool isZoneInfo = cls.Contains("ZoneInfo", StringComparison.OrdinalIgnoreCase);
                if (isZoneInfo || isLevelInfo)
                {
                    PopulateZoneLightProps(zone, props, isZoneInfo);
                }

                if (isZoneInfo)
                {
                    if (UnrActorReader.TryGetFloat(props, "KillZ", out float killZ))
                        zone.KillZ = killZ;
                    else
                        zone.KillZ = -10000f; // ZoneInfo.uc default

                    if (UnrActorReader.TryGetBool(props, "bSoftKillZ", out bool soft))
                        zone.SoftKillZ = soft;
                    else
                        zone.SoftKillZ = false;

                    // DistanceFog — soft horizon (UT2 ZoneInfo; not an invented fill mesh).
                    if (UnrActorReader.TryGetBool(props, "bDistanceFog", out bool distFog))
                        zone.DistanceFog = distFog;
                    else
                        zone.DistanceFog = false;

                    if (UnrActorReader.TryGetBool(props, "bClearToFogColor", out bool clearFog))
                        zone.ClearToFogColor = clearFog;
                    else
                        zone.ClearToFogColor = false;

                    if (UnrActorReader.TryGetColor(props, "DistanceFogColor", out byte fr, out byte fg, out byte fb, out _))
                    {
                        zone.DistanceFogColorR = fr / 255f;
                        zone.DistanceFogColorG = fg / 255f;
                        zone.DistanceFogColorB = fb / 255f;
                    }
                    else
                    {
                        zone.DistanceFogColorR = 128f / 255f;
                        zone.DistanceFogColorG = 128f / 255f;
                        zone.DistanceFogColorB = 128f / 255f;
                    }

                    if (UnrActorReader.TryGetFloat(props, "DistanceFogStart", out float fogStart))
                        zone.DistanceFogStart = fogStart;
                    else
                        zone.DistanceFogStart = 3000f;

                    if (UnrActorReader.TryGetFloat(props, "DistanceFogEnd", out float fogEnd))
                        zone.DistanceFogEnd = fogEnd;
                    else
                        zone.DistanceFogEnd = 8000f;
                }

                scene.Zones.Add(zone);
            }
            else if (IsLightActorClass(cls))
            {
                var props = UnrActorReader.ReadProperties(pkg, export);
                if (UnrActorReader.TryGetBool(props, "bDeleteMe", out bool del) && del)
                    continue;
                if (UnrActorReader.TryGetBool(props, "bPendingDelete", out bool pend) && pend)
                    continue;

                var light = new LightActorDto { Name = name, ActorClass = cls };
                if (UnrActorReader.TryGetVector(props, "Location", out float lx, out float ly, out float lz))
                {
                    light.LocationUe = UeVec.Ue(lx, ly, lz);
                    light.LocationUnity = UeVec.ToUnityMeters(lx, ly, lz);
                }

                PopulateLightProps(light, props);

                // NSun / NMoon celestial props (EngineClasses.h ANSun / ANMoon).
                bool isCelestial = cls.Equals("NSun", StringComparison.OrdinalIgnoreCase)
                    || cls.Equals("NMoon", StringComparison.OrdinalIgnoreCase);
                if (isCelestial)
                {
                    if (UnrActorReader.TryGetFloat(props, "Radius", out float radius))
                        light.Radius = radius;
                    if (UnrActorReader.TryGetFloat(props, "Latitude", out float lat))
                        light.Latitude = lat;
                    if (UnrActorReader.TryGetFloat(props, "Longitude", out float lng))
                        light.Longitude = lng;
                    if (UnrActorReader.TryGetFloat(props, "LimitMaxRadius", out float lim))
                        light.LimitMaxRadius = lim;
                    if (UnrActorReader.TryGetFloat(props, "SunScale", out float sunScale))
                        light.CelestialScale = sunScale;
                    else if (UnrActorReader.TryGetFloat(props, "MoonScale", out float moonScale))
                        light.CelestialScale = moonScale;
                }

                scene.Lights.Add(light);
            }
        }

        scene.SkinOverrideCount = skinCount;
        if (deletedSkipped > 0)
            Console.WriteLine($"  sma {mapName}: skipped {deletedSkipped} bDeleteMe/bPendingDelete");

        // Visual world geometry = compiled Level UModel BSP (UnrealEd CSG output).
        // Brush actors remain metadata only; no approximate BrushCsgClipper path.
        // mapOut = Art/Maps/<map> → ../../Textures = Art/Textures
        string texturesRoot = Path.GetFullPath(Path.Combine(mapOut, "..", "..", "Textures"));
        var texSize = BrushTextureLookup.CreateSizeLookup(texturesRoot);

        // Drop stale per-brush Polys*.glb from older converts.
        foreach (string stale in Directory.EnumerateFiles(geomDir, "Polys*.glb"))
            File.Delete(stale);

        foreach (var brush in scene.Brushes)
            brush.GeometryGlb = null;

        // Clear before write so a failed/empty BSP cannot leave orphaned bsp.glb + missing bspMesh.
        scene.BspMesh = null;
        scene.BspModelName = null;
        scene.SkyMesh = null;
        string bspGlbPath = Path.Combine(geomDir, "bsp.glb");
        string skyGlbPath = Path.Combine(geomDir, "sky.glb");

        var levelModelExport = UnrModelBspReader.FindLevelModelExport(pkg);
        if (levelModelExport != null)
        {
            var bsp = UnrModelBspReader.Read(pkg, levelModelExport);
            if (bsp != null && bsp.Nodes.Count > 0)
            {
                var build = BspTriangulator.BuildFromModelBsp(bsp, skipInvisible: true, textureSize: texSize);
                if (build.Indices.Count >= 3)
                {
                    // glTF root node = UE Level UModel object name (UnrealEd: usually "Model").
                    string modelName = string.IsNullOrWhiteSpace(bsp.Name) ? "Model" : bsp.Name;
                    MapGltfWriter.Write(
                        bspGlbPath,
                        build,
                        modelName,
                        texturesRoot);
                    scene.BspMesh = "Geometry/bsp.glb";
                    scene.BspModelName = modelName;
                    scene.PolysMeshes.Add("Geometry/bsp.glb");
                    polysWritten = 1;
                    Console.WriteLine(
                        $"  bsp {mapName}: {modelName} nodes={bsp.Nodes.Count} surfs={bsp.Surfs.Count} " +
                        $"verts={bsp.Verts.Count} tris={build.Indices.Count / 3} mats={build.Materials.Count} " +
                        $"twoSidedMats={build.TwoSidedMaterials.Count}");
                }
                else
                {
                    if (File.Exists(bspGlbPath))
                        File.Delete(bspGlbPath);
                    Console.WriteLine($"  bsp {mapName}: {bsp.Name} parsed but no drawable tris (stale bsp.glb removed)");
                }

                // SkyZone backdrop: FakeBackdrop portals stay skipped; L2_Skies → sky.glb.
                var skyBuild = BspTriangulator.BuildSkyFromModelBsp(bsp, textureSize: texSize);
                if (skyBuild.Indices.Count >= 3)
                {
                    MapGltfWriter.Write(skyGlbPath, skyBuild, "Sky", texturesRoot);
                    scene.SkyMesh = "Geometry/sky.glb";
                    Console.WriteLine(
                        $"  sky {mapName}: tris={skyBuild.Indices.Count / 3} mats={skyBuild.Materials.Count}");
                }
                else if (File.Exists(skyGlbPath))
                {
                    File.Delete(skyGlbPath);
                }
            }
            else
            {
                if (File.Exists(bspGlbPath))
                    File.Delete(bspGlbPath);
                if (File.Exists(skyGlbPath))
                    File.Delete(skyGlbPath);
                Console.WriteLine($"  bsp {mapName}: Level Model read failed or empty Nodes (stale bsp.glb removed)");
            }
        }
        else
        {
            if (File.Exists(bspGlbPath))
                File.Delete(bspGlbPath);
            if (File.Exists(skyGlbPath))
                File.Delete(skyGlbPath);
            Console.WriteLine($"  bsp {mapName}: no Level UModel with Nodes (fallback: port UnBsp; stale bsp.glb removed)");
        }

        scene.Terrain = TerrainExporter.TryExport(pkg, unrPath, mapOut, mapName);
        if (scene.Terrain?.HeightmapR16 != null)
            Console.WriteLine(
                $"  terrain {mapName}: {scene.Terrain.HeightmapResolution}² → {scene.Terrain.HeightmapR16}; layers={scene.Terrain.Layers.Count}");
        else if (scene.Terrain != null)
            Console.WriteLine($"  terrain {mapName}: meta only (no height.r16); layers={scene.Terrain.Layers.Count}");

        // Gawric-compat Meta (relative positions when origin known)
        var gawricScene = scene;
        if (scene.OriginUe != null)
        {
            gawricScene = CloneWithRelativeStaticMeshes(scene);
        }

        SceneJsonWriter.WriteScene(scenePath, scene);
        SceneJsonWriter.WriteGawricStaticMeshes(
            Path.Combine(mapOut, "Meta", "StaticMeshActor.json"), gawricScene);

        return new UnrResult
        {
            Success = true,
            Message = "ok",
            StaticMeshActors = scene.StaticMeshes.Count,
            BrushActors = scene.Brushes.Count,
            PolysMeshes = polysWritten,
            SkinOverrides = skinCount,
        };
    }

    private static MapSceneDto CloneWithRelativeStaticMeshes(MapSceneDto scene)
    {
        float ox = scene.OriginUe!.X, oy = scene.OriginUe.Y, oz = scene.OriginUe.Z;
        var copy = new MapSceneDto
        {
            MapName = scene.MapName,
            PackageVersion = scene.PackageVersion,
            OriginUe = scene.OriginUe,
            OriginUnityMeters = scene.OriginUnityMeters,
            Brushes = scene.Brushes,
            Zones = scene.Zones,
            Lights = scene.Lights,
            PolysMeshes = scene.PolysMeshes,
            BspMesh = scene.BspMesh,
            BspModelName = scene.BspModelName,
            SkinOverrideCount = scene.SkinOverrideCount,
            Terrain = scene.Terrain,
        };

        foreach (var a in scene.StaticMeshes)
        {
            copy.StaticMeshes.Add(new StaticMeshActorDto
            {
                Name = a.Name,
                StaticMesh = a.StaticMesh,
                ActorClass = a.ActorClass,
                LocationUe = UeVec.Ue(a.LocationUe.X - ox, a.LocationUe.Y - oy, a.LocationUe.Z - oz),
                LocationUnity = a.LocationUnity,
                Pitch = a.Pitch,
                Yaw = a.Yaw,
                Roll = a.Roll,
                RotationUnityEuler = a.RotationUnityEuler,
                DrawScale = a.DrawScale,
                DrawScale3D = a.DrawScale3D,
                Skins = a.Skins,
                MeshGlb = a.MeshGlb,
                Hidden = a.Hidden,
                TexModifyInfo = a.TexModifyInfo,
            });
        }

        return copy;
    }

    /// <summary>
    /// Interlude tile origin: ((mapX-20)*32768+16384, (mapY-18)*32768+16384, 0).
    /// Verified against gawric 16_24 Meta origin (-114688, 212992, 0).
    /// </summary>
    public static bool TryMapOrigin(string mapName, out float x, out float y, out float z)
    {
        x = y = z = 0;
        string[] parts = mapName.Split('_');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mx)) return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int my)) return false;
        x = (mx - 20) * 32768f + 16384f;
        y = (my - 18) * 32768f + 16384f;
        z = 0f;
        return true;
    }

    private static string NormalizeFilter(string s)
    {
        s = s.Trim();
        if (s.EndsWith(".unr", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s;
    }

    private static string CsgOperName(int v) => v switch
    {
        0 => "CSG_Active",
        1 => "CSG_Add",
        2 => "CSG_Subtract",
        3 => "CSG_Intersect",
        4 => "CSG_Deintersect",
        _ => $"CSG_{v}",
    };

    /// <summary>
    /// After UObject props + UPrimitive FBox/FSphere, skip empty BSP arrays until Polys object index.
    /// Best-effort for brush models (often empty Vectors/Points/Nodes).
    /// </summary>
    private static bool TryReadModelPolysName(UnrealPackage pkg, ExportTableEntry export, out string? polysName)
    {
        polysName = null;
        byte[] data = pkg.ReadObjectData(export);
        if (data.Length < 50) return false;

        var tag = new TaggedPropertyReader(data, pkg, 0);
        var props = new Dictionary<string, TaggedPropertyReader.PropValue>();
        tag.ReadProperties(props);
        int pos = tag.Position;

        // UPrimitive: FBox (Min+Max+IsValid BYTE) + FSphere (XYZ + W).
        // L2/UE2 FBox.IsValid is BYTE (see Core/Inc/UnMath.h) — not DWORD.
        if (pos + 24 + 1 + 16 > data.Length) return false;
        pos += 24; // Min Max
        pos += 1;  // IsValid (BYTE)
        pos += 16; // Sphere

        // Vectors, Points, Nodes, Surfs, Verts — CompactIndex counts
        for (int arr = 0; arr < 5; arr++)
        {
            if (pos >= data.Length) return false;
            int count = ReadCI(data, ref pos);
            if (count < 0 || count > 2_000_000) return false;

            // Heuristic element sizes when non-empty — abort to avoid desync
            if (count > 0)
            {
                // Non-empty BSP: don't attempt deep parse for v1
                return false;
            }
        }

        if (pos + 8 > data.Length) return false;
        // NumSharedSides, NumZones as INT32
        pos += 4;
        int numZones = BitConverter.ToInt32(data, pos); pos += 4;
        if (numZones < 0 || numZones > 64) return false;

        // FZoneProperties: ObjectIndex ZoneActor + QWORD Visibility + QWORD Connectivity + FLOAT
        for (int z = 0; z < numZones; z++)
        {
            if (pos >= data.Length) return false;
            _ = ReadCI(data, ref pos); // ZoneActor
            if (pos + 20 > data.Length) return false;
            pos += 8 + 8 + 4;
        }

        int polysIdx = ReadCI(data, ref pos);
        var oi = new ObjectIndex(polysIdx);
        if (!oi.IsExport) return false;
        int ei = oi.ExportIndex;
        if (ei < 0 || ei >= pkg.Exports.Count) return false;
        string candidate = pkg.GetName(pkg.Exports[ei].ObjectNameIndex);
        if (!UnrActorReader.ClassShortName(pkg, pkg.Exports[ei])
                .Equals("Polys", StringComparison.OrdinalIgnoreCase))
            return false;
        polysName = candidate;
        return true;
    }

    private static int ReadCI(byte[] d, ref int pos)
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

    private static void PopulateZoneLightProps(
        ZoneActorDto zone,
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        bool zoneInfoDefaultSunAffect)
    {
        if (UnrActorReader.TryGetByte(props, "AmbientBrightness", out byte ab))
            zone.AmbientBrightness = ab;
        if (UnrActorReader.TryGetByte(props, "AmbientHue", out byte ah))
            zone.AmbientHue = ah;
        if (UnrActorReader.TryGetByte(props, "AmbientSaturation", out byte asat))
            zone.AmbientSaturation = asat;
        else
            zone.AmbientSaturation = 255; // ZoneInfo.uc

        // Actor.uc bSunAffect; ZoneInfo.uc default true. Authored false is present as empty bool.
        if (UnrActorReader.TryGetBool(props, "bSunAffect", out bool sun))
            zone.SunAffect = sun;
        else
            zone.SunAffect = zoneInfoDefaultSunAffect;
    }

    private static bool IsLightActorClass(string cls)
    {
        if (string.IsNullOrEmpty(cls)) return false;
        if (cls.Equals("Light", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("EmitterLight", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("NMovableSunLight", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("NSun", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("NMoon", StringComparison.OrdinalIgnoreCase))
            return true;
        // Subclasses like Engine.xLight still contain "Light" but skip non-actors.
        return cls.Contains("Light", StringComparison.OrdinalIgnoreCase)
               && !cls.Contains("LightMap", StringComparison.OrdinalIgnoreCase);
    }

    private static void PopulateLightProps(
        LightActorDto light,
        Dictionary<string, TaggedPropertyReader.PropValue> props)
    {
        if (UnrActorReader.TryGetByte(props, "LightType", out byte lt))
            light.LightType = lt;
        if (UnrActorReader.TryGetByte(props, "LightEffect", out byte le))
            light.LightEffect = le;
        if (UnrActorReader.TryGetFloat(props, "LightBrightness", out float lb))
            light.LightBrightness = lb;
        if (UnrActorReader.TryGetFloat(props, "LightRadius", out float lr))
            light.LightRadius = lr;
        if (UnrActorReader.TryGetByte(props, "LightHue", out byte lh))
            light.LightHue = lh;
        if (UnrActorReader.TryGetByte(props, "LightSaturation", out byte ls))
            light.LightSaturation = ls;
        if (UnrActorReader.TryGetInt(props, "LightCone", out int lc))
            light.LightCone = lc;
        if (UnrActorReader.TryGetInt(props, "LightPeriod", out int lp))
            light.LightPeriod = lp;
        if (UnrActorReader.TryGetInt(props, "LightPhase", out int lph))
            light.LightPhase = lph;

        if (UnrActorReader.TryGetRotator(props, "Rotation", out int pitch, out int yaw, out int roll))
        {
            light.Pitch = pitch;
            light.Yaw = yaw;
            light.Roll = roll;
            light.RotationUnityEuler = UeRotator.ToUnityEulerDto(pitch, yaw, roll);
        }

        if (UnrActorReader.TryGetBool(props, "bSunlightColor", out bool slc))
            light.SunlightColor = slc;
        if (UnrActorReader.TryGetBool(props, "bTimeLight", out bool tl))
            light.TimeLight = tl;
        if (UnrActorReader.TryGetFloat(props, "LightOnTime", out float onT))
            light.LightOnTime = onT;
        if (UnrActorReader.TryGetFloat(props, "LightOffTime", out float offT))
            light.LightOffTime = offT;
        if (UnrActorReader.TryGetBool(props, "bSpecialLit", out bool spl))
            light.SpecialLit = spl;
        if (UnrActorReader.TryGetBool(props, "bDynamicLight", out bool dyn))
            light.DynamicLight = dyn;
        // Actor.uc bDynamicLight defaults false — omitted means static bake source, not realtime.
    }
}
