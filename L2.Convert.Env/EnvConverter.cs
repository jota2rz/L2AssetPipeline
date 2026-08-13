using System.Text.Json;
using L2.Convert.Dat.Crypto;

namespace L2.Convert.Env;

public sealed class EnvConvertRequest
{
    public EnvConvertRequest(string inputPath, string outputPath, bool overwrite)
    {
        InputPath = inputPath;
        OutputPath = outputPath;
        Overwrite = overwrite;
    }

    public string InputPath { get; }
    public string OutputPath { get; }
    public bool Overwrite { get; }
}

public sealed class EnvConvertResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";

    public static EnvConvertResult Ok(string msg) => new() { Success = true, Message = msg };
    public static EnvConvertResult Fail(string msg) => new() { Success = false, Message = msg };
}

public sealed class EnvConverter
{
    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public EnvConvertResult Convert(EnvConvertRequest request)
    {
        string input = Path.GetFullPath(request.InputPath);
        string output = Path.GetFullPath(request.OutputPath);

        string? envPath = ResolveEnvInt(input);
        if (envPath == null)
            return EnvConvertResult.Fail($"Env.int not found under '{input}'.");

        string systemDir = Path.GetDirectoryName(envPath)!;
        Directory.CreateDirectory(output);

        string combinedPath = Path.Combine(output, "env.json");
        if (!request.Overwrite && File.Exists(combinedPath))
            return EnvConvertResult.Fail($"Exists (pass --overwrite): {combinedPath}");

        byte[] envBytes = L2EncDec.DecodeFile(envPath);
        var envDoc = IntIniParser.Parse(IntIniParser.DecodeToText(envBytes));
        var setup = ReadSetup(envDoc, systemDir);

        var timeEnvs = new List<TimeEnvJson>();
        foreach (string fileName in setup.timeEnvFiles)
        {
            string? path = FindSibling(systemDir, fileName);
            if (path == null || !File.Exists(path))
            {
                Console.WriteLine($"  warn: missing time env '{fileName}'");
                continue;
            }

            byte[] bytes = L2EncDec.DecodeFile(path);
            var doc = IntIniParser.Parse(IntIniParser.DecodeToText(bytes));
            timeEnvs.Add(ReadTimeEnv(doc, Path.GetFileName(path)));
        }

        var root = new EnvJsonRoot
        {
            setup = setup,
            timeEnvs = timeEnvs.ToArray(),
        };

        string json = JsonSerializer.Serialize(root, JsonOpts);
        File.WriteAllText(combinedPath, json);

        foreach (var te in timeEnvs)
        {
            string leaf = Path.GetFileNameWithoutExtension(te.sourceFile).ToLowerInvariant() + ".json";
            File.WriteAllText(Path.Combine(output, leaf), JsonSerializer.Serialize(te, JsonOpts));
        }

        return EnvConvertResult.Ok(
            $"Wrote {combinedPath} (setup + {timeEnvs.Count} timeenv, clouds={setup.numCloudColor}).");
    }

    static EnvSetupJson ReadSetup(IntIniParser.Document doc, string systemDir)
    {
        var setup = new EnvSetupJson();
        if (IntIniParser.TryGetBool(doc, "EnvSetup", "IsClock", out bool clock))
            setup.isClock = clock;
        if (IntIniParser.TryGetFloat(doc, "EnvSetup", "StartTime", out float start))
            setup.startTime = start;
        if (IntIniParser.TryGetFloat(doc, "EnvSetup", "TimeRatio", out float ratio))
            setup.timeRatio = ratio;
        if (IntIniParser.TryGet(doc, "EnvSetup", "SKYBOX", out string sky))
            setup.skyBox = sky;
        if (IntIniParser.TryGet(doc, "EnvSetup", "HAZERING", out string haze))
            setup.hazeRing = haze;
        if (IntIniParser.TryGetInt(doc, "EnvSetup", "NumCloudColor", out int nCloud))
            setup.numCloudColor = nCloud;

        var clouds = new List<string>();
        for (int i = 1; i <= Math.Max(setup.numCloudColor, 8); i++)
        {
            if (IntIniParser.TryGet(doc, "EnvSetup", "CLOUD" + i, out string c)
                || IntIniParser.TryGet(doc, "EnvSetup", "Cloud" + i, out c))
            {
                if (!string.IsNullOrWhiteSpace(c))
                    clouds.Add(c.Trim());
            }
            else if (i > setup.numCloudColor)
                break;
        }

        setup.clouds = clouds.ToArray();
        if (setup.numCloudColor <= 0)
            setup.numCloudColor = clouds.Count;

        if (IntIniParser.TryGetInt(doc, "EnvSetup", "TimeEnvFileNum", out int nFiles))
            setup.timeEnvFileNum = nFiles;

        if (IntIniParser.TryGetFloat(doc, "EnvSetup", "SlopeSunAngle", out float slope))
            setup.slopeSunAngle = slope;
        if (IntIniParser.TryGetFloat(doc, "EnvSetup", "ShadowTick", out float shadowTick))
            setup.shadowTick = shadowTick;
        if (IntIniParser.TryGetFloat(doc, "EnvSetup", "StaticLightingAdjust", out float sla))
            setup.staticLightingAdjust = sla;

        var files = new List<string>();
        int limit = Math.Max(setup.timeEnvFileNum, 0);
        for (int i = 0; i < Math.Max(limit, 8); i++)
        {
            if (IntIniParser.TryGet(doc, "EnvSetup", "TimeEnvFileName" + i, out string fn)
                && !string.IsNullOrWhiteSpace(fn))
            {
                files.Add(fn.Trim());
            }
            else if (i >= limit)
                break;
        }

        if (files.Count == 0)
        {
            foreach (string fallback in new[] { "timeenv0.int", "timeenv1.int", "timeenv2.int", "timeenv3.int" })
            {
                string? path = FindSibling(systemDir, fallback);
                if (path != null)
                    files.Add(Path.GetFileName(path));
            }
        }

        setup.timeEnvFiles = files.ToArray();
        if (setup.timeEnvFileNum <= 0)
            setup.timeEnvFileNum = files.Count;
        return setup;
    }

    static TimeEnvJson ReadTimeEnv(IntIniParser.Document doc, string sourceFile)
    {
        int envType = 0;
        IntIniParser.TryGetInt(doc, "EnvType", "EnvType", out envType);
        return new TimeEnvJson
        {
            envType = envType,
            sourceFile = sourceFile,
            skyBoxColor = ToColorJson(IntIniParser.ReadColorKeys(doc, "SkyBoxColor")),
            hazeRingColor = ToColorJson(IntIniParser.ReadColorKeys(doc, "HazeringColor")),
            cloudColor1 = ToColorJson(IntIniParser.ReadColorKeys(doc, "CloudColor1")),
            cloudColor2 = ToColorJson(IntIniParser.ReadColorKeys(doc, "CloudColor2")),
            cloudColor3 = ToColorJson(IntIniParser.ReadColorKeys(doc, "CloudColor3")),
            sunColor = ToColorJson(IntIniParser.ReadColorKeys(doc, "SunColor")),
            sunScale = ToScaleJson(IntIniParser.ReadScaleKeys(doc, "SunScale")),
            moonColor = ToColorJson(IntIniParser.ReadColorKeys(doc, "MoonColor")),
            moonScale = ToScaleJson(IntIniParser.ReadScaleKeys(doc, "MoonScale")),
            terrainAmbient = ToColorJson(IntIniParser.ReadColorKeys(doc, "TerrainAmbient")),
            actorAmbient = ToColorJson(IntIniParser.ReadColorKeys(doc, "ActorAmbient")),
            staticMeshAmbient = ToColorJson(IntIniParser.ReadColorKeys(doc, "StaticMeshAmbient")),
            bspAmbient = ToColorJson(IntIniParser.ReadColorKeys(doc, "BSPAmbient")),
            hsvTerrainLight = ToHsvJson(IntIniParser.ReadHsvKeys(doc, "HSVTerrainLight")),
            hsvActorLight = ToHsvJson(IntIniParser.ReadHsvKeys(doc, "HSVActorLight")),
            hsvStaticMeshLight = ToHsvJson(IntIniParser.ReadHsvKeys(doc, "HSVStaticMeshLight")),
            hsvBspLight = ToHsvJson(IntIniParser.ReadHsvKeys(doc, "HSVBSPLight")),
        };
    }

    static EnvColorKeyJson[] ToColorJson(List<IntIniParser.ColorKey> keys) =>
        keys.Select(k => new EnvColorKeyJson { t = k.T, r = k.R, g = k.G, b = k.B }).ToArray();

    static EnvScaleKeyJson[] ToScaleJson(List<IntIniParser.ScaleKey> keys) =>
        keys.Select(k => new EnvScaleKeyJson { t = k.T, s = k.S }).ToArray();

    static EnvHsvKeyJson[] ToHsvJson(List<IntIniParser.HsvKey> keys) =>
        keys.Select(k => new EnvHsvKeyJson { t = k.T, hue = k.Hue, sat = k.Sat, bri = k.Bri }).ToArray();

    static string? ResolveEnvInt(string input)
    {
        if (File.Exists(input)
            && Path.GetFileName(input).Equals("Env.int", StringComparison.OrdinalIgnoreCase))
            return input;

        string[] candidates =
        [
            Path.Combine(input, "Env.int"),
            Path.Combine(input, "system", "Env.int"),
        ];
        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        return null;
    }

    static string? FindSibling(string systemDir, string fileName)
    {
        string direct = Path.Combine(systemDir, fileName);
        if (File.Exists(direct))
            return direct;

        string? match = Directory.EnumerateFiles(systemDir)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        return match;
    }
}
