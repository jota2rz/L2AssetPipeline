using System.Text.Json;
using L2.Convert.Mesh;
using L2.UnrealPackageReader;

// Census of Interlude .usx static meshes: version histogram, empty vs OK,
// strip sections, ColorStream, extra UVs. Writes audit-gh-mesh-report.json.
// Does not convert; run L2.Convert.Mesh for GLBs. See docs/FINDINGS.md §5.

static bool IsStaticMeshClass(string cls) =>
    cls.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase)
    || cls.EndsWith(".StaticMesh", StringComparison.OrdinalIgnoreCase)
    || (cls.Contains("StaticMesh", StringComparison.OrdinalIgnoreCase)
        && !cls.Contains("Instance", StringComparison.OrdinalIgnoreCase)
        && !cls.Contains("Actor", StringComparison.OrdinalIgnoreCase));

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: AuditGhMesh <interlude-staticmeshes-dir>");
    return;
}

var root = args[0];

var verHist = new SortedDictionary<string, int>(StringComparer.Ordinal);
int pkgs = 0, meshOk = 0, meshEmpty = 0, sections = 0, stripSections = 0;
int withColor = 0, withAlpha = 0, nonWhiteColor = 0, multiUv = 0, maxUv = 0, secMatMismatch = 0;
var stripSamples = new List<string>();
var colorSamples = new List<string>();
var mismatchSamples = new List<string>();
var multiUvSamples = new List<string>();

foreach (var file in Directory.EnumerateFiles(root, "*.usx", SearchOption.AllDirectories))
{
    pkgs++;
    using var pkg = UnrealLoader.LoadPackage(file);
    var key = $"{pkg.Summary.Version}/{pkg.Summary.LicenseeVersion}";
    verHist[key] = verHist.TryGetValue(key, out var c) ? c + 1 : 1;

    foreach (var exp in pkg.Exports)
    {
        string cls = pkg.ResolveObjectIndex(exp.ClassIndex);
        if (!IsStaticMeshClass(cls)) continue;

        var data = Ue2StaticMeshReader.Read(pkg, exp);
        if (data.Lods.Count == 0 || data.Lods[0].Positions.Count == 0)
        {
            meshEmpty++;
            continue;
        }

        meshOk++;
        var lod = data.Lods[0];
        sections += lod.Sections.Count;
        foreach (var s in lod.Sections)
        {
            if (!s.IsStrip) continue;
            stripSections++;
            if (stripSamples.Count < 12)
                stripSamples.Add($"{Path.GetFileName(file)}::{data.Name}");
        }

        if (data.ColorStreamCount > 0) withColor++;
        if (data.AlphaStreamCount > 0) withAlpha++;
        if (data.HasNonWhiteVertexColors)
        {
            nonWhiteColor++;
            if (colorSamples.Count < 12)
                colorSamples.Add($"{Path.GetFileName(file)}::{data.Name} colors={data.ColorStreamCount}");
        }

        int uvCh = (lod.UV0.Count > 0 ? 1 : 0) + lod.ExtraUVs.Count;
        if (lod.ExtraUVs.Count > 0)
        {
            multiUv++;
            maxUv = Math.Max(maxUv, uvCh);
            if (multiUvSamples.Count < 8)
                multiUvSamples.Add($"{Path.GetFileName(file)}::{data.Name} uv={uvCh}");
        }

        if (lod.Sections.Count > data.Materials.Count)
        {
            secMatMismatch++;
            if (mismatchSamples.Count < 8)
                mismatchSamples.Add($"{Path.GetFileName(file)}::{data.Name} sec={lod.Sections.Count} mat={data.Materials.Count}");
        }
    }
}

var report = new
{
    packages = pkgs,
    versions = verHist,
    meshOk,
    meshEmpty,
    sections,
    stripSections,
    withColorStream = withColor,
    withAlphaStream = withAlpha,
    nonWhiteVertexColorMeshes = nonWhiteColor,
    multiUvMeshes = multiUv,
    maxUvChannels = maxUv,
    sectionMaterialMismatch = secMatMismatch,
    stripSamples,
    colorSamples,
    multiUvSamples,
    mismatchSamples,
};

var outPath = Path.GetFullPath("audit-gh-mesh-report.json");
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(outPath, json);
Console.WriteLine(json);
Console.WriteLine($"Wrote {outPath}");
