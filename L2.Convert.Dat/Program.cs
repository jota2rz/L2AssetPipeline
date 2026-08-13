using System.Text;
using L2.Convert.Dat.Export;

namespace L2.Convert.Dat;

/// <summary>
/// CLI: decrypt Interlude system/*.dat (Lineage2Ver413) and parse via L2ClientDat schemas
/// into Unity ScriptableObject assets under Assets/_Project/Data/.
/// </summary>
/// <example>
/// dotnet run --project L2.Convert.Dat -- ^
///   "<interlude-client>" ^
///   "<unity-project>/Assets/_Project/Data" --overwrite --validate-fixtures --fixtures <decrypted-dat-dir>
/// </example>
public static class Program
{
    public static int Main(string[] args) => MainInternal(args);

    public static int MainInternal(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        if (args.Length < 2 || IsHelp(args[0]))
        {
            PrintHelp();
            return args.Length == 0 || IsHelp(args[0]) ? 0 : 1;
        }

        string input = args[0];
        string output = args[1];
        bool overwrite = HasFlag(args, "--overwrite") || HasFlag(args, "-f");
        bool validate = HasFlag(args, "--validate-fixtures");

        string schemaRoot = GetOption(args, "--schemas")
            ?? Path.Combine(AppContext.BaseDirectory, "schemas");
        if (!Directory.Exists(schemaRoot))
        {
            // Dev: schemas next to project
            string alt = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "schemas"));
            if (Directory.Exists(alt))
                schemaRoot = alt;
        }

        string? fixtureDir = GetOption(args, "--fixtures");

        string scriptGuid = GetOption(args, "--script-guid")
            ?? ReadScriptGuid()
            ?? "e2c9eff66cd974b98597bd1a3464d112";

        Console.WriteLine("DAT converter");
        Console.WriteLine($"  Input:    {Path.GetFullPath(input)}");
        Console.WriteLine($"  Output:   {Path.GetFullPath(output)}");
        Console.WriteLine($"  Schemas:  {Path.GetFullPath(schemaRoot)}");
        Console.WriteLine($"  Overwrite:{overwrite}");
        if (validate)
            Console.WriteLine($"  Fixtures: {fixtureDir ?? "(none — pass --fixtures)"}");

        var result = new DatConverter().Convert(new DatConvertRequest(
            input,
            output,
            schemaRoot,
            scriptGuid,
            overwrite,
            validate,
            fixtureDir));

        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    private static bool IsHelp(string a) => a is "-h" or "--help" or "/?" or "help";

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string? ReadScriptGuid()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "script-guid.txt"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "script-guid.txt")),
        ];
        foreach (string path in candidates)
        {
            if (File.Exists(path))
                return File.ReadAllText(path).Trim();
        }
        return null;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            L2.Convert.Dat — Interlude DAT decrypt + schema parse → Unity assets

            Usage:
              L2.Convert.Dat <input> <output> [--overwrite] [--validate-fixtures]
                            [--schemas <dir>] [--fixtures <dir>] [--script-guid <guid>]

            <input>   Interlude client root (system/*.dat) or a single .dat
            <output>  Destination (e.g. Assets/_Project/Data)

            Key tables: npcgrp, armorgrp, weapongrp, chargrp, skillgrp,
                        skillsoundgrp, mobskillanimgrp, musicinfo, itemname-e
            """);
    }
}
