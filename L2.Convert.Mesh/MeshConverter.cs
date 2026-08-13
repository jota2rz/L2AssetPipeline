using System;
using System.Collections.Generic;
using System.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.Mesh;

/// <summary>
/// Orchestrates conversion of UStaticMesh exports from USX packages to glTF 2.0 GLB files.
/// </summary>
public sealed class MeshConverter
{
    /// <summary>
    /// Converts all StaticMesh exports from a USX package to GLB files in the output directory.
    /// </summary>
    /// <param name="packagePath">Path to the .usx package.</param>
    /// <param name="outputDir">Directory to write .glb files to.</param>
    /// <param name="textureLookup">Optional dictionary mapping material export names to texture filenames.</param>
    /// <param name="texturePathLookup">Optional dictionary mapping texture filenames/basenames to absolute source paths.</param>
    /// <param name="textureRelPathPrefix">Fallback relative path prefix for texture URIs
    ///   (e.g. "../../Textures/Aden_Village_S/"). Only used when textureUriLookup
    ///   doesn't have a matching entry.</param>
    /// <param name="textureUriLookup">Pre-computed map from texture basename (no ext)
    ///   to full relative URI from GLB position.</param>
    /// <returns>Conversion result with counts of successes and failures.</returns>
    public static MeshConversionResult Convert(
        string packagePath,
        string outputDir,
        IReadOnlyDictionary<string, string>? textureLookup = null,
        IReadOnlyDictionary<string, string>? texturePathLookup = null,
        string? textureRelPathPrefix = null,
        IReadOnlyDictionary<string, string>? textureUriLookup = null,
        IReadOnlyDictionary<string, MaterialAlphaInfo>? materialAlphaLookup = null)
    {
        var result = new MeshConversionResult();

        if (!File.Exists(packagePath))
        {
            result.Errors.Add($"Package file not found: {packagePath}");
            return result;
        }

        Directory.CreateDirectory(outputDir);

        UnrealPackage? pkg = null;
        try
        {
            pkg = UnrealLoader.LoadPackage(packagePath);
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to load package: {ex.Message}");
            return result;
        }

        using (pkg)
        {
            // Find all StaticMesh exports
            var staticMeshExports = new List<ExportTableEntry>();
            foreach (var export in pkg.Exports)
            {
                string className = pkg.ResolveObjectIndex(export.ClassIndex);
                if (className.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase))
                {
                    staticMeshExports.Add(export);
                }
            }

            result.TotalExports = pkg.Exports.Count;
            result.StaticMeshExports = staticMeshExports.Count;

            var writtenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var export in staticMeshExports)
            {
                try
                {
                    string exportName = pkg.GetName(export.ObjectNameIndex);
                    string className = pkg.ResolveObjectIndex(export.ClassIndex);

                    // Skip non-StaticMesh classes (some packages have CollisionModel, etc.)
                    if (!className.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase))
                    {
                        result.SkippedCount++;
                        continue;
                    }

                    var meshData = Ue2StaticMeshReader.Read(pkg, export);
                    string outputPath = Path.Combine(outputDir, $"{meshData.Name}.glb");

                    // Only disambiguate when the same package has two exports with the same name
                    // in this run. Always overwrite an existing on-disk GLB with that name.
                    if (!writtenNames.Add(meshData.Name))
                    {
                        outputPath = Path.Combine(outputDir, $"{meshData.Name}_{export.Index}.glb");
                        writtenNames.Add($"{meshData.Name}_{export.Index}");
                    }

                    GltfWriter.Write(outputPath, meshData, textureLookup, texturePathLookup, textureRelPathPrefix, textureUriLookup, materialAlphaLookup);
                    result.SuccessCount++;
                    Console.WriteLine($"  Converted: {meshData.Name} ({meshData.Lods[0].Positions.Count} verts, {meshData.Lods[0].Indices.Count / 3} tris)");
                }
                catch (Exception ex)
                {
                    string meshName = pkg.GetName(export.ObjectNameIndex);
                    // Dump first 32 bytes for debugging
                    byte[] raw = pkg.ReadObjectData(export);
                    string hex = raw.Length > 0
                        ? BitConverter.ToString(raw, 0, Math.Min(32, raw.Length)).Replace("-", " ")
                        : "(empty)";
                    result.Errors.Add($"Failed to convert '{meshName}' (size={raw.Length}): {ex.Message}\n  First bytes: {hex}");
                    result.FailureCount++;
                }
            }
        }

        return result;
    }
}

/// <summary>
/// Result of a mesh conversion operation.
/// </summary>
public sealed class MeshConversionResult
{
    public int TotalExports { get; set; }
    public int StaticMeshExports { get; set; }
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public int SkippedCount { get; set; }
    public List<string> Errors { get; set; } = new();
}