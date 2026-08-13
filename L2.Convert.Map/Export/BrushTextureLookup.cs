using System.Text.Json;

namespace L2.Convert.Map;

/// <summary>
/// Resolves brush material refs to exported PNG paths and IHDR dimensions.
/// UE FPoly planar UVs are in texel space; divide by USize/VSize for glTF.
/// Shader materials (WaterShader01, HazeRing, …) resolve via P1.4 MaterialTextureMap.
/// </summary>
public static class BrushTextureLookup
{
    public const int DefaultTexelSize = 256;

    public enum MapMaterialAlphaMode
    {
        Opaque,
        Mask,   // PF_Masked / bMasked / OB_Masked — glTF MASK
        Blend,  // PF_Translucent / bAlphaTexture / OB_Translucent — glTF BLEND
    }

    private static Dictionary<string, string[]>? _materialLeaves;
    private static Dictionary<string, string>? _shaderOpacityLeaf;
    /// <summary>Shader.Diffuse authored ref (Combiner / TexModifier / Texture) — drives MaterialUSize.</summary>
    private static Dictionary<string, string>? _shaderDiffuseRef;
    private static Dictionary<string, (string? M1, string? M2)>? _combiners;
    private static Dictionary<string, string>? _texModifierMaterial;
    private static Dictionary<string, MapMaterialAlphaMode>? _materialAlpha;
    private static Dictionary<string, byte>? _materialAlphaRef;
    private static Dictionary<string, bool>? _materialAlphaTest;
    private static Dictionary<string, bool>? _materialTwoSided;
    private static string? _materialLeavesRoot;

    /// <summary>
    /// UE2 planar UV divisor = <c>MaterialUSize</c>/<c>MaterialVSize</c>.
    /// <c>UShader</c> uses Diffuse (not Opacity); <c>UCombiner</c> uses Max(M1,M2).
    /// Do not use first MaterialTextureMap leaf — WaterShader01 MTM is [base1, ocean011]
    /// and Opacity base1 (8) would tile ~32× denser than Diffuse ocean011 (256).
    /// </summary>
    public static Func<string, (int USize, int VSize)> CreateSizeLookup(string? texturesRoot)
    {
        var cache = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        return mat =>
        {
            if (string.IsNullOrWhiteSpace(mat)
                || mat.Equals("Default", StringComparison.OrdinalIgnoreCase)
                || mat.Equals("None", StringComparison.OrdinalIgnoreCase))
                return (DefaultTexelSize, DefaultTexelSize);

            if (cache.TryGetValue(mat, out var cached))
                return cached;

            EnsureMaterialLeafIndex(texturesRoot!);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var size = ResolveMaterialTexelSize(texturesRoot, mat, 0, visiting);
            int u = size.U > 0 ? size.U : DefaultTexelSize;
            int v = size.V > 0 ? size.V : DefaultTexelSize;

            cache[mat] = (u, v);
            return (u, v);
        };
    }

    /// <summary>
    /// UE2 Texture / Shader surface alpha from MaterialMeta (bMasked / bAlphaTexture / blends).
    /// Face <c>PolyFlags</c> may still upgrade this in BspTriangulator / MapGltfWriter.
    /// ColorModifier / TexCoordSource names resolve through <c>TexModifiers[].Material</c>.
    /// </summary>
    public static MapMaterialAlphaMode LookupMaterialAlpha(string? texturesRoot, string materialRef)
    {
        if (string.IsNullOrWhiteSpace(texturesRoot) || string.IsNullOrWhiteSpace(materialRef))
            return MapMaterialAlphaMode.Opaque;

        EnsureMaterialLeafIndex(texturesRoot);
        if (_materialAlpha == null || _materialAlpha.Count == 0)
            return MapMaterialAlphaMode.Opaque;

        foreach (string key in ResolveMaterialChainKeys(materialRef))
        {
            if (_materialAlpha.TryGetValue(key, out var mode) && mode != MapMaterialAlphaMode.Opaque)
                return mode;
        }

        foreach (string key in ResolveMaterialChainKeys(materialRef))
        {
            if (_materialAlpha.TryGetValue(key, out var mode))
                return mode;
        }

        return MapMaterialAlphaMode.Opaque;
    }

    /// <summary>
    /// MASK cutoff from MaterialMeta AlphaRef / AlphaTest.
    /// Authored AlphaTest or AlphaRef≠0 → (ref+1)/255; OB_Masked default AlphaRef=0 → classic 128/255.
    /// </summary>
    public static float LookupMaterialAlphaCutoff(string? texturesRoot, string materialRef)
    {
        if (string.IsNullOrWhiteSpace(texturesRoot) || string.IsNullOrWhiteSpace(materialRef))
            return 128f / 255f;

        EnsureMaterialLeafIndex(texturesRoot);
        byte aref = 0;
        bool alphaTest = false;
        if (_materialAlphaRef != null && _materialAlphaRef.Count > 0)
        {
            string leaf = materialRef.Contains('.')
                ? materialRef[(materialRef.LastIndexOf('.') + 1)..]
                : materialRef;
            leaf = StripExportSuffix(leaf) ?? leaf;

            if (_materialAlphaRef.TryGetValue(materialRef, out byte found)
                || _materialAlphaRef.TryGetValue(leaf, out found))
                aref = found;

            if (_materialAlphaTest != null
                && (_materialAlphaTest.TryGetValue(materialRef, out bool at)
                    || _materialAlphaTest.TryGetValue(leaf, out at)))
                alphaTest = at;
        }

        if (alphaTest || aref != 0)
            return Math.Clamp((aref + 1) / 255f, 0f, 1f);
        return 128f / 255f;
    }

    /// <summary>
    /// UE2 Material/Shader <c>TwoSided</c> from MaterialMeta (Shaders[] or MaterialBlends).
    /// Combined with face <c>PF_TwoSided</c> in MapGltfWriter.
    /// </summary>
    public static bool LookupMaterialTwoSided(string? texturesRoot, string materialRef)
    {
        if (string.IsNullOrWhiteSpace(texturesRoot) || string.IsNullOrWhiteSpace(materialRef))
            return false;

        EnsureMaterialLeafIndex(texturesRoot);
        if (_materialTwoSided == null || _materialTwoSided.Count == 0)
            return false;

        string leaf = materialRef.Contains('.')
            ? materialRef[(materialRef.LastIndexOf('.') + 1)..]
            : materialRef;
        leaf = StripExportSuffix(leaf) ?? leaf;

        if (_materialTwoSided.TryGetValue(materialRef, out bool ts) && ts)
            return true;
        if (_materialTwoSided.TryGetValue(leaf, out ts) && ts)
            return true;
        return false;
    }

    /// <summary>
    /// Resolve Shader <c>Opacity</c> texture PNG for a brush material (e.g. WaterShader01 → base1).
    /// Walks ColorModifier / TexModifier → Shader (HazeRing_Final → HazeRing → WhiteRing).
    /// </summary>
    public static string? FindOpacityPng(string? texturesRoot, string materialRef)
    {
        if (string.IsNullOrWhiteSpace(texturesRoot) || !Directory.Exists(texturesRoot))
            return null;

        EnsureMaterialLeafIndex(texturesRoot);
        if (_shaderOpacityLeaf == null || _shaderOpacityLeaf.Count == 0)
            return null;

        string[] parts = materialRef.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        string pkg = parts.Length >= 2 ? parts[0] : "";

        foreach (string key in ResolveMaterialChainKeys(materialRef))
        {
            if (!_shaderOpacityLeaf.TryGetValue(key, out string? opacLeaf) || string.IsNullOrWhiteSpace(opacLeaf))
                continue;
            string opacPkg = pkg;
            string opacName = opacLeaf;
            string[] opacParts = opacLeaf.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (opacParts.Length >= 2)
            {
                opacPkg = opacParts[0];
                opacName = opacParts[^1];
            }

            string? hit = FindPngInPackage(texturesRoot, opacPkg, opacName);
            if (hit != null)
                return hit;
            // Opacity leaf often lives in the same package as the sky texture set.
            if (!string.IsNullOrEmpty(pkg))
            {
                hit = FindPngInPackage(texturesRoot, pkg, opacName);
                if (hit != null)
                    return hit;
            }
        }

        return null;
    }

    /// <summary>
    /// Material ref + TexModifier chain leaf keys (HazeRing_Final → HazeRing → …).
    /// </summary>
    private static IEnumerable<string> ResolveMaterialChainKeys(string materialRef)
    {
        string[] parts = materialRef.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            yield break;

        string pkg = parts.Length >= 2 ? parts[0] : "";
        string leaf = StripExportSuffix(parts[^1]) ?? parts[^1];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? curPkg = pkg;
        string? curLeaf = leaf;
        for (int depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(curLeaf); depth++)
        {
            foreach (string key in CandidateMetaKeys(curPkg ?? "", curLeaf!))
            {
                if (seen.Add(key))
                    yield return key;
            }

            if (_texModifierMaterial == null)
                break;

            string? child = null;
            foreach (string key in CandidateMetaKeys(curPkg ?? "", curLeaf!))
            {
                if (_texModifierMaterial.TryGetValue(key, out child) && !string.IsNullOrWhiteSpace(child))
                    break;
                child = null;
            }

            if (string.IsNullOrWhiteSpace(child))
                break;

            string[] childParts = child!.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (childParts.Length >= 2)
            {
                curPkg = childParts[0];
                curLeaf = StripExportSuffix(childParts[^1]) ?? childParts[^1];
            }
            else
            {
                curLeaf = StripExportSuffix(child) ?? child;
            }
        }
    }

    public static string? FindPng(string? texturesRoot, string materialRef)
    {
        if (string.IsNullOrWhiteSpace(texturesRoot) || !Directory.Exists(texturesRoot))
            return null;

        EnsureMaterialLeafIndex(texturesRoot);

        string[] parts = materialRef.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        string pkg = parts.Length >= 2 ? parts[0] : "";
        string leaf = parts[^1];

        // Direct: Package.….Leaf → Textures/Package/Leaf.png
        string? direct = FindPngInPackage(texturesRoot, pkg, leaf);
        if (direct != null)
            return direct;

        // MaterialTextureMap leaves (Shader/Combiner/TexCoordSource → Texture via UE2 graph).
        foreach (string key in CandidateMetaKeys(pkg, leaf))
        {
            if (_materialLeaves == null || !_materialLeaves.TryGetValue(key, out string[]? leaves))
                continue;
            foreach (string mapped in leaves)
            {
                if (string.IsNullOrWhiteSpace(mapped) || mapped.StartsWith("FadeColor", StringComparison.OrdinalIgnoreCase))
                    continue;
                // Cross-package import leaves are FilePackage.ObjectName (UModel GetParams).
                string mapPkg = pkg;
                string mapLeaf = mapped;
                string[] mapParts = mapped.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (mapParts.Length >= 2)
                {
                    mapPkg = mapParts[0];
                    mapLeaf = mapParts[^1];
                }

                string? hit = FindPngInPackage(texturesRoot, mapPkg, mapLeaf);
                if (hit != null)
                    return hit;
            }
        }

        // No cross-package basename search — Package.Material / FilePackage.Object only.
        return null;
    }

    private static IEnumerable<string> CandidateMetaKeys(string pkg, string leaf)
    {
        // Exact meta key only — FinalBlend / Texture names (HazeRing_Final, Cloud_Final08)
        // are already in MaterialTextureMap; do not strip *_Final stems.
        if (!string.IsNullOrWhiteSpace(pkg))
            yield return $"{pkg}.{leaf}";
        yield return leaf;
    }

    /// <summary>
    /// Suffixed keys first ("TexPanner0 (Export[2])"), then bare-name fallback.
    /// UE packages allow duplicate object names; l2_skies has two TexPanner0 whose
    /// bare-name entries overwrite each other (cloud→WhiteCloud vs moon bitmap).
    /// </summary>
    private static IEnumerable<string> CandidateMetaKeysRaw(string pkg, string leafRaw, string leaf)
    {
        if (!leafRaw.Equals(leaf, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(pkg))
                yield return $"{pkg}.{leafRaw}";
            yield return leafRaw;
        }
        foreach (string k in CandidateMetaKeys(pkg, leaf))
            yield return k;
    }

    /// <summary>"Name (Export[i])" from a meta entry's ExportIndex, or null.</summary>
    private static string? ExportQualifiedName(string name, JsonElement entry)
    {
        if (entry.TryGetProperty("ExportIndex", out var ei)
            && ei.ValueKind == JsonValueKind.Number
            && ei.TryGetInt32(out int idx))
            return $"{name} (Export[{idx}])";
        return null;
    }

    private static void RegisterMetaRef(
        Dictionary<string, string> dict, string name, string? packageName, JsonElement entry, string value)
    {
        dict[name] = value;
        if (!string.IsNullOrWhiteSpace(packageName))
            dict[$"{packageName}.{name}"] = value;
        string? suffixed = ExportQualifiedName(name, entry);
        if (suffixed != null)
        {
            dict[suffixed] = value;
            if (!string.IsNullOrWhiteSpace(packageName))
                dict[$"{packageName}.{suffixed}"] = value;
        }
    }

    private static string? FindPngInPackage(string texturesRoot, string pkg, string leaf)
    {
        if (string.IsNullOrEmpty(pkg) || string.IsNullOrEmpty(leaf))
            return null;

        foreach (string dirName in new[] { pkg, pkg.ToLowerInvariant(), pkg.ToUpperInvariant() })
        {
            string dir = Path.Combine(texturesRoot, dirName);
            if (!Directory.Exists(dir))
                continue;

            string direct = Path.Combine(dir, leaf + ".png");
            if (File.Exists(direct))
                return direct;

            foreach (string f in Directory.EnumerateFiles(dir, "*.png"))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(f), leaf, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }

        foreach (string dir in Directory.EnumerateDirectories(texturesRoot))
        {
            if (!string.Equals(Path.GetFileName(dir), pkg, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (string f in Directory.EnumerateFiles(dir, "*.png"))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(f), leaf, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }

        return null;
    }

    /// <summary>
    /// Load MaterialTextureMap from Art/../Data/Materials/*.json (sibling of Textures).
    /// </summary>
    private static void EnsureMaterialLeafIndex(string texturesRoot)
    {
        string materialsRoot = Path.GetFullPath(Path.Combine(texturesRoot, "..", "..", "Data", "Materials"));
        if (string.Equals(_materialLeavesRoot, materialsRoot, StringComparison.OrdinalIgnoreCase)
            && _materialLeaves != null)
            return;

        _materialLeavesRoot = materialsRoot;
        _materialLeaves = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        _shaderOpacityLeaf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _shaderDiffuseRef = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _combiners = new Dictionary<string, (string?, string?)>(StringComparer.OrdinalIgnoreCase);
        _texModifierMaterial = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _materialAlpha = new Dictionary<string, MapMaterialAlphaMode>(StringComparer.OrdinalIgnoreCase);
        _materialAlphaRef = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        _materialAlphaTest = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        _materialTwoSided = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(materialsRoot))
            return;

        foreach (string path in Directory.EnumerateFiles(materialsRoot, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                string? packageName = null;
                if (doc.RootElement.TryGetProperty("PackageName", out var pkgEl)
                    && pkgEl.ValueKind == JsonValueKind.String)
                    packageName = pkgEl.GetString();
                if (string.IsNullOrWhiteSpace(packageName))
                    packageName = Path.GetFileNameWithoutExtension(path);

                if (doc.RootElement.TryGetProperty("MaterialTextureMap", out var map)
                    && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in map.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Array)
                            continue;
                        var leaves = new List<string>();
                        foreach (var el in prop.Value.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.String)
                            {
                                string? s = el.GetString();
                                if (!string.IsNullOrWhiteSpace(s))
                                    leaves.Add(s);
                            }
                        }

                        if (leaves.Count == 0)
                            continue;
                        var arr = leaves.ToArray();
                        _materialLeaves[prop.Name] = arr;
                        if (!string.IsNullOrWhiteSpace(packageName))
                            _materialLeaves[$"{packageName}.{prop.Name}"] = arr;
                    }
                }

                if (doc.RootElement.TryGetProperty("MaterialBlends", out var blends)
                    && blends.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in blends.EnumerateObject())
                    {
                        RegisterAlphaFromBlend(prop.Name, prop.Value);
                        RegisterTwoSided(prop.Name, packageName, prop.Value);
                    }
                }

                // Shader.Opacity → leaf texture name (WaterShader01 → base1).
                // Shader.Diffuse → MaterialUSize chain (WaterShader01 → reflection → ocean011).
                // Also Texture surface flags on synthetic Shaders (bMasked / bAlphaTexture).
                if (doc.RootElement.TryGetProperty("Shaders", out var shaders)
                    && shaders.ValueKind == JsonValueKind.Array)
                {
                    foreach (var shader in shaders.EnumerateArray())
                    {
                        if (!shader.TryGetProperty("Name", out var n) || n.ValueKind != JsonValueKind.String)
                            continue;
                        string? name = n.GetString();
                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        if (shader.TryGetProperty("Opacity", out var op) && op.ValueKind == JsonValueKind.String)
                        {
                            string? opac = StripExportSuffix(op.GetString());
                            if (!string.IsNullOrWhiteSpace(opac)
                                && !opac.Equals("None", StringComparison.OrdinalIgnoreCase))
                                _shaderOpacityLeaf[name] = opac;
                        }

                        if (shader.TryGetProperty("Diffuse", out var diff) && diff.ValueKind == JsonValueKind.String)
                        {
                            // Keep the raw ref (with " (Export[n])"): UE packages allow duplicate
                            // object names (l2_skies has two TexPanner0) — the index disambiguates.
                            string? dRaw = diff.GetString()?.Trim();
                            string? d = StripExportSuffix(dRaw);
                            // Texture rows in Shaders[] set Diffuse=self. UBitmapMaterial::MaterialUSize
                            // is USize (UnMaterial.h), not a Shader walk — registering self made
                            // ResolveMaterialTexelSize cycle to 0 → DefaultTexelSize 256 (WhiteCloud 1024
                            // sky UVs 4× too dense). Skip self; PNG path supplies the bitmap size.
                            if (!string.IsNullOrWhiteSpace(dRaw)
                                && !string.IsNullOrWhiteSpace(d)
                                && !d.Equals("None", StringComparison.OrdinalIgnoreCase)
                                && !d.Equals(name, StringComparison.OrdinalIgnoreCase))
                            {
                                RegisterMetaRef(_shaderDiffuseRef, name, packageName, shader, dRaw!);
                            }
                        }

                        RegisterAlphaFromShader(name, shader);
                        RegisterTwoSided(name, packageName, shader);
                    }
                }

                if (doc.RootElement.TryGetProperty("Combiners", out var combs)
                    && combs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in combs.EnumerateArray())
                    {
                        if (!c.TryGetProperty("Name", out var cn) || cn.ValueKind != JsonValueKind.String)
                            continue;
                        string? cname = cn.GetString();
                        if (string.IsNullOrWhiteSpace(cname))
                            continue;
                        string? m1 = c.TryGetProperty("Material1", out var m1e) && m1e.ValueKind == JsonValueKind.String
                            ? m1e.GetString()?.Trim()
                            : null;
                        string? m2 = c.TryGetProperty("Material2", out var m2e) && m2e.ValueKind == JsonValueKind.String
                            ? m2e.GetString()?.Trim()
                            : null;
                        _combiners![cname] = (m1, m2);
                        if (!string.IsNullOrWhiteSpace(packageName))
                            _combiners[$"{packageName}.{cname}"] = (m1, m2);
                        string? cSuffixed = ExportQualifiedName(cname!, c);
                        if (cSuffixed != null)
                        {
                            _combiners[cSuffixed] = (m1, m2);
                            if (!string.IsNullOrWhiteSpace(packageName))
                                _combiners[$"{packageName}.{cSuffixed}"] = (m1, m2);
                        }
                    }
                }

                if (doc.RootElement.TryGetProperty("TexModifiers", out var mods)
                    && mods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var mod in mods.EnumerateArray())
                    {
                        if (!mod.TryGetProperty("Name", out var mn) || mn.ValueKind != JsonValueKind.String)
                            continue;
                        string? mname = mn.GetString();
                        if (string.IsNullOrWhiteSpace(mname))
                            continue;
                        if (!mod.TryGetProperty("Material", out var mm) || mm.ValueKind != JsonValueKind.String)
                            continue;
                        string? matRef = mm.GetString()?.Trim();
                        if (string.IsNullOrWhiteSpace(matRef))
                            continue;
                        RegisterMetaRef(_texModifierMaterial!, mname!, packageName, mod, matRef!);
                    }
                }
            }
            catch
            {
                // ignore corrupt meta
            }
        }
    }

    private static void RegisterAlphaFromBlend(string name, JsonElement el)
    {
        if (_materialAlpha == null) return;
        string? blendMode = el.TryGetProperty("BlendMode", out var bm) && bm.ValueKind == JsonValueKind.String
            ? bm.GetString()
            : null;
        bool alphaTest = el.TryGetProperty("AlphaTest", out var at) && at.ValueKind == JsonValueKind.True;
        MapMaterialAlphaMode mode = MapMaterialAlphaMode.Opaque;
        if (string.Equals(blendMode, "Translucent", StringComparison.OrdinalIgnoreCase)
            || string.Equals(blendMode, "Alpha", StringComparison.OrdinalIgnoreCase)
            || string.Equals(blendMode, "Add", StringComparison.OrdinalIgnoreCase))
            mode = MapMaterialAlphaMode.Blend;
        else if (string.Equals(blendMode, "Masked", StringComparison.OrdinalIgnoreCase) || alphaTest)
            mode = MapMaterialAlphaMode.Mask;

        if (mode != MapMaterialAlphaMode.Opaque)
            PreferAlpha(name, mode);
        RegisterAlphaRef(name, el);
        RegisterAlphaTest(name, alphaTest);
    }

    private static void RegisterAlphaFromShader(string name, JsonElement shader)
    {
        if (_materialAlpha == null) return;
        bool bMasked = shader.TryGetProperty("BMasked", out var bm) && bm.ValueKind == JsonValueKind.True;
        bool bAlpha = shader.TryGetProperty("BAlphaTexture", out var ba) && ba.ValueKind == JsonValueKind.True;
        string? ob = shader.TryGetProperty("OutputBlending", out var o) && o.ValueKind == JsonValueKind.String
            ? o.GetString()
            : null;
        bool alphaTest = shader.TryGetProperty("AlphaTest", out var at) && at.ValueKind == JsonValueKind.True;

        bool hasOpacity = false;
        if (shader.TryGetProperty("Opacity", out var op) && op.ValueKind == JsonValueKind.String)
        {
            string? opac = StripExportSuffix(op.GetString());
            hasOpacity = !string.IsNullOrWhiteSpace(opac)
                && !opac.Equals("None", StringComparison.OrdinalIgnoreCase);
        }

        MapMaterialAlphaMode mode = MapMaterialAlphaMode.Opaque;
        if (bMasked || string.Equals(ob, "OB_Masked", StringComparison.OrdinalIgnoreCase))
            mode = MapMaterialAlphaMode.Mask;
        else if (bAlpha
                 || (hasOpacity
                     && (string.IsNullOrWhiteSpace(ob)
                         || string.Equals(ob, "OB_Normal", StringComparison.OrdinalIgnoreCase))))
            // Interlude SetSimpleMaterial bAlphaTexture / SetShaderMaterial Opacity → SRCALPHA.
            mode = MapMaterialAlphaMode.Blend;
        else if (string.Equals(ob, "OB_Translucent", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(ob, "OB_Brighten", StringComparison.OrdinalIgnoreCase))
            // Shader OB_Translucent/Brighten are additive-style; glTF still BLEND + IsAdditive at convert.
            mode = MapMaterialAlphaMode.Blend;
        else if (alphaTest)
            mode = MapMaterialAlphaMode.Mask;

        if (mode != MapMaterialAlphaMode.Opaque)
            PreferAlpha(name, mode);
        RegisterAlphaRef(name, shader);
        RegisterAlphaTest(name, alphaTest);
    }

    private static void PreferAlpha(string name, MapMaterialAlphaMode mode)
    {
        if (_materialAlpha == null) return;
        if (!_materialAlpha.TryGetValue(name, out var existing)
            || existing == MapMaterialAlphaMode.Opaque
            || (existing == MapMaterialAlphaMode.Mask && mode == MapMaterialAlphaMode.Blend))
        {
            _materialAlpha[name] = mode;
        }
    }

    private static void RegisterAlphaRef(string name, JsonElement el)
    {
        if (_materialAlphaRef == null) return;
        if (!el.TryGetProperty("AlphaRef", out var ar) || ar.ValueKind != JsonValueKind.Number)
            return;
        byte aref = 0;
        if (ar.TryGetByte(out byte b))
            aref = b;
        else if (ar.TryGetInt32(out int i))
            aref = (byte)Math.Clamp(i, 0, 255);
        else
            return;
        // Prefer higher ref when both blend entry and shader entry register.
        if (!_materialAlphaRef.TryGetValue(name, out byte existing) || aref > existing)
            _materialAlphaRef[name] = aref;
    }

    private static void RegisterAlphaTest(string name, bool alphaTest)
    {
        if (_materialAlphaTest == null || !alphaTest)
            return;
        _materialAlphaTest[name] = true;
    }

    private static void RegisterTwoSided(string name, string? packageName, JsonElement el)
    {
        if (_materialTwoSided == null) return;
        if (!el.TryGetProperty("TwoSided", out var ts) || ts.ValueKind != JsonValueKind.True)
            return;
        _materialTwoSided[name] = true;
        if (!string.IsNullOrWhiteSpace(packageName))
            _materialTwoSided[$"{packageName}.{name}"] = true;
    }

    /// <summary>
    /// UT2 <c>UShader::MaterialUSize</c> / <c>UCombiner::MaterialUSize</c> / <c>UTexModifier::MaterialUSize</c>.
    /// </summary>
    private static (int U, int V) ResolveMaterialTexelSize(
        string? texturesRoot,
        string materialRef,
        int depth,
        HashSet<string> visiting)
    {
        if (depth > 12 || string.IsNullOrWhiteSpace(materialRef) || string.IsNullOrWhiteSpace(texturesRoot))
            return (0, 0);

        string[] parts = materialRef.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return (0, 0);
        string pkg = parts.Length >= 2 ? parts[0] : "";
        string leafRaw = parts[^1];
        string leaf = StripExportSuffix(leafRaw) ?? leafRaw;
        // Keep the export suffix in the visiting key: duplicate names (two TexPanner0)
        // are distinct objects and must not trip the cycle guard against each other.
        string key = string.IsNullOrWhiteSpace(pkg) ? leafRaw : $"{pkg}.{leafRaw}";
        if (!visiting.Add(key))
            return (0, 0);

        try
        {
            // Shader → Diffuse only (not Opacity / MTM[0]). UT2 UShader::MaterialUSize
            // (UnMaterial.cpp): Diffuse then SelfIllum. Skip Diffuse=self (Texture rows);
            // if the child walk returns 0, fall through to the bitmap PNG.
            if (_shaderDiffuseRef != null)
            {
                foreach (string k in CandidateMetaKeysRaw(pkg, leafRaw, leaf))
                {
                    if (!_shaderDiffuseRef.TryGetValue(k, out string? diff) || string.IsNullOrWhiteSpace(diff))
                        continue;

                    string diffLeaf = StripExportSuffix(
                        diff.Contains('.') ? diff[(diff.LastIndexOf('.') + 1)..] : diff) ?? diff;
                    if (diffLeaf.Equals(leaf, StringComparison.OrdinalIgnoreCase))
                        break;

                    string diffRef = diff.Contains('.')
                        ? diff
                        : (string.IsNullOrWhiteSpace(pkg) ? diff : $"{pkg}.{diff}");
                    var nested = ResolveMaterialTexelSize(texturesRoot, diffRef, depth + 1, visiting);
                    if (nested.U > 0 && nested.V > 0)
                        return nested;
                    break;
                }
            }

            // Combiner → Max(Material1, Material2) — UCombiner.h
            if (_combiners != null)
            {
                foreach (string k in CandidateMetaKeysRaw(pkg, leafRaw, leaf))
                {
                    if (!_combiners.TryGetValue(k, out var comb))
                        continue;
                    (int u1, int v1) = string.IsNullOrWhiteSpace(comb.M1)
                        ? (0, 0)
                        : ResolveMaterialTexelSize(
                            texturesRoot,
                            comb.M1!.Contains('.') ? comb.M1! : (string.IsNullOrWhiteSpace(pkg) ? comb.M1! : $"{pkg}.{comb.M1}"),
                            depth + 1,
                            visiting);
                    (int u2, int v2) = string.IsNullOrWhiteSpace(comb.M2)
                        ? (0, 0)
                        : ResolveMaterialTexelSize(
                            texturesRoot,
                            comb.M2!.Contains('.') ? comb.M2! : (string.IsNullOrWhiteSpace(pkg) ? comb.M2! : $"{pkg}.{comb.M2}"),
                            depth + 1,
                            visiting);
                    return (Math.Max(u1, u2), Math.Max(v1, v2));
                }
            }

            // TexModifier → underlying Material
            if (_texModifierMaterial != null)
            {
                foreach (string k in CandidateMetaKeysRaw(pkg, leafRaw, leaf))
                {
                    if (!_texModifierMaterial.TryGetValue(k, out string? child) || string.IsNullOrWhiteSpace(child))
                        continue;
                    string childRef = child.Contains('.') ? child : (string.IsNullOrWhiteSpace(pkg) ? child : $"{pkg}.{child}");
                    return ResolveMaterialTexelSize(texturesRoot, childRef, depth + 1, visiting);
                }
            }

            // Direct bitmap / MTM flatten (Texture class or unresolved leaf).
            string? png = FindPngInPackage(texturesRoot, pkg, leaf);
            if (png == null && !string.IsNullOrWhiteSpace(pkg))
            {
                // Try MTM leaves for this key — Max size (Combiner-like), never first-only.
                foreach (string mk in CandidateMetaKeys(pkg, leaf))
                {
                    if (_materialLeaves == null || !_materialLeaves.TryGetValue(mk, out string[]? leaves))
                        continue;
                    int bestU = 0, bestV = 0;
                    foreach (string mapped in leaves)
                    {
                        if (string.IsNullOrWhiteSpace(mapped) || mapped.StartsWith("FadeColor", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string mapPkg = pkg;
                        string mapLeaf = mapped;
                        string[] mapParts = mapped.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (mapParts.Length >= 2)
                        {
                            mapPkg = mapParts[0];
                            mapLeaf = mapParts[^1];
                        }

                        string? hit = FindPngInPackage(texturesRoot, mapPkg, mapLeaf);
                        if (hit != null && TryReadPngSize(hit, out int w, out int h) && w > 0 && h > 0)
                        {
                            bestU = Math.Max(bestU, w);
                            bestV = Math.Max(bestV, h);
                        }
                    }

                    if (bestU > 0)
                        return (bestU, bestV);
                }
            }

            if (png != null && TryReadPngSize(png, out int pw, out int ph) && pw > 0 && ph > 0)
                return (pw, ph);

            return (0, 0);
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private static string? StripExportSuffix(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;
        string trimmed = value.Trim();
        int paren = trimmed.IndexOf(" (Export[", StringComparison.OrdinalIgnoreCase);
        if (paren > 0)
            return trimmed[..paren].Trim();
        paren = trimmed.IndexOf(" (Import[", StringComparison.OrdinalIgnoreCase);
        if (paren > 0)
            return trimmed[..paren].Trim();
        return trimmed;
    }

    public static bool TryReadPngSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> hdr = stackalloc byte[24];
            if (fs.Read(hdr) < 24)
                return false;
            if (hdr[0] != 0x89 || hdr[1] != 0x50 || hdr[2] != 0x4E || hdr[3] != 0x47)
                return false;
            if (hdr[12] != (byte)'I' || hdr[13] != (byte)'H' || hdr[14] != (byte)'D' || hdr[15] != (byte)'R')
                return false;
            width = (hdr[16] << 24) | (hdr[17] << 16) | (hdr[18] << 8) | hdr[19];
            height = (hdr[20] << 24) | (hdr[21] << 16) | (hdr[22] << 8) | hdr[23];
            return width > 0 && height > 0;
        }
        catch
        {
            return false;
        }
    }
}
