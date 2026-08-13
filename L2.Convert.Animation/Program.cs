using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using L2.UnrealPackageReader;

namespace L2.Convert.Animation;

/// <summary>
/// Native UKX→GLB skeletal mesh pipeline (no umodel.exe).
///
/// Pipeline:
///   1. UkxReader — all USkeletalMesh exports (skinning + materials)
///   2. SkelGltfWriter — GLB with JOINTS_0/WEIGHTS_0 + external PNG URIs
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        Console.WriteLine("L2.Convert.Animation — Native UKX→GLB Skeletal Mesh Pipeline");
        Console.WriteLine("Usage: dotnet run -- [ukx-file-or-dir] [output-art-dir] [project-or-materials-hint]");
        Console.WriteLine();

        if (args.Length < 2) return 0;

        try
        {
            string input = args[0];
            string outDir = Path.GetFullPath(args[1]);
            string? hint = args.Length > 2 ? Path.GetFullPath(args[2]) : null;

            Directory.CreateDirectory(outDir);

            string? projectRoot = FindProjectRoot(outDir) ?? FindProjectRoot(hint ?? outDir);
            string materialsDir = ResolveMaterialsDir(projectRoot, hint, outDir);
            string? textureDir = projectRoot != null
                ? Path.Combine(projectRoot, "Art", "Textures")
                : null;
            string? systextureDir = projectRoot != null
                ? Path.Combine(projectRoot, "Art", "systextures")
                : null;

            Console.WriteLine("Building shader→texture map from material metadata...");
            var shaderTextureMap = LoadShaderTextureMap(materialsDir, textureDir, systextureDir);
            Console.WriteLine($"  {shaderTextureMap.Count} shader→texture entries");

            Console.WriteLine("Building texture URI lookup...");
            var textureUriLookup = BuildTextureUriLookup(textureDir, systextureDir);
            Console.WriteLine($"  {textureUriLookup.Count} PNG URI entries");

            if (Directory.Exists(input))
                return BatchConvert(input, outDir, shaderTextureMap, textureUriLookup);
            if (!File.Exists(input))
            {
                Console.Error.WriteLine($"Input not found: {input}");
                return 2;
            }

            var result = ConvertPackage(input, outDir, shaderTextureMap, textureUriLookup);
            Console.WriteLine($"Result: {result.meshes} meshes, {result.written} GLBs, {result.textured} textured, {result.skipped} no-geom, {result.failed} failed");
            return result.failed > 0 ? 1 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FATAL: {ex}");
            return 3;
        }
    }

    private static int BatchConvert(
        string inputDir,
        string outDir,
        IReadOnlyDictionary<string, string> shaderTextureMap,
        IReadOnlyDictionary<string, string> textureUriLookup)
    {
        var ukxFiles = Directory.GetFiles(inputDir, "*.ukx", SearchOption.TopDirectoryOnly).ToList();
        ukxFiles.AddRange(Directory.GetFiles(inputDir, "*.usk", SearchOption.TopDirectoryOnly));
        ukxFiles.Sort(StringComparer.OrdinalIgnoreCase);

        Console.WriteLine($"\nBatch converting {ukxFiles.Count} animation packages...\n");

        int totalMeshes = 0, totalWritten = 0, totalTextured = 0, totalFailed = 0, totalSkipped = 0;
        var packageStats = new List<object>();

        foreach (string ukx in ukxFiles)
        {
            try
            {
                var r = ConvertPackage(ukx, outDir, shaderTextureMap, textureUriLookup);
                totalMeshes += r.meshes;
                totalWritten += r.written;
                totalTextured += r.textured;
                totalFailed += r.failed;
                totalSkipped += r.skipped;
                packageStats.Add(new
                {
                    package = Path.GetFileNameWithoutExtension(ukx),
                    meshes = r.meshes,
                    written = r.written,
                    textured = r.textured,
                    skippedNoGeom = r.skipped,
                    failed = r.failed,
                });
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  ERROR: {Path.GetFileName(ukx)}: {ex.Message}");
                totalFailed++;
                packageStats.Add(new
                {
                    package = Path.GetFileNameWithoutExtension(ukx),
                    error = ex.Message,
                });
            }
        }

        Console.WriteLine($"\n{new string('=', 60)}");
        Console.WriteLine($"Batch complete: {ukxFiles.Count} pkgs, {totalMeshes} meshes, {totalWritten} GLBs, {totalTextured} textured, {totalSkipped} no-geom, {totalFailed} failed");

        // Evidence report next to output (or under pipeline artifacts)
        try
        {
            string reportDir = Path.Combine(
                Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? ".",
                "..", "..", "..", "artifacts");
            reportDir = Path.GetFullPath(reportDir);
            Directory.CreateDirectory(reportDir);
            string reportPath = Path.Combine(reportDir, "verify-p1.5-report.json");
            var report = new
            {
                timestamp = DateTime.UtcNow.ToString("o"),
                pipeline = "native-SkelGltfWriter",
                packages = ukxFiles.Count,
                meshes = totalMeshes,
                glbs = totalWritten,
                textured = totalTextured,
                skippedNoGeom = totalSkipped,
                failed = totalFailed,
                outputDir = outDir,
                details = packageStats,
            };
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Report: {reportPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (report write skipped: {ex.Message})");
        }

        return totalFailed > 0 ? 1 : 0;
    }

    private static (int meshes, int written, int textured, int failed, int skipped) ConvertPackage(
        string ukxPath,
        string outDir,
        IReadOnlyDictionary<string, string> shaderTextureMap,
        IReadOnlyDictionary<string, string> textureUriLookup)
    {
        string pkgName = Path.GetFileNameWithoutExtension(ukxPath);
        string packageOut = Path.Combine(outDir, pkgName);
        Directory.CreateDirectory(packageOut);

        // Remove stale nested UModel layout if present
        string staleNested = Path.Combine(packageOut, pkgName);
        if (Directory.Exists(staleNested))
        {
            try { Directory.Delete(staleNested, recursive: true); }
            catch { /* best-effort */ }
        }

        Console.WriteLine($"\n-- {pkgName} --");
        using var pkg = UnrealLoader.LoadPackage(ukxPath);
        var reader = new UkxReader(pkg);
        var data = reader.ReadAll(shaderTextureMap);

        Console.WriteLine($"  {data.Meshes.Count} SkeletalMesh export(s)");

        int written = 0, textured = 0, failed = 0, skipped = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mesh in data.Meshes)
        {
            string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(mesh.Name) ? "mesh" : mesh.Name);
            string unique = safeName;
            int suffix = 2;
            while (!usedNames.Add(unique))
            {
                unique = $"{safeName}_{suffix}";
                suffix++;
            }

            string glbPath = Path.Combine(packageOut, unique + ".glb");
            try
            {
                if (mesh.LODModels.Count == 0 || mesh.LODModels[0].Vertices.Count < 3)
                {
                    Console.WriteLine($"  SKIP {unique}: no geometry (bones={mesh.RefSkeleton.Count})");
                    skipped++;
                    continue;
                }

                bool ok = SkelGltfWriter.Write(glbPath, mesh, textureUriLookup, data.Animation);
                if (!ok)
                {
                    Console.WriteLine($"  FAIL {unique}: writer returned false");
                    failed++;
                    continue;
                }

                written++;
                bool hasTex = mesh.TextureUris.Count > 0 && mesh.TextureUris.Any(t =>
                {
                    string bn = Path.GetFileNameWithoutExtension(t);
                    return textureUriLookup.ContainsKey(bn);
                });
                if (hasTex) textured++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  FAIL {unique}: {ex.GetType().Name}: {ex.Message}");
                failed++;
            }
        }

        Console.WriteLine($"  Wrote {written}/{data.Meshes.Count} GLBs ({textured} textured, {skipped} no-geom, {failed} fail)");
        return (data.Meshes.Count, written, textured, failed, skipped);
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "mesh" : name;
    }

    private static string? FindProjectRoot(string start)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(start));
        while (dir != null)
        {
            if (dir.Name.Equals("_Project", StringComparison.OrdinalIgnoreCase))
                return dir.FullName;

            string child = Path.Combine(dir.FullName, "_Project");
            if (Directory.Exists(child))
                return child;

            if (dir.Name.Equals("Art", StringComparison.OrdinalIgnoreCase)
                && dir.Parent != null
                && dir.Parent.Name.Equals("_Project", StringComparison.OrdinalIgnoreCase))
                return dir.Parent.FullName;

            dir = dir.Parent;
        }
        return null;
    }

    private static string ResolveMaterialsDir(string? projectRoot, string? hint, string outDir)
    {
        if (projectRoot != null)
        {
            string p = Path.Combine(projectRoot, "Data", "Materials");
            if (Directory.Exists(p)) return p;
        }

        if (!string.IsNullOrWhiteSpace(hint) && Directory.Exists(hint))
        {
            if (LooksLikeMetaDirectory(hint)) return hint;
            string nested = Path.Combine(hint, "Data", "Materials");
            if (Directory.Exists(nested)) return nested;
            string artSibling = Path.Combine(Path.GetDirectoryName(hint) ?? hint, "Data", "Materials");
            if (Directory.Exists(artSibling)) return artSibling;
        }

        // Fallback: Art/Animations → ../Data/Materials is wrong; try ../../Data/Materials from Art
        string guess = Path.GetFullPath(Path.Combine(outDir, "..", "..", "Data", "Materials"));
        return guess;
    }

    private static bool LooksLikeMetaDirectory(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.json").Any();
        }
        catch { return false; }
    }

    /// <summary>
    /// Material name → diffuse PNG basename (no path). Prefers MaterialTextureMap first-leaf.
    /// </summary>
    private static IReadOnlyDictionary<string, string> LoadShaderTextureMap(
        string materialsDir,
        string? textureDir,
        string? systextureDir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(materialsDir))
        {
            Console.WriteLine($"  Warning: Material metadata dir not found: {materialsDir}");
            return map;
        }

        var pngBasenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void IndexPngs(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (string f in Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories))
                pngBasenames.Add(Path.GetFileNameWithoutExtension(f));
        }
        IndexPngs(textureDir);
        IndexPngs(systextureDir);

        string PickLeaf(IEnumerable<string> leaves)
        {
            string? first = null;
            foreach (string leaf in leaves)
            {
                string baseName = Path.GetFileNameWithoutExtension(leaf.Trim());
                if (string.IsNullOrWhiteSpace(baseName)
                    || baseName.Equals("None", StringComparison.OrdinalIgnoreCase))
                    continue;
                first ??= baseName;
                if (pngBasenames.Count == 0 || pngBasenames.Contains(baseName))
                    return baseName;
            }
            return first ?? "";
        }

        foreach (string jsonFile in Directory.GetFiles(materialsDir, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonFile));
                var root = doc.RootElement;

                if (root.TryGetProperty("MaterialTextureMap", out var matMap)
                    && matMap.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in matMap.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                        var leaves = new List<string>();
                        foreach (var tf in prop.Value.EnumerateArray())
                        {
                            if (tf.ValueKind == JsonValueKind.String)
                                leaves.Add(tf.GetString()!);
                        }
                        if (leaves.Count == 0) continue;
                        string picked = PickLeaf(leaves);
                        if (!string.IsNullOrWhiteSpace(picked) && !map.ContainsKey(prop.Name))
                            map[prop.Name] = picked;
                    }
                }

                if (root.TryGetProperty("Shaders", out var shaders))
                {
                    foreach (var shader in shaders.EnumerateArray())
                    {
                        if (!shader.TryGetProperty("Name", out var nameProp)) continue;
                        string name = nameProp.GetString() ?? "";
                        if (string.IsNullOrWhiteSpace(name) || map.ContainsKey(name)) continue;

                        if (shader.TryGetProperty("Diffuse", out var diffuse)
                            && diffuse.ValueKind == JsonValueKind.String)
                        {
                            string d = Path.GetFileNameWithoutExtension(diffuse.GetString() ?? "");
                            if (!string.IsNullOrWhiteSpace(d)
                                && !d.Equals("None", StringComparison.OrdinalIgnoreCase))
                                map[name] = d;
                        }
                    }
                }
            }
            catch { /* skip malformed */ }
        }

        return map;
    }

    /// <summary>
    /// Basename → relative URI from Art/Animations/&lt;Pkg&gt;/mesh.glb
    /// (../../Textures/... or ../../systextures/...).
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildTextureUriLookup(
        string? textureDir,
        string? systextureDir)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void IndexDir(string? dir, string artLabel)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (string pngFile in Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories))
            {
                string baseName = Path.GetFileNameWithoutExtension(pngFile);
                string parentDir = Path.GetFileName(Path.GetDirectoryName(pngFile) ?? "") ?? "";
                string uri = $"../../{artLabel}/{parentDir}/{Path.GetFileName(pngFile)}";
                if (!lookup.ContainsKey(baseName))
                    lookup[baseName] = uri;
            }
        }

        IndexDir(textureDir, "Textures");
        IndexDir(systextureDir, "systextures");
        return lookup;
    }
}
