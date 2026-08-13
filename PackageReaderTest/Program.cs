using System.Text.Json;
using L2.Core.IO;
using L2.UnrealPackageReader;

internal static class Program
{
    private static readonly string[] DefaultExtensions = [".u", ".uax", ".ukx", ".unr", ".usx", ".utx"];

    private static int Main(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintHelp();
            return 0;
        }

        if (args[0].Equals("validate", StringComparison.OrdinalIgnoreCase))
        {
            return ValidateCorpus(args[1..]);
        }

        if (args[0].Equals("dump-materials", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: dump-materials <package-path> <export-name>");
                return 1;
            }

            return DumpMaterials(args[1], args[2]);
        }

        return DumpSinglePackage(args[0]);
    }

    private static int DumpMaterials(string packagePath, string exportName)
    {
        try
        {
            using var pkg = UnrealLoader.LoadPackage(packagePath);
            ExportTableEntry? target = null;
            for (var i = 0; i < pkg.Exports.Count; i++)
            {
                var exp = pkg.Exports[i];
                if (string.Equals(pkg.GetName(exp.ObjectNameIndex), exportName, StringComparison.OrdinalIgnoreCase))
                {
                    target = exp;
                    Console.WriteLine($"Export index: {i}, name: {exportName}, size: {exp.SerialSize}");
                    break;
                }
            }

            if (target is null)
            {
                Console.Error.WriteLine($"Export not found: {exportName}");
                return 1;
            }

            var data = pkg.ReadObjectData(target!);
            Console.WriteLine($"Object first bytes: {ToHex(data, 24)}");
            using var ms = new MemoryStream(data);
            using var r = new UnrealStream(ms, pkg.IsBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian);

            Console.WriteLine("Scanning tagged properties...");
            int propertyCount = 0;
            while (r.Position < r.Length)
            {
                long propStart = r.Position;
                int nameIdx = r.ReadCompactIndex();
                if (nameIdx < 0 || nameIdx >= pkg.Names.Count)
                {
                    Console.WriteLine($"Invalid name index {nameIdx} at {propStart}, stopping.");
                    break;
                }

                string propName = pkg.GetName(nameIdx);
                if (string.Equals(propName, "None", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"Reached None at {propStart}.");
                    break;
                }

                byte info = r.ReadByte();
                byte ptype = (byte)(info & 0x0F);
                int sizePack = info & 0x70;
                bool hasArrayIndex = (info & 0x80) != 0;

                int structNameIdx = -1;
                if (ptype == 10)
                    structNameIdx = r.ReadCompactIndex();

                int size = DeserializePackedSize(r, sizePack);

                int arrayIndex = -1;
                if (hasArrayIndex)
                    arrayIndex = r.ReadCompactIndex();

                long valPos = r.Position;
                long valEnd = valPos + size;
                if (valEnd > r.Length)
                {
                    Console.WriteLine($"Property {propName} overflows buffer at {valPos} size {size}.");
                    break;
                }

                if (string.Equals(propName, "Materials", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine();
                    Console.WriteLine($"Materials property at {propStart}: type={ptype}, size={size}, arrayIndex={arrayIndex}, valueOffset={valPos}");
                    if (structNameIdx >= 0 && structNameIdx < pkg.Names.Count)
                        Console.WriteLine($"Struct type: {pkg.GetName(structNameIdx)}");

                    var raw = new byte[size];
                    Buffer.BlockCopy(data, (int)valPos, raw, 0, size);
                    Console.WriteLine($"Raw bytes ({size}): {ToHex(raw, 128)}");

                    DumpCompactStream(raw);
                    DumpCandidateMaterialLayouts(pkg, raw);
                    Console.WriteLine();
                }

                r.Position = valEnd;
                propertyCount++;
                if (propertyCount > 4096)
                {
                    Console.WriteLine("Property safety stop.");
                    break;
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static void DumpCompactStream(byte[] raw)
    {
        using var ms = new MemoryStream(raw);
        using var r = new UnrealStream(ms, ByteOrder.LittleEndian);
        var values = new List<int>();
        while (r.Position < r.Length)
        {
            long before = r.Position;
            try
            {
                int v = r.ReadCompactIndex();
                values.Add(v);
                if (before == r.Position)
                    break;
            }
            catch
            {
                break;
            }
        }

        Console.WriteLine($"Compact stream values: [{string.Join(", ", values)}]");
    }

    private static void DumpCandidateMaterialLayouts(UnrealPackage pkg, byte[] raw)
    {
        foreach (int trailing in new[] { 16, 4, 0 })
        {
            using var ms = new MemoryStream(raw);
            using var r = new UnrealStream(ms, ByteOrder.LittleEndian);
            try
            {
                int count = r.ReadCompactIndex();
                if (count < 0 || count > 100)
                {
                    Console.WriteLine($"Layout trailing={trailing}: invalid count {count}");
                    continue;
                }

                var refs = new List<int>();
                bool ok = true;
                for (int i = 0; i < count; i++)
                {
                    if (r.Position >= r.Length)
                    {
                        ok = false;
                        break;
                    }

                    int idx = r.ReadCompactIndex();
                    refs.Add(idx);
                    if (r.Position + trailing > r.Length)
                    {
                        ok = false;
                        break;
                    }

                    r.Position += trailing;
                }

                if (!ok)
                {
                    Console.WriteLine($"Layout trailing={trailing}: decode overflow");
                    continue;
                }

                Console.WriteLine($"Layout trailing={trailing}: count={count}, refs={string.Join(", ", refs)}");
                foreach (var idx in refs)
                    Console.WriteLine($"  {idx} => {pkg.ResolveObjectIndex(new ObjectIndex(idx))}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Layout trailing={trailing}: error {ex.Message}");
            }
        }
    }

    private static string ToHex(byte[] data, int maxBytes)
    {
        int count = Math.Min(data.Length, maxBytes);
        var chars = new char[count * 3 + (data.Length > count ? 3 : 0)];
        int ci = 0;
        for (int i = 0; i < count; i++)
        {
            string b = data[i].ToString("X2");
            chars[ci++] = b[0];
            chars[ci++] = b[1];
            chars[ci++] = ' ';
        }

        if (data.Length > count)
        {
            chars[ci++] = '.';
            chars[ci++] = '.';
            chars[ci++] = '.';
        }

        return new string(chars, 0, ci).TrimEnd();
    }

    private static int DeserializePackedSize(UnrealStream r, int sizePack)
    {
        return sizePack switch
        {
            0x00 => 1,
            0x10 => 2,
            0x20 => 4,
            0x30 => 12,
            0x40 => r.ReadByte(),
            0x50 => r.ReadUInt16(),
            0x60 => (r.ReadByte() << 16) | r.ReadUInt16(),
            _ => r.ReadInt32(),
        };
    }

    private static int DumpSinglePackage(string path)
    {
        try
        {
            Console.WriteLine($"Loading: {path}");
            Console.WriteLine();

            using var pkg = UnrealLoader.LoadPackage(path);

            Console.WriteLine(pkg.ToString());
            Console.WriteLine($"  FolderName: {pkg.Summary.FolderName}");
            Console.WriteLine($"  HeaderSize: {pkg.Summary.HeaderSize}");
            Console.WriteLine($"  EngineVersion: {pkg.Summary.EngineVersion}");
            Console.WriteLine($"  CookerVersion: {pkg.Summary.CookerVersion}");
            Console.WriteLine($"  CompressionFlags: 0x{pkg.Summary.CompressionFlags:X8}");
            Console.WriteLine($"  CompressedChunks: {pkg.Summary.CompressedChunks.Count}");
            Console.WriteLine($"  Generations: {pkg.Summary.Generations.Count}");

            Console.WriteLine();
            Console.WriteLine("=== First 10 Name Table Entries ===");
            for (var i = 0; i < Math.Min(10, pkg.Names.Count); i++)
            {
                var n = pkg.Names[i];
                Console.WriteLine($"  [{i}] {n.Name} (Flags=0x{n.Flags:X8})");
            }

            Console.WriteLine();
            Console.WriteLine("=== First 10 Import Table Entries ===");
            for (var i = 0; i < Math.Min(10, pkg.Imports.Count); i++)
            {
                var imp = pkg.Imports[i];
                Console.WriteLine($"  [{i}] {pkg.GetName(imp.ObjectNameIndex)} " +
                                  $"(Class: {pkg.GetName(imp.ClassNameIndex)}, " +
                                  $"Outer: {pkg.ResolveObjectIndex(imp.OuterIndex)})");
            }

            Console.WriteLine();
            Console.WriteLine("=== First 20 Export Table Entries ===");
            for (var i = 0; i < Math.Min(20, pkg.Exports.Count); i++)
            {
                var exp = pkg.Exports[i];
                Console.WriteLine($"  [{i}] {pkg.GetName(exp.ObjectNameIndex)} " +
                                  $"(Class: {pkg.ResolveObjectIndex(exp.ClassIndex)}, " +
                                  $"Super: {pkg.ResolveObjectIndex(exp.SuperIndex)}, " +
                                  $"Size={exp.SerialSize}, Offset=0x{exp.SerialOffset:X8})");
            }

            Console.WriteLine();
            Console.WriteLine("SUCCESS: Package loaded successfully.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static int ValidateCorpus(string[] args)
    {
        var options = ParseOptions(args);
        var root = options.TryGetValue("root", out var rootValue)
            ? rootValue
            : null;
        if (string.IsNullOrWhiteSpace(root))
        {
            Console.Error.WriteLine("Missing --root <interlude-client-dir> (folder that contains maps/, textures/, staticmeshes/, …).");
            return 1;
        }

        var reportPath = options.TryGetValue("report", out var reportValue)
            ? reportValue
            : Path.Combine("PackageReaderTest", "artifacts", "original-interlude-validation.json");

        CorpusFixture? fixture = null;
        if (options.TryGetValue("fixture", out var fixturePath))
        {
            fixture = LoadFixture(fixturePath);
            if (fixture is null)
            {
                Console.Error.WriteLine($"Could not load fixture: {fixturePath}");
                return 1;
            }
        }

        var allowedExtensions = fixture?.Extensions is { Length: > 0 } fixtureExtensions
            ? fixtureExtensions
            : DefaultExtensions;

        var extensionFilter = new HashSet<string>(allowedExtensions, StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"Root directory not found: {root}");
            return 1;
        }

        var files = Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => extensionFilter.Contains(Path.GetExtension(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Console.WriteLine($"Corpus root: {Path.GetFullPath(root)}");
        Console.WriteLine($"Discovered package files: {files.Length}");

        var countsByExtension = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<ValidationFailure>();
        var passed = 0;

        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var ext = Path.GetExtension(file).ToLowerInvariant();
            countsByExtension.TryGetValue(ext, out var count);
            countsByExtension[ext] = count + 1;

            try
            {
                using var pkg = UnrealLoader.LoadPackage(file);
                _ = pkg.Summary.HeaderSize;
                passed++;
            }
            catch (Exception ex)
            {
                failures.Add(new ValidationFailure
                {
                    File = file,
                    ErrorType = ex.GetType().Name,
                    Message = ex.Message,
                });
            }

            if ((i + 1) % 100 == 0 || i == files.Length - 1)
            {
                Console.WriteLine($"Progress: {i + 1}/{files.Length} (passed={passed}, failed={failures.Count})");
            }
        }

        var fixtureErrors = ValidateAgainstFixture(fixture, countsByExtension, files.Length);
        foreach (var fixtureError in fixtureErrors)
        {
            Console.Error.WriteLine($"Fixture mismatch: {fixtureError}");
        }

        var report = new ValidationReport
        {
            TimestampUtc = DateTime.UtcNow,
            Root = Path.GetFullPath(root),
            TotalFiles = files.Length,
            PassedFiles = passed,
            FailedFiles = failures.Count,
            CountsByExtension = countsByExtension.OrderBy(kvp => kvp.Key).ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase),
            FixtureName = fixture?.Name,
            FixtureErrors = fixtureErrors,
            Failures = failures,
        };

        WriteReport(reportPath, report);

        Console.WriteLine();
        Console.WriteLine("=== Validation Summary ===");
        Console.WriteLine($"Passed: {report.PassedFiles}");
        Console.WriteLine($"Failed: {report.FailedFiles}");
        Console.WriteLine($"Fixture errors: {report.FixtureErrors.Count}");
        Console.WriteLine($"Report: {Path.GetFullPath(reportPath)}");

        return report.FailedFiles == 0 && report.FixtureErrors.Count == 0 ? 0 : 1;
    }

    private static List<string> ValidateAgainstFixture(
        CorpusFixture? fixture,
        Dictionary<string, int> discoveredCounts,
        int discoveredTotal)
    {
        var errors = new List<string>();
        if (fixture is null)
        {
            return errors;
        }

        if (fixture.ExpectedTotal is not null && fixture.ExpectedTotal.Value != discoveredTotal)
        {
            errors.Add($"Expected total {fixture.ExpectedTotal.Value} files but discovered {discoveredTotal}.");
        }

        if (fixture.ExpectedCounts is null)
        {
            return errors;
        }

        foreach (var expected in fixture.ExpectedCounts)
        {
            discoveredCounts.TryGetValue(expected.Key, out var discovered);
            if (discovered != expected.Value)
            {
                errors.Add($"Extension '{expected.Key}' expected {expected.Value} but discovered {discovered}.");
            }
        }

        return errors;
    }

    private static CorpusFixture? LoadFixture(string fixturePath)
    {
        if (!File.Exists(fixturePath))
        {
            return null;
        }

        var json = File.ReadAllText(fixturePath);
        return JsonSerializer.Deserialize<CorpusFixture>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
    }

    private static void WriteReport(string reportPath, ValidationReport report)
    {
        var fullPath = Path.GetFullPath(reportPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        File.WriteAllText(fullPath, json);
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

    private static bool IsHelp(string value) =>
        value.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static void PrintHelp()
    {
        Console.WriteLine("PackageReaderTest");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  PackageReaderTest <package-path>");
        Console.WriteLine("  PackageReaderTest validate [--root <path>] [--fixture <fixture.json>] [--report <report.json>]");
    }

    private sealed class CorpusFixture
    {
        public string? Name { get; init; }

        public string[]? Extensions { get; init; }

        public int? ExpectedTotal { get; init; }

        public Dictionary<string, int>? ExpectedCounts { get; init; }
    }

    private sealed class ValidationFailure
    {
        public required string File { get; init; }

        public required string ErrorType { get; init; }

        public required string Message { get; init; }
    }

    private sealed class ValidationReport
    {
        public DateTime TimestampUtc { get; init; }

        public required string Root { get; init; }

        public int TotalFiles { get; init; }

        public int PassedFiles { get; init; }

        public int FailedFiles { get; init; }

        public required Dictionary<string, int> CountsByExtension { get; init; }

        public string? FixtureName { get; init; }

        public required List<string> FixtureErrors { get; init; }

        public required List<ValidationFailure> Failures { get; init; }
    }
}
