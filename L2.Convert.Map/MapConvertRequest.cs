namespace L2.Convert.Map;

/// <summary>
/// Convert Interlude UNR maps to scene JSON + BSP/brush GLB under Art/Maps.
/// </summary>
public sealed record MapConvertRequest(
    string InputPath,
    string OutputPath,
    bool Overwrite = false,
    IReadOnlyList<string>? Filter = null);
