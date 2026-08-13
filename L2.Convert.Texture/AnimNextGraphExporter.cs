using System.Text.Json;
using System.Text.Json.Serialization;
using L2.UnrealPackageReader;

namespace L2.Convert.Texture;

/// <summary>
/// Emits UE2 <c>AnimNext</c> circular texture graphs as JSON for Unity flipbook playback (P1.2-08 / P6.3-01).
/// </summary>
public static class AnimNextGraphExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public sealed class AnimFrameDto
    {
        public string Name { get; set; } = "";
        public string? Png { get; set; }
        public bool HasPixels { get; set; }
    }

    public sealed class AnimGraphDto
    {
        public string Package { get; set; } = "";
        public string EntryName { get; set; } = "";
        public bool Loop { get; set; } = true;
        public float MinFrameRate { get; set; }
        public float MaxFrameRate { get; set; }
        public byte PrimeCount { get; set; }
        public List<AnimFrameDto> Frames { get; set; } = new();
    }

    /// <summary>
    /// Writes one JSON per detected ring under <paramref name="animGraphsRoot"/> / Package / EntryName.json.
    /// </summary>
    public static int ExportPackage(
        UnrealPackage pkg,
        IReadOnlyList<Ue2TextureReader.TextureInfo> textures,
        string animGraphsRoot)
    {
        if (textures.Count == 0)
            return 0;

        var byName = new Dictionary<string, Ue2TextureReader.TextureInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in textures)
            byName[t.Name] = t;

        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        string outDir = Path.Combine(animGraphsRoot, pkg.PackageName);
        Directory.CreateDirectory(outDir);

        foreach (var tex in textures)
        {
            if (string.IsNullOrEmpty(tex.AnimNext))
                continue;

            if (!TryWalkRing(byName, tex.Name, out var ring))
                continue;

            string key = string.Join("|", ring.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            if (!emitted.Add(key))
                continue;

            string entry = ring.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).First();
            float minRate = 0f, maxRate = 0f;
            byte prime = 0;
            foreach (string node in ring)
            {
                var info = byName[node];
                if (info.MinFrameRate > minRate) minRate = info.MinFrameRate;
                if (info.MaxFrameRate > maxRate) maxRate = info.MaxFrameRate;
                if (info.PrimeCount > prime) prime = info.PrimeCount;
            }

            var graph = new AnimGraphDto
            {
                Package = pkg.PackageName,
                EntryName = entry,
                MinFrameRate = minRate,
                MaxFrameRate = maxRate,
                PrimeCount = prime,
            };

            foreach (string node in ring)
            {
                var info = byName[node];
                graph.Frames.Add(new AnimFrameDto
                {
                    Name = node,
                    Png = info.HasMipPixels
                        ? $"Assets/_Project/Art/Textures/{pkg.PackageName}/{node}.png"
                        : null,
                    HasPixels = info.HasMipPixels,
                });
            }

            string path = Path.Combine(outDir, $"{entry}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(graph, JsonOptions));
            count++;
        }

        return count;
    }

    private static bool TryWalkRing(
        Dictionary<string, Ue2TextureReader.TextureInfo> byName,
        string startName,
        out List<string> ring)
    {
        ring = new List<string>();
        if (!byName.TryGetValue(startName, out var start) || string.IsNullOrEmpty(start.AnimNext))
            return false;

        string current = startName;
        for (int guard = 0; guard < 512; guard++)
        {
            if (!byName.TryGetValue(current, out var node))
                return false;

            ring.Add(current);
            string next = ObjectLeafName(node.AnimNext!);
            if (string.IsNullOrEmpty(next))
                return false;
            if (string.Equals(next, startName, StringComparison.OrdinalIgnoreCase))
                return ring.Count >= 2;
            if (ring.Contains(next, StringComparer.OrdinalIgnoreCase))
                return false;
            current = next;
        }

        return false;
    }

    private static string ObjectLeafName(string objectPath)
    {
        if (string.IsNullOrEmpty(objectPath)) return "";
        int dot = objectPath.LastIndexOf('.');
        return dot >= 0 ? objectPath[(dot + 1)..] : objectPath;
    }
}
