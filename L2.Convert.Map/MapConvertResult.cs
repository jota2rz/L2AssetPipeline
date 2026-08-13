namespace L2.Convert.Map;

public sealed class MapConvertResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public string InputPath { get; init; } = "";
    public string OutputPath { get; init; } = "";
    public int MapsConverted { get; init; }
    public int MapsSkipped { get; init; }
    public int MapsFailed { get; init; }
    public int StaticMeshActors { get; init; }
    public int BrushActors { get; init; }
    public int PolysMeshes { get; init; }
    public int SkinOverrides { get; init; }

    public static MapConvertResult Ok(
        string input, string output, string message,
        int converted, int skipped, int failed,
        int sma, int brushes, int polys, int skins) => new()
    {
        Success = true,
        Message = message,
        InputPath = input,
        OutputPath = output,
        MapsConverted = converted,
        MapsSkipped = skipped,
        MapsFailed = failed,
        StaticMeshActors = sma,
        BrushActors = brushes,
        PolysMeshes = polys,
        SkinOverrides = skins,
    };

    public static MapConvertResult Fail(string input, string output, string message) => new()
    {
        Success = false,
        Message = message,
        InputPath = input,
        OutputPath = output,
    };
}
