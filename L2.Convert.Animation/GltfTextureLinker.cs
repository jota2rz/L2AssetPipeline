using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using L2.UnrealPackageReader;

namespace L2.Convert.Animation;

/// <summary>
/// Post-processes UEViewer glTF exports: injects external PNG texture URIs.
/// 
/// Resolution chain:
///   Mesh material slot → material reference → resolved Shader name →
///   shaderTextureMap lookup → Diffuse texture basename →
///   textureUriLookup → relative PNG URI
/// </summary>
public static class GltfTextureLinker
{
    public record LinkResult(string GltfPath, int MaterialsLinked, List<string> Errors);

    /// <summary>
    /// Processes all glTF files from a UEViewer export, injecting texture URIs.
    /// </summary>
    public static List<LinkResult> LinkDirectory(
        string ukxPath,
        string gltfDir,
        IReadOnlyDictionary<string, string> shaderTextureMap)
    {
        var results = new List<LinkResult>();

        // Build texture URI lookup from the PNG files in Textures/ and systextures/
        string artRoot = Path.GetFullPath(Path.Combine(gltfDir, "..", "..", "..", ".."));
        var textureUriLookup = BuildTextureUriLookup(artRoot);

        // Read material references from UKX
        using var pkg = UnrealLoader.LoadPackage(ukxPath);
        var reader = new UkxReader(pkg);
        var meshTextures = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < pkg.Exports.Count; i++)
        {
            var exp = pkg.Exports[i];
            string cls = pkg.ResolveObjectIndex(exp.ClassIndex);
            if (!cls.Contains("SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                continue;

            string meshName = pkg.GetName(exp.ObjectNameIndex);
            var mesh = reader.ReadSkeletalMesh(exp, shaderTextureMap);
            if (mesh.TextureUris.Count == 0) continue;

            // Resolve texture basenames → relative PNG URIs
            var uris = new List<string>();
            foreach (string diffuseName in mesh.TextureUris)
            {
                if (textureUriLookup.TryGetValue(diffuseName, out string? uri))
                    uris.Add(uri);
                else
                    uris.Add(diffuseName); // Use raw name as fallback
            }
            meshTextures[meshName] = uris;
        }

        Console.WriteLine($"  Resolved {meshTextures.Count} meshes with texture references");

        // Process each glTF
        if (!Directory.Exists(gltfDir))
        {
            results.Add(new LinkResult(gltfDir, 0, new List<string> { "glTF dir not found" }));
            return results;
        }

        foreach (string gltfPath in Directory.GetFiles(gltfDir, "*.gltf"))
        {
            string meshName = Path.GetFileNameWithoutExtension(gltfPath);
            if (!meshTextures.TryGetValue(meshName, out var uris) || uris.Count == 0)
            {
                results.Add(new LinkResult(gltfPath, 0, new List<string>()));
                continue;
            }

            try
            {
                var errors = InjectTextures(gltfPath, uris);
                results.Add(new LinkResult(gltfPath, uris.Count, errors));
            }
            catch (Exception ex)
            {
                results.Add(new LinkResult(gltfPath, 0, new List<string> { ex.Message }));
            }
        }

        return results;
    }

    /// <summary>
    /// Builds a texture basename → relative PNG URI lookup from the Textures/ and systextures/ directories.
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildTextureUriLookup(string artRoot)
    {
        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void IndexDir(string subDir, string artLabel)
        {
            string dir = Path.Combine(artRoot, subDir);
            if (!Directory.Exists(dir)) return;

            foreach (string pngFile in Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories))
            {
                string baseName = Path.GetFileNameWithoutExtension(pngFile);
                string parentDir = Path.GetFileName(Path.GetDirectoryName(pngFile) ?? "") ?? "";
                string uri = $"../../{artLabel}/{parentDir}/{Path.GetFileName(pngFile)}";

                if (!lookup.ContainsKey(baseName))
                    lookup[baseName] = uri;
            }
        }

        IndexDir("Textures", "Textures");
        IndexDir("systextures", "systextures");

        Console.WriteLine($"  Built {lookup.Count} texture URI entries");
        return lookup;
    }

    /// <summary>
    /// Injects external PNG texture URIs into a UEViewer glTF file.
    /// </summary>
    public static List<string> InjectTextures(string gltfPath, List<string> textureUris)
    {
        var errors = new List<string>();
        string json = File.ReadAllText(gltfPath);

        var root = JsonSerializer.Deserialize<Dictionary<string, object>>(json);
        if (root == null) { errors.Add("Failed to parse glTF JSON"); return errors; }

        var newMaterials = new List<Dictionary<string, object>>();
        var newTextures = new List<Dictionary<string, object>>();
        var newImages = new List<Dictionary<string, object>>();

        for (int ti = 0; ti < textureUris.Count; ti++)
        {
            string uri = textureUris[ti];

            newTextures.Add(new Dictionary<string, object> { ["source"] = ti });
            newImages.Add(new Dictionary<string, object> { ["uri"] = uri });
            newMaterials.Add(new Dictionary<string, object>
            {
                ["name"] = $"material_{ti}",
                ["pbrMetallicRoughness"] = new Dictionary<string, object>
                {
                    ["baseColorTexture"] = new Dictionary<string, object> { ["index"] = ti },
                    ["metallicFactor"] = 0f,
                    ["roughnessFactor"] = 1f,
                }
            });
        }

        root["materials"] = newMaterials;
        root["textures"] = newTextures;
        root["images"] = newImages;

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
        File.WriteAllText(gltfPath, JsonSerializer.Serialize(root, options));

        return errors;
    }
}