using System.Text.Json;
using L2.Convert.Map;
using L2.UnrealPackageReader;

// Census of Interlude .unr Level BSP PolyFlags (Talking Island tiles, or --all).
// Counts kept vs skipped faces vs FINDINGS.md map rules. Writes audit-gh-map-report.json.
// Does not convert; run L2.Convert.Map for scene JSON + bsp.glb.
var mapsRoot = args.FirstOrDefault(a => !a.StartsWith('-'));
if (string.IsNullOrWhiteSpace(mapsRoot))
{
    Console.WriteLine("Usage: AuditGhMap <interlude-maps-dir> [--all]");
    return;
}

string[] ti = ["16_24", "16_25", "17_24", "17_25"];
var filter = args.Any(a => a == "--all")
    ? null
    : ti.ToHashSet(StringComparer.OrdinalIgnoreCase);

const uint PfInvisible = 0x1;
const uint PfTranslucent = 0x4;
const uint PfNotSolid = 0x8;
const uint PfFakeBackdrop = 0x80;
const uint PfPortal = 0x04000000;
const uint PfUnlit = 0x00400000;

bool IsWater(string? m) =>
    !string.IsNullOrEmpty(m)
    && (m.Contains("WaterSurfaceShaderSet", StringComparison.OrdinalIgnoreCase)
        || m.Contains("WaterShader", StringComparison.OrdinalIgnoreCase));

bool IsSky(string? m) =>
    !string.IsNullOrEmpty(m)
    && m.Contains("L2_Skies.", StringComparison.OrdinalIgnoreCase);

bool WouldSkip(uint flags, string? material)
{
    if (IsSky(material)) return true;
    // Match BspTriangulator.IsZoneSkyPortalMaterial — unflagged g_01 olive sheet.
    if (!string.IsNullOrEmpty(material)
        && material.Contains("T_texture", StringComparison.OrdinalIgnoreCase)
        && material.Contains("g_01", StringComparison.OrdinalIgnoreCase))
        return true;

    if (IsWater(material))
        flags &= ~PfFakeBackdrop;

    uint skip = PfInvisible | PfPortal | PfFakeBackdrop;
    if ((flags & skip) != 0) return true;

    if ((flags & PfUnlit) != 0)
    {
        if ((flags & PfPortal) != 0) return true;
        if (!string.IsNullOrEmpty(material)
            && material.Contains("ZonePortal", StringComparison.OrdinalIgnoreCase))
            return true;
    }

    return false;
}

var verHist = new SortedDictionary<string, int>(StringComparer.Ordinal);
int maps = 0, surfs = 0, skipped = 0, kept = 0;
int inv = 0, portal = 0, fake = 0, notSolidBare = 0, notSolidBareNonSky = 0, notSolidWater = 0, notSolidTrans = 0;
int unlitKept = 0, unlitPortalSkip = 0, skySkip = 0;
var bareNotSolidSamples = new List<string>();
var bareNotSolidNonSkySamples = new List<string>();
var keptNotSolidSamples = new List<string>();

foreach (var file in Directory.EnumerateFiles(mapsRoot, "*.unr", SearchOption.AllDirectories))
{
    var name = Path.GetFileNameWithoutExtension(file);
    if (filter != null && !filter.Contains(name)) continue;

    using var pkg = UnrealLoader.LoadPackage(file);
    maps++;
    var key = $"{pkg.Summary.Version}/{pkg.Summary.LicenseeVersion}";
    verHist[key] = verHist.TryGetValue(key, out var c) ? c + 1 : 1;

    var exp = UnrModelBspReader.FindLevelModelExport(pkg);
    if (exp == null) continue;
    var bsp = UnrModelBspReader.Read(pkg, exp);
    if (bsp == null) continue;

    foreach (var surf in bsp.Surfs)
    {
        surfs++;
        uint f = surf.PolyFlags;
        string? mat = surf.Material;

        bool hasInv = (f & PfInvisible) != 0;
        bool hasPortal = (f & PfPortal) != 0;
        bool hasFake = (f & PfFakeBackdrop) != 0;
        bool hasNS = (f & PfNotSolid) != 0;
        bool hasTr = (f & PfTranslucent) != 0;
        bool water = IsWater(mat);
        bool sky = IsSky(mat);

        if (hasInv) inv++;
        if (hasPortal) portal++;
        if (hasFake) fake++;
        if (sky) skySkip++;

        if (hasNS && !hasTr && !water)
        {
            notSolidBare++;
            if (bareNotSolidSamples.Count < 8)
                bareNotSolidSamples.Add($"{name}::{mat ?? "None"} flags=0x{f:X8}");
            if (!sky)
            {
                notSolidBareNonSky++;
                if (bareNotSolidNonSkySamples.Count < 16)
                    bareNotSolidNonSkySamples.Add($"{name}::{mat ?? "None"} flags=0x{f:X8}");
            }
        }
        else if (hasNS && water) notSolidWater++;
        else if (hasNS && hasTr) notSolidTrans++;

        if (WouldSkip(f, mat))
        {
            skipped++;
            if ((f & PfUnlit) != 0 && (hasPortal || (mat?.Contains("ZonePortal", StringComparison.OrdinalIgnoreCase) ?? false)))
                unlitPortalSkip++;
        }
        else
        {
            kept++;
            if ((f & PfUnlit) != 0) unlitKept++;
            if (hasNS && (water || hasTr) && keptNotSolidSamples.Count < 8)
                keptNotSolidSamples.Add($"{name}::{mat ?? "None"} flags=0x{f:X8}");
        }
    }
}

var report = new
{
    maps,
    surfs,
    kept,
    skipped,
    verHist,
    counts = new
    {
        invisible = inv,
        portal,
        fakeBackdrop = fake,
        skyNameSkip = skySkip,
        notSolidBare,
        notSolidBareNonSky,
        notSolidWater,
        notSolidTranslucent = notSolidTrans,
        unlitKept,
        unlitPortalSkip,
    },
    bareNotSolidSamples,
    bareNotSolidNonSkySamples,
    keptNotSolidSamples,
};

var outPath = Path.GetFullPath("audit-gh-map-report.json");
File.WriteAllText(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Wrote {outPath}");
