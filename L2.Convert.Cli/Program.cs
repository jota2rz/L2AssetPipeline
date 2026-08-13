using System.Globalization;
using L2.Convert.Texture;
using L2.Convert.Mesh;
using L2.Convert.Audio;
using L2.Convert.Dat;
using L2.Convert.Env;
using L2.Convert.Map;

namespace L2.Convert.Cli;

internal static class Program
{
    private static readonly string[] SupportedConverters =
    [
        "texture",
        "mesh",
        "animation",
        "audio",
        "map",
        "dat",
        "env",
        "scriptmeta",
    ];

    public static int Main(string[] args)
    {
        if (args.Length == 0 || IsHelpRequest(args[0]))
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].Trim().ToLowerInvariant();
        return command switch
        {
            "list" => ListConverters(),
            "convert" => Convert(args[1..]),
            _ => FailWithMessage($"Unknown command '{args[0]}'. Run 'l2convert --help' for usage."),
        };
    }

    private static int Convert(string[] args)
    {
        if (args.Length == 0)
        {
            return FailWithMessage("Missing converter name. Example: l2convert convert texture --input <dir> --output <dir>");
        }

        var converter = args[0].Trim().ToLowerInvariant();
        if (!SupportedConverters.Contains(converter, StringComparer.Ordinal))
        {
            return FailWithMessage($"Unsupported converter '{converter}'. Run 'l2convert list' to see supported converters.");
        }

        var options = ParseOptions(args[1..]);
        if (!options.TryGetValue("input", out var input) || string.IsNullOrWhiteSpace(input))
        {
            return FailWithMessage("Missing required option '--input <path>'.");
        }

        if (!options.TryGetValue("output", out var output) || string.IsNullOrWhiteSpace(output))
        {
            return FailWithMessage("Missing required option '--output <path>'.");
        }

        Console.WriteLine($"[{DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture)}] Converter: {converter}");
        Console.WriteLine($"Input:  {Path.GetFullPath(input)}");
        Console.WriteLine($"Output: {Path.GetFullPath(output)}");

        options.TryGetValue("format", out var format);
        if (string.IsNullOrWhiteSpace(format))
        {
            format = converter == "mesh" ? "glb" : "tga";
        }

        if (!TryParseOutputFormat(converter, format, out var outputFormatStr))
        {
            return FailWithMessage($"Invalid '--format {format}' for converter '{converter}'. Run 'l2convert list' for details.");
        }

        Console.WriteLine($"Format: {format}");

        var result = RunConverter(converter, input, output, format, options);
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    private static ConversionResult RunConverter(string converter, string input, string output, string format, IReadOnlyDictionary<string, string> options)
    {
        return converter switch
        {
            "texture" => ConvertTexture(input, output, format, options),
            "mesh" => ConvertMesh(input, output, options),
            "audio" => ConvertAudio(input, output, options),
            "dat" => ConvertDat(input, output, options),
            "env" => ConvertEnv(input, output, options),
            "map" => ConvertMap(input, output, options),
            _ => ConversionResult.Fail(input, output, $"Converter '{converter}' is not yet implemented."),
        };
    }

    private static ConversionResult ConvertEnv(string input, string output, IReadOnlyDictionary<string, string> options)
    {
        bool overwrite = false;
        if (options.TryGetValue("overwrite", out var overwriteRaw)
            && bool.TryParse(overwriteRaw, out var parsedOverwrite))
        {
            overwrite = parsedOverwrite;
        }

        var envResult = new EnvConverter().Convert(new EnvConvertRequest(input, output, overwrite));
        return envResult.Success
            ? ConversionResult.Ok(input, output, envResult.Message)
            : ConversionResult.Fail(input, output, envResult.Message);
    }

    private static ConversionResult ConvertMap(string input, string output, IReadOnlyDictionary<string, string> options)
    {
        bool overwrite = false;
        if (options.TryGetValue("overwrite", out var overwriteRaw)
            && bool.TryParse(overwriteRaw, out var parsedOverwrite))
        {
            overwrite = parsedOverwrite;
        }

        List<string>? filter = null;
        if (options.TryGetValue("filter", out var filterRaw) && !string.IsNullOrWhiteSpace(filterRaw))
        {
            filter = filterRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }
        else if (options.TryGetValue("talking-island", out var ti)
                 && bool.TryParse(ti, out var useTi)
                 && useTi)
        {
            filter = MapConverter.TalkingIslandTiles.ToList();
        }

        var mapResult = new MapConverter().Convert(new MapConvertRequest(input, output, overwrite, filter));
        return mapResult.Success
            ? ConversionResult.Ok(input, output, mapResult.Message)
            : ConversionResult.Fail(input, output, mapResult.Message);
    }

    private static ConversionResult ConvertDat(string input, string output, IReadOnlyDictionary<string, string> options)
    {
        bool overwrite = false;
        if (options.TryGetValue("overwrite", out var overwriteRaw)
            && bool.TryParse(overwriteRaw, out var parsedOverwrite))
        {
            overwrite = parsedOverwrite;
        }

        bool validate = options.TryGetValue("validate-fixtures", out var v)
            && bool.TryParse(v, out var parsedValidate)
            && parsedValidate;

        string schemaRoot = options.TryGetValue("schemas", out var s) && !string.IsNullOrWhiteSpace(s)
            ? s
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "L2.Convert.Dat", "schemas"));

        string? fixtureDir = options.TryGetValue("fixtures", out var f) && !string.IsNullOrWhiteSpace(f)
            ? f
            : null;

        string scriptGuid = options.TryGetValue("script-guid", out var g) && !string.IsNullOrWhiteSpace(g)
            ? g
            : "e2c9eff66cd974b98597bd1a3464d112";

        var datResult = new DatConverter().Convert(new DatConvertRequest(
            input, output, schemaRoot, scriptGuid, overwrite, validate, fixtureDir));

        return datResult.Success
            ? ConversionResult.Ok(input, output, datResult.Message)
            : ConversionResult.Fail(input, output, datResult.Message);
    }

    private static ConversionResult ConvertAudio(string input, string output, IReadOnlyDictionary<string, string> options)
    {
        bool overwrite = false;
        if (options.TryGetValue("overwrite", out var overwriteRaw)
            && bool.TryParse(overwriteRaw, out var parsedOverwrite))
        {
            overwrite = parsedOverwrite;
        }

        var audioConverter = new AudioConverter();
        var audioResult = audioConverter.Convert(new AudioConvertRequest(input, output, overwrite));
        return audioResult.Success
            ? ConversionResult.Ok(input, output, audioResult.Message)
            : ConversionResult.Fail(input, output, audioResult.Message);
    }

    private static ConversionResult ConvertTexture(string input, string output, string format, IReadOnlyDictionary<string, string> options)
    {
        if (!TryParseTextureOutputFormat(format, out var outputFormat))
        {
            return ConversionResult.Fail(input, output, $"Invalid texture format '{format}'. Supported: dds, png, tga.");
        }

        bool overwrite = false;
        if (options.TryGetValue("overwrite", out var overwriteRaw)
            && bool.TryParse(overwriteRaw, out var parsedOverwrite))
        {
            overwrite = parsedOverwrite;
        }

        var texConverter = new TextureConverter();
        var texResult = texConverter.Convert(new TextureConvertRequest(input, output, overwrite, outputFormat));
        return new ConversionResult(texResult.Success, texResult.Message);
    }

    private static ConversionResult ConvertMesh(string input, string output, IReadOnlyDictionary<string, string> options)
    {
        options.TryGetValue("meta", out var metaDir);
        if (string.IsNullOrWhiteSpace(metaDir))
            options.TryGetValue("material-meta-dir", out metaDir);

        options.TryGetValue("texture-dir", out var textureDir);
        if (string.IsNullOrWhiteSpace(textureDir))
            options.TryGetValue("textures", out textureDir);

        options.TryGetValue("texture-asset-root", out var textureAssetRoot);
        if (string.IsNullOrWhiteSpace(textureAssetRoot))
            textureAssetRoot = textureDir;

        options.TryGetValue("systexture-dir", out var systextureDir);

        var meshArgs = new List<string> { input, output };
        if (!string.IsNullOrWhiteSpace(metaDir) || !string.IsNullOrWhiteSpace(textureDir))
            meshArgs.Add(metaDir ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(textureDir))
            meshArgs.Add(textureDir);
        if (!string.IsNullOrWhiteSpace(textureAssetRoot))
            meshArgs.Add(textureAssetRoot);
        if (!string.IsNullOrWhiteSpace(systextureDir))
            meshArgs.Add(systextureDir);

        int exitCode = global::L2.Convert.Mesh.Program.MainInternal(meshArgs.ToArray());
        return exitCode == 0
            ? ConversionResult.Ok(input, output, "Mesh conversion complete.")
            : ConversionResult.Fail(input, output, $"Mesh conversion exited with code {exitCode}.");
    }

    private static bool TryParseOutputFormat(string converter, string? format, out string outputFormat)
    {
        outputFormat = converter == "mesh" ? "glb" : "tga";
        if (string.IsNullOrWhiteSpace(format))
            return true;

        return converter switch
        {
            "texture" => format is "dds" or "png" or "tga",
            "mesh" => format is "glb" or "fbx",
            _ => true,
        };
    }

    private record ConversionResult(bool Success, string Message)
    {
        public static ConversionResult Ok(string input, string output, string detail) =>
            new(true, $"[OK] {detail}");

        public static ConversionResult Fail(string input, string output, string detail) =>
            new(false, $"[FAIL] {detail}");
    }

    private static bool TryParseTextureOutputFormat(string? format, out TextureOutputFormat outputFormat)
    {
        outputFormat = TextureOutputFormat.Tga;
        if (string.IsNullOrWhiteSpace(format))
        {
            return true;
        }

        return format.Trim().ToLowerInvariant() switch
        {
            "dds" => (outputFormat = TextureOutputFormat.Dds) == TextureOutputFormat.Dds,
            "png" => (outputFormat = TextureOutputFormat.Png) == TextureOutputFormat.Png,
            "tga" => (outputFormat = TextureOutputFormat.Tga) == TextureOutputFormat.Tga,
            _ => false,
        };
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = token[2..].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = "true";
                continue;
            }

            options[key] = args[i + 1];
            i++;
        }

        return options;
    }

    private static int ListConverters()
    {
        Console.WriteLine("Supported converters:");
        foreach (var converter in SupportedConverters)
        {
            Console.WriteLine($"- {converter}");
        }

        return 0;
    }

    private static bool IsHelpRequest(string value) =>
        value.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static int FailWithMessage(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("L2.Convert.Cli - Batch conversion entry point for L2 asset pipeline.");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  l2convert list");
        Console.WriteLine("  l2convert convert <converter> --input <path> --output <path> [--format dds|png|tga]");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  l2convert list");
        Console.WriteLine("  l2convert convert texture --input <interlude>/textures --output <out>/Textures --format png");
        Console.WriteLine("  l2convert convert mesh --input <interlude>/staticmeshes --output <out>/StaticMeshes --meta <out>/Data/Materials --texture-dir <out>/Textures");
    }
}