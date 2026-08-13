namespace L2.Convert.Map;

/// <summary>
/// CLI: convert Interlude UNR maps to scene JSON + brush/BSP GLB.
/// </summary>
/// <example>
/// dotnet run --project L2.Convert.Map -- ^
///   "<interlude-client>/maps" ^
///   "<unity-project>/Assets/_Project/Art/Maps" --overwrite --filter 16_24,16_25,17_24,17_25
/// </example>
public static class Program
{
    public static int Main(string[] args) => MainInternal(args);

    public static int MainInternal(string[] args)
    {
        if (args.Length < 2 || IsHelp(args[0]))
        {
            PrintHelp();
            return args.Length == 0 || IsHelp(args[0]) ? 0 : 1;
        }

        // Debug: dump all tagged properties of matching actors from a single UNR.
        // L2.Convert.Map --dump-actor <map.unr> <actorNameSubstring>
        if (args[0].Equals("--dump-actor", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 3)
            {
                Console.WriteLine("Usage: L2.Convert.Map --dump-actor <map.unr> <actorNameSubstring>");
                return 1;
            }

            return ActorPropDump.Run(args[1], args[2]);
        }

        string input = args[0];
        string output = args[1];
        bool overwrite = args.Any(a => a.Equals("--overwrite", StringComparison.OrdinalIgnoreCase)
                                       || a.Equals("-f", StringComparison.OrdinalIgnoreCase));

        List<string>? filter = null;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i].Equals("--filter", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                filter = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
            }
            else if (args[i].Equals("--talking-island", StringComparison.OrdinalIgnoreCase))
            {
                filter = MapConverter.TalkingIslandTiles.ToList();
            }
        }

        Console.WriteLine("Map converter");
        Console.WriteLine($"  Input:  {Path.GetFullPath(input)}");
        Console.WriteLine($"  Output: {Path.GetFullPath(output)}");
        Console.WriteLine($"  Overwrite: {overwrite}");
        if (filter != null)
            Console.WriteLine($"  Filter: {string.Join(", ", filter)}");

        var result = new MapConverter().Convert(new MapConvertRequest(input, output, overwrite, filter));
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    private static bool IsHelp(string a) =>
        a is "-h" or "--help" or "/?" or "help";

    private static void PrintHelp()
    {
        Console.WriteLine("""
            L2.Convert.Map — UNR → scene JSON + brush/BSP GLB

            Usage:
              L2.Convert.Map <input> <output> [--overwrite] [--filter 16_24,16_25] [--talking-island]

            Omit --filter / --talking-island to convert every .unr under <input>.

            <input>   Interlude client root, maps/ folder, or a single .unr
            <output>  Destination root (e.g. Assets/_Project/Art/Maps)

            Layout written per map:
              <output>/<Map>/<Map>.scene.json
              <output>/<Map>/Meta/StaticMeshActor.json
              <output>/<Map>/Geometry/bsp.glb   (Level UModel BSP — primary brush visuals)
            """);
    }
}
