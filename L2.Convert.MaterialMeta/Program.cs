using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace L2.Convert.MaterialMeta;

/// <summary>
/// Test harness for the Material Metadata Pipeline.
/// Reads Shader, Combiner, TexEnvMap, and other material exports from UTX packages
/// and outputs them as JSON.
/// Usage: dotnet run -- [input-utx-file] [output-json-file] or [input-dir] [output-dir]
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        Console.WriteLine("L2.Convert.MaterialMeta — UTX Material Metadata Extractor");
        Console.WriteLine("Usage: dotnet run -- [input-utx-file] [output-json-file]");
        Console.WriteLine("   or: dotnet run -- [input-dir] [output-dir]  (batch mode)");
        Console.WriteLine();

        if (args.Length == 0)
        {
            Console.WriteLine("No arguments specified. Provide a UTX file or directory.");
            return 0;
        }

        try
        {
            string input = args[0];
            string output = args.Length > 1 ? args[1] : Path.Combine(Directory.GetCurrentDirectory(), "material_meta.json");

            if (Directory.Exists(input))
            {
                return BatchConvert(input, output);
            }

            if (!File.Exists(input))
            {
                Console.Error.WriteLine($"Input file not found: {input}");
                return 2;
            }

            return ConvertSingle(input, output);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FATAL: {ex}");
            return 3;
        }
    }

    private static int ConvertSingle(string inputPath, string outputPath)
    {
        Console.WriteLine($"Reading: {inputPath}");
        using var pkg = L2.UnrealPackageReader.UnrealLoader.LoadPackage(inputPath);
        var reader = new MaterialMetaReader(pkg);
        var meta = reader.ReadAll();

        string json = JsonSerializer.Serialize(meta, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        });

        File.WriteAllText(outputPath, json);

        Console.WriteLine($"Output: {outputPath}");
        Console.WriteLine($"  Package: {meta.PackageName}");
        Console.WriteLine($"  Shaders: {meta.Shaders.Count}");
        Console.WriteLine($"  Combiners: {meta.Combiners.Count}");
        Console.WriteLine($"  TexEnvMaps: {meta.TexEnvMaps.Count}");
        Console.WriteLine($"  Cubemaps: {meta.Cubemaps.Count}");
        Console.WriteLine($"  ConstantColors: {meta.ConstantColors.Count}");
        Console.WriteLine($"  FinalBlends: {meta.FinalBlends.Count}");
        Console.WriteLine($"  TexModifiers: {meta.TexModifiers.Count}");
        Console.WriteLine($"  Material→Texture mappings: {meta.MaterialTextureMap.Count}");
        return 0;
    }

    private static int BatchConvert(string inputDir, string outputDir)
    {
        string[] utxFiles = Directory.GetFiles(inputDir, "*.utx", SearchOption.AllDirectories);
        Console.WriteLine($"Batch converting {utxFiles.Length} UTX packages...");

        if (!Directory.Exists(outputDir))
            Directory.CreateDirectory(outputDir);

        int totalSuccess = 0;
        int totalFail = 0;
        int totalShaders = 0, totalCombiners = 0, totalEnvMaps = 0, totalColors = 0;
        int totalFinalBlends = 0, totalModifiers = 0;

        foreach (string utxFile in utxFiles)
        {
            string packageName = Path.GetFileNameWithoutExtension(utxFile);
            string outputFile = Path.Combine(outputDir, $"{packageName}.json");
            Console.WriteLine($"\n-- {packageName} --");
            try
            {
                using var pkg = L2.UnrealPackageReader.UnrealLoader.LoadPackage(utxFile);
                var reader = new MaterialMetaReader(pkg);
                var meta = reader.ReadAll();

                string json = JsonSerializer.Serialize(meta, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                });
                File.WriteAllText(outputFile, json);

                Console.WriteLine($"  Shaders: {meta.Shaders.Count}, Combiners: {meta.Combiners.Count}, " +
                    $"TexEnvMaps: {meta.TexEnvMaps.Count}, Colors: {meta.ConstantColors.Count}, " +
                    $"FinalBlends: {meta.FinalBlends.Count}, Modifiers: {meta.TexModifiers.Count}");

                totalShaders += meta.Shaders.Count;
                totalCombiners += meta.Combiners.Count;
                totalEnvMaps += meta.TexEnvMaps.Count;
                totalColors += meta.ConstantColors.Count;
                totalFinalBlends += meta.FinalBlends.Count;
                totalModifiers += meta.TexModifiers.Count;
                totalSuccess++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  ERROR: {ex.Message}");
                totalFail++;
            }
        }

        Console.WriteLine($"\n{new string('=', 60)}");
        Console.WriteLine($"Batch complete: {totalSuccess} packages, {totalFail} failures");
        Console.WriteLine($"  Total Shaders: {totalShaders}");
        Console.WriteLine($"  Total Combiners: {totalCombiners}");
        Console.WriteLine($"  Total TexEnvMaps: {totalEnvMaps}");
        Console.WriteLine($"  Total ConstantColors: {totalColors}");
        Console.WriteLine($"  Total FinalBlends: {totalFinalBlends}");
        Console.WriteLine($"  Total TexModifiers: {totalModifiers}");
        return totalFail > 0 ? 1 : 0;
    }
}