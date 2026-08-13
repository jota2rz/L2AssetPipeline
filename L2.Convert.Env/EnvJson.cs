namespace L2.Convert.Env;

/// <summary>
/// JSON contract for Unity <c>JsonUtility</c> (camelCase fields).
/// Mirrors Interlude <c>Env.int</c> + <c>timeenv*.int</c> as consumed by
/// <c>UL2NEnvManager::Load</c> / <c>GetSkyBoxColor</c> / <c>GetHazeColor</c> /
/// <c>GetCloudColor</c> (Engine.dll).
/// </summary>
public sealed class EnvJsonRoot
{
    public EnvSetupJson setup { get; set; } = new();
    public TimeEnvJson[] timeEnvs { get; set; } = [];
}

public sealed class EnvSetupJson
{
    public bool isClock { get; set; }
    public float startTime { get; set; }
    public float timeRatio { get; set; } = 1f;
    public string skyBox { get; set; } = "";
    public string hazeRing { get; set; } = "";
    public int numCloudColor { get; set; }
    public string[] clouds { get; set; } = [];
    public int timeEnvFileNum { get; set; }
    public string[] timeEnvFiles { get; set; } = [];
    /// <summary>Env.int <c>SlopeSunAngle</c> — ANSun Tick rotates dir around UE X (degrees).</summary>
    public float slopeSunAngle { get; set; } = 30f;
    public float shadowTick { get; set; } = 0.1f;
    public float staticLightingAdjust { get; set; } = 4f;
}

public sealed class TimeEnvJson
{
    public int envType { get; set; }
    public string sourceFile { get; set; } = "";
    public EnvColorKeyJson[] skyBoxColor { get; set; } = [];
    public EnvColorKeyJson[] hazeRingColor { get; set; } = [];
    public EnvColorKeyJson[] cloudColor1 { get; set; } = [];
    public EnvColorKeyJson[] cloudColor2 { get; set; } = [];
    public EnvColorKeyJson[] cloudColor3 { get; set; } = [];
    public EnvColorKeyJson[] sunColor { get; set; } = [];
    public EnvScaleKeyJson[] sunScale { get; set; } = [];
    public EnvColorKeyJson[] moonColor { get; set; } = [];
    public EnvScaleKeyJson[] moonScale { get; set; } = [];
    public EnvColorKeyJson[] terrainAmbient { get; set; } = [];
    public EnvColorKeyJson[] actorAmbient { get; set; } = [];
    public EnvColorKeyJson[] staticMeshAmbient { get; set; } = [];
    public EnvColorKeyJson[] bspAmbient { get; set; } = [];
    public EnvHsvKeyJson[] hsvTerrainLight { get; set; } = [];
    public EnvHsvKeyJson[] hsvActorLight { get; set; } = [];
    public EnvHsvKeyJson[] hsvStaticMeshLight { get; set; } = [];
    public EnvHsvKeyJson[] hsvBspLight { get; set; } = [];
}

public sealed class EnvColorKeyJson
{
    public float t { get; set; }
    public int r { get; set; }
    public int g { get; set; }
    public int b { get; set; }
}

public sealed class EnvScaleKeyJson
{
    public float t { get; set; }
    public float s { get; set; }
}

/// <summary>UE byte HSV light key (Engine FGetHSV converts to RGB).</summary>
public sealed class EnvHsvKeyJson
{
    public float t { get; set; }
    public int hue { get; set; }
    public int sat { get; set; }
    public int bri { get; set; }
}
