namespace L2.Convert.Audio;

/// <summary>
/// CLI: convert Interlude sounds (UAX), music, and voice (OGG/L2SD) into Unity Audio assets.
/// </summary>
/// <example>
/// dotnet run --project L2.Convert.Audio -- ^
///   "<interlude-client>" ^
///   "<unity-project>/Assets/_Project/Audio" --overwrite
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

        string input = args[0];
        string output = args[1];
        bool overwrite = args.Any(a => a.Equals("--overwrite", StringComparison.OrdinalIgnoreCase)
                                       || a.Equals("-f", StringComparison.OrdinalIgnoreCase));

        Console.WriteLine($"Audio converter");
        Console.WriteLine($"  Input:  {Path.GetFullPath(input)}");
        Console.WriteLine($"  Output: {Path.GetFullPath(output)}");
        Console.WriteLine($"  Overwrite: {overwrite}");

        var converter = new AudioConverter();
        var result = converter.Convert(new AudioConvertRequest(input, output, overwrite));
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    private static bool IsHelp(string a) =>
        a is "-h" or "--help" or "/?" or "help";

    private static void PrintHelp()
    {
        Console.WriteLine("""
            L2.Convert.Audio — UAX→WAV + L2SD/OGG→OGG (legacy Vorbis→WAV for Unity)

            Usage:
              L2.Convert.Audio <input> <output> [--overwrite]

            <input>   Interlude client root (with sounds/, music/, Voice/) or a single .uax/.ogg
            <output>  Destination root (e.g. Assets/_Project/Audio)

            Layout written:
              <output>/sounds/<Package>/<Sound>.wav
              <output>/music/<name>.ogg|.wav   (WAV when FSBTool cannot decode legacy Vorbis)
              <output>/voice/<name>.ogg|.wav   (plus voice/*.uax packages)
            """);
    }
}
