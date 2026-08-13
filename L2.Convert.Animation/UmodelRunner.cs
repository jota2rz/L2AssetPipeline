using System;
using System.Diagnostics;
using System.IO;

namespace L2.Convert.Animation;

/// <summary>
/// Optional UEViewer (umodel.exe) export for spot-compare only.
/// Live conversion uses UkxReader + SkelGltfWriter; do not call from Program.
/// </summary>
public static class UmodelRunner
{
    public static string FindUmodel()
    {
        // Look for umodel.exe relative to the pipeline project
        var env = Environment.GetEnvironmentVariable("UMODEL");
        var candidates = new[]
        {
            env ?? string.Empty,
            Path.Combine(AppContext.BaseDirectory, "umodel.exe"),
            "umodel.exe",
        }.Where(c => !string.IsNullOrWhiteSpace(c));

        foreach (var c in candidates)
        {
            var full = Path.GetFullPath(c);
            if (File.Exists(full)) return full;
        }

        throw new FileNotFoundException("umodel.exe not found. Set UMODEL to the UEViewer executable, or place umodel.exe on PATH.");
    }

    /// <summary>
    /// Exports a UKX package to glTF using UEViewer.
    /// Returns the output directory where glTF files were written.
    /// </summary>
    public static string Export(string ukxPath, string outputBaseDir, string gameDataPath)
    {
        string umodel = FindUmodel();
        string pkgName = Path.GetFileNameWithoutExtension(ukxPath);
        string outDir = Path.Combine(outputBaseDir, pkgName);

        // UEViewer will create a subfolder named after the package
        Directory.CreateDirectory(outDir);

        // Build the relative path from game data to the UKX file
        string relPath = Path.GetRelativePath(gameDataPath, ukxPath).Replace('\\', '/');

        var psi = new ProcessStartInfo
        {
            FileName = umodel,
            Arguments = $"-export -gltf -game=l2 -path=\"{gameDataPath}\" -out=\"{outDir}\" \"{relPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        Console.WriteLine($"  Running: umodel.exe -export -gltf -game=l2 -out=\"{outDir}\" \"{relPath}\"");

        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine($"  umodel stderr: {stderr}");
            throw new Exception($"umodel.exe exited with code {proc.ExitCode}");
        }

        // The actual glTF files are in outDir/<PackageName>/SkeletalMesh/
        string gltfDir = Path.Combine(outDir, pkgName, "SkeletalMesh");
        if (!Directory.Exists(gltfDir))
        {
            Console.WriteLine($"  Warning: Expected glTF dir not found: {gltfDir}");
            return outDir;
        }

        int gltfCount = Directory.GetFiles(gltfDir, "*.gltf").Length;
        Console.WriteLine($"  Exported {gltfCount} glTF files to {gltfDir}");
        return gltfDir;
    }
}