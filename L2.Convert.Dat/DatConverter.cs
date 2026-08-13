using L2.Convert.Dat.Crypto;
using L2.Convert.Dat.Export;
using L2.Convert.Dat.Parse;
using L2.Convert.Dat.Schema;

namespace L2.Convert.Dat;

public sealed record DatConvertRequest(
    string InputPath,
    string OutputPath,
    string SchemaRoot,
    string ScriptGuid,
    bool Overwrite,
    bool ValidateFixtures,
    string? FixtureDir);

public sealed class DatConvertResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public int Converted { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
    public int FixtureMatches { get; init; }
    public int FixtureMismatches { get; init; }

    public static DatConvertResult Ok(string msg, int converted, int skipped, int failed, int fixOk, int fixBad) =>
        new()
        {
            Success = failed == 0,
            Message = msg,
            Converted = converted,
            Skipped = skipped,
            Failed = failed,
            FixtureMatches = fixOk,
            FixtureMismatches = fixBad,
        };

    public static DatConvertResult Fail(string msg) =>
        new() { Success = false, Message = msg };
}

public sealed class DatConverter
{
    /// <summary>Key Interlude tables from plan P1.7.</summary>
    public static readonly string[] KeyTables =
    [
        "npcgrp.dat",
        "armorgrp.dat",
        "weapongrp.dat",
        "chargrp.dat",
        "skillgrp.dat",
        "skillsoundgrp.dat",
        "mobskillanimgrp.dat",
        "musicinfo.dat",
        "itemname-e.dat",
    ];

    public DatConvertResult Convert(DatConvertRequest request)
    {
        string input = Path.GetFullPath(request.InputPath);
        string output = Path.GetFullPath(request.OutputPath);
        string schemas = Path.GetFullPath(request.SchemaRoot);

        if (!Directory.Exists(schemas))
            return DatConvertResult.Fail($"Schema root not found: {schemas}");

        SchemaCatalog catalog;
        try
        {
            catalog = SchemaCatalog.Load(schemas);
        }
        catch (Exception ex)
        {
            return DatConvertResult.Fail($"Schema load failed: {ex.Message}");
        }

        var files = new List<string>();
        if (File.Exists(input) && input.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
        {
            files.Add(input);
        }
        else if (Directory.Exists(input))
        {
            string systemDir = Directory.Exists(Path.Combine(input, "system"))
                ? Path.Combine(input, "system")
                : input;

            foreach (string name in KeyTables)
            {
                string path = Path.Combine(systemDir, name);
                if (File.Exists(path))
                    files.Add(path);
                else
                    Console.WriteLine($"  WARN: missing key table {name}");
            }
        }
        else
        {
            return DatConvertResult.Fail($"Input not found: {input}");
        }

        Directory.CreateDirectory(output);
        var reader = new DescriptorReader();
        int converted = 0, skipped = 0, failed = 0, fixOk = 0, fixBad = 0;

        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            string tableKey = Path.GetFileNameWithoutExtension(name);
            string assetName = tableKey.Replace('-', '_');

            try
            {
                Descriptor? desc = catalog.Resolve(name);
                if (desc is null)
                {
                    Console.WriteLine($"  FAIL {name}: no Interlude schema link");
                    failed++;
                    continue;
                }

                string outAsset = Path.Combine(output, assetName + ".asset");
                if (!request.Overwrite && File.Exists(outAsset))
                {
                    skipped++;
                    continue;
                }

                byte[] decrypted = L2EncDec.DecodeFile(file);

                if (request.ValidateFixtures && !string.IsNullOrEmpty(request.FixtureDir))
                {
                    string fixture = Path.Combine(request.FixtureDir, name);
                    if (File.Exists(fixture))
                    {
                        byte[] expected = File.ReadAllBytes(fixture);
                        if (decrypted.AsSpan().SequenceEqual(expected))
                        {
                            fixOk++;
                            Console.WriteLine($"  FIXTURE OK  {name} ({decrypted.Length} bytes)");
                        }
                        else
                        {
                            fixBad++;
                            Console.WriteLine($"  FIXTURE BAD {name}: got {decrypted.Length}, expected {expected.Length}");
                        }
                    }
                }

                DatParseResult parsed = reader.Parse(assetName, desc, decrypted);
                if (!parsed.SafePackageOk)
                {
                    Console.WriteLine($"  WARN {name}: leftover bytes {parsed.BytesTotal - parsed.BytesConsumed} (safePackage)");
                }

                UnityDatAssetWriter.WriteTable(
                    output,
                    assetName,
                    parsed.Version,
                    parsed.Rows,
                    request.ScriptGuid);

                // Also write L2ClientDat-style text for spot diffs.
                string txtPath = Path.Combine(output, assetName + ".txt");
                File.WriteAllText(txtPath, parsed.Text);

                Console.WriteLine($"  OK {name} → {assetName}.asset  rows={parsed.Rows.Count} ver={parsed.Version} consumed={parsed.BytesConsumed}/{parsed.BytesTotal}");
                converted++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  FAIL {name}: {ex.Message}");
                failed++;
            }
        }

        string msg =
            $"DAT convert: {converted} written, {skipped} skipped, {failed} failed" +
            (request.ValidateFixtures ? $"; fixtures {fixOk} match / {fixBad} mismatch" : "") +
            $" → {output}";

        return DatConvertResult.Ok(msg, converted, skipped, failed, fixOk, fixBad);
    }
}
