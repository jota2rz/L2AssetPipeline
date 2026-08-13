namespace L2.Convert.Env;

/// <summary>
/// Decrypt Interlude <c>Env.int</c> + <c>timeenv*.int</c> (Lineage2Ver111 XOR 0xAC)
/// and emit Unity JSON under <c>Assets/_Project/Data/Env/</c>.
/// </summary>
/// <example>
/// dotnet run --project L2.Convert.Env -- ^
///   "<interlude-client>" ^
///   "<unity-project>/Assets/_Project/Data/Env" --overwrite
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
        bool overwrite = HasFlag(args, "--overwrite") || HasFlag(args, "-f");

        Console.WriteLine("ENV converter");
        Console.WriteLine($"  Input:    {Path.GetFullPath(input)}");
        Console.WriteLine($"  Output:   {Path.GetFullPath(output)}");
        Console.WriteLine($"  Overwrite:{overwrite}");

        var result = new EnvConverter().Convert(new EnvConvertRequest(input, output, overwrite));
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    static bool IsHelp(string a) => a is "-h" or "--help" or "/?" or "help";

    static bool HasFlag(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    static void PrintHelp()
    {
        Console.WriteLine("""
            L2.Convert.Env — Interlude Env.int + timeenv*.int → JSON

              L2.Convert.Env <client-or-system-dir> <output-dir> [--overwrite]

            Decrypts Lineage2Ver111 (XOR 0xAC) INI and writes env.json plus per-file
            timeenvN.json. Unity L2EnvClock samples SkyBox/Haze/Cloud colors by hour.
            """);
    }
}
