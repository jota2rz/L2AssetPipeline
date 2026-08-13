using System;
using System.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.Texture;

public sealed class TextureConverter
{
    public TextureConvertResult Convert(TextureConvertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string inputPath = Path.GetFullPath(request.InputPath);
        string outputPath = Path.GetFullPath(request.OutputPath);

        if (!File.Exists(inputPath) && !Directory.Exists(inputPath))
            return TextureConvertResult.Fail(inputPath, outputPath, "Input path not found.");

        try
        {
            // Determine if input is a single file or directory
            FileAttributes attr = File.GetAttributes(inputPath);
            if (attr.HasFlag(FileAttributes.Directory))
            {
                return ConvertDirectory(inputPath, outputPath, request.Overwrite, request.OutputFormat);
            }
            else
            {
                return ConvertSingleFile(inputPath, outputPath, request.Overwrite, request.OutputFormat);
            }
        }
        catch (Exception ex)
        {
            return TextureConvertResult.Fail(inputPath, outputPath, ex.Message);
        }
    }

    private TextureConvertResult ConvertSingleFile(string inputPath, string outputRootDir, bool overwrite, TextureOutputFormat outputFormat)
    {
        using var pkg = UnrealLoader.LoadPackage(inputPath);
        var reader = new Ue2TextureReader(pkg);

        // Output to outputRootDir/<PackageName>/
        string outputDir = Path.Combine(outputRootDir, pkg.PackageName);
        Directory.CreateDirectory(outputDir);
        int converted = 0;
        int skipped = 0;
        int failed = 0;
        var animInfos = new List<Ue2TextureReader.TextureInfo>();

        for (int i = 0; i < pkg.Exports.Count; i++)
        {
            Ue2TextureReader.TextureInfo? tex = null;
            try
            {
                tex = reader.ReadTexture(pkg.Exports[i]);
            }
            catch (Exception ex)
            {
                var expName = pkg.GetName(pkg.Exports[i].ObjectNameIndex);
                Console.Error.WriteLine($"  WARN: ReadTexture failed for '{expName}' in {pkg.PackageName}: {ex.Message}");
                failed++;
                continue;
            }

            if (tex == null)
            {
                var expName = pkg.GetName(pkg.Exports[i].ObjectNameIndex);
                var className = pkg.ResolveObjectIndex(pkg.Exports[i].ClassIndex);
                // Debug: log texture-related exports that returned null
                if (className.Contains("Tex", StringComparison.OrdinalIgnoreCase) ||
                    className.Contains("Shader", StringComparison.OrdinalIgnoreCase) ||
                    className.Contains("Material", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine($"  SKIP: '{expName}' ({className}) — ReadTexture returned null");
                }
                continue;
            }

            animInfos.Add(tex);

            if (tex.Mips.Count == 0)
            {
                Console.Error.WriteLine($"  SKIP: '{tex.Name}' ({tex.Format}) — zero mips");
                continue;
            }

            string outputFile = Path.Combine(outputDir, tex.Name + GetExtension(outputFormat));
            if (!overwrite && File.Exists(outputFile))
            {
                skipped++;
                continue;
            }

            try
            {
                if (outputFormat == TextureOutputFormat.Dds)
                {
                    DdsWriter.Write(outputFile, tex);
                }
                else
                {
                    RasterTextureWriter.Write(outputFile, tex, outputFormat);
                }

                converted++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  WARN: Write failed for '{tex.Name}' in {pkg.PackageName}: {ex.Message}");
                failed++;
            }
        }

        string animRoot = Path.GetFullPath(Path.Combine(outputDir, "..", "..", "Data", "TextureAnims"));
        int animGraphs = AnimNextGraphExporter.ExportPackage(pkg, animInfos, animRoot);
        if (animGraphs > 0)
            Console.WriteLine($"  AnimNext: {animGraphs} graph(s) → {animRoot}/{pkg.PackageName}/");

        return TextureConvertResult.Ok(inputPath, outputDir,
            $"Converted {converted} textures, skipped {skipped}, failed {failed}, animGraphs {animGraphs}.");
    }

    private TextureConvertResult ConvertDirectory(string inputDir, string outputRootDir, bool overwrite, TextureOutputFormat outputFormat)
    {
        var utxFiles = Directory.GetFiles(inputDir, "*.utx", SearchOption.AllDirectories);
        int totalConverted = 0;
        int totalSkipped = 0;
        int totalFailed = 0;

        foreach (var file in utxFiles)
        {
            // ConvertSingleFile now creates outputRootDir/<PackageName>/ internally
            var result = ConvertSingleFile(file, outputRootDir, overwrite, outputFormat);
            if (result.Success)
            {
                ParseCounts(result.Message, out var converted, out var skipped, out var failed);
                totalConverted += converted;
                totalSkipped += skipped;
                totalFailed += failed;
            }
        }

        return TextureConvertResult.Ok(inputDir, outputRootDir,
            $"Converted {totalConverted} textures total, skipped {totalSkipped}, failed {totalFailed}. Format: {outputFormat}.");
    }

    private static string GetExtension(TextureOutputFormat outputFormat) => outputFormat switch
    {
        TextureOutputFormat.Dds => ".dds",
        TextureOutputFormat.Png => ".png",
        TextureOutputFormat.Tga => ".tga",
        _ => ".png",
    };

    private static void ParseCounts(string message, out int converted, out int skipped, out int failed)
    {
        converted = ParseTokenAfter(message, "Converted");
        skipped = ParseTokenAfter(message, "skipped");
        failed = ParseTokenAfter(message, "failed");
    }

    private static int ParseTokenAfter(string message, string key)
    {
        var idx = message.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return 0;

        var tail = message.Substring(idx + key.Length).TrimStart();
        var token = tail.Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)[0];
        return int.TryParse(token, out var value) ? value : 0;
    }
}
