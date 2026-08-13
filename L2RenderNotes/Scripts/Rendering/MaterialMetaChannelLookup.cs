using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// Loads P1.4 MaterialMeta JSON and resolves <see cref="Ue2ShaderChannels"/> for a
    /// <c>Package.Shader</c> ref. Texture leaves stay package-qualified when cross-UTX.
    /// </summary>
    public sealed class MaterialMetaChannelLookup
    {
        static readonly Regex StringPropRegex = new Regex(
            "\"(?<key>Diffuse|Opacity|Specular|SpecularityMask|SelfIllumination|SelfIlluminationMask|Detail|NormalMap|OutputBlending|BlendMode|FrameBufferBlending|Material)\"\\s*:\\s*\"(?<val>[^\"]*)\"",
            RegexOptions.Compiled);

        static readonly Regex BoolPropRegex = new Regex(
            "\"(?<key>TwoSided|AlphaTest|ZWrite|Wireframe|ModulateSpecular2X|PerformLightingOnSpecularPass)\"\\s*:\\s*(?<val>true|false)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static readonly Regex AlphaRefRegex = new Regex(
            "\"AlphaRef\"\\s*:\\s*(?<val>\\d+)",
            RegexOptions.Compiled);

        static readonly Regex DetailScaleRegex = new Regex(
            "\"DetailScale\"\\s*:\\s*(?<val>-?[0-9.]+)",
            RegexOptions.Compiled);

        static readonly Regex TextureMapArrayRegex = new Regex(
            "\"([^\"]+)\"\\s*:\\s*\\[([^\\]]*)\\]",
            RegexOptions.Compiled);

        static readonly Regex QuotedStringRegex = new Regex(
            "\"([^\"]+)\"",
            RegexOptions.Compiled);

        readonly string _materialsRootAbs;
        readonly Dictionary<string, PackageCache> _cache =
            new Dictionary<string, PackageCache>(StringComparer.OrdinalIgnoreCase);

        public MaterialMetaChannelLookup(string materialsRootAbs)
        {
            _materialsRootAbs = materialsRootAbs ?? "";
        }

        /// <summary>Unity project: <c>Application.dataPath/…/Data/Materials</c>.</summary>
        public static MaterialMetaChannelLookup FromUnityProject()
        {
            string abs = Path.GetFullPath(Path.Combine(
                Application.dataPath, "_Project", "Data", "Materials"));
            return new MaterialMetaChannelLookup(abs);
        }

        public bool TryGetChannels(string materialRef, out Ue2ShaderChannels channels)
        {
            channels = null;
            ParseRef(materialRef, out string package, out string leaf);
            if (string.IsNullOrEmpty(leaf))
                return false;

            PackageCache pkg = null;
            if (!string.IsNullOrEmpty(package))
                pkg = LoadPackage(package);

            // Prefer package-qualified shader entry.
            if (pkg != null && pkg.Shaders.TryGetValue(leaf, out channels))
            {
                EnrichLeaves(pkg, channels);
                return true;
            }

            // Bare leaf without package is ambiguous (e.g. arch05 in speaking1F_t vs oren_hed_t).
            // Do not pick the first JSON hit — that regresses package-qualified textures.
            if (pkg == null)
                return false;

            // TexModifier / ColorModifier / TexPanner: walk Material → Shader before MTM texture
            // fallback. MTM often lists the modifier name → Diffuse leaf only, which drops
            // Opacity/ZWrite from the underlying Shader (L2_Skies.HazeRing_Final → WhiteRing).
            if (TryGetChannelsViaTexModifier(pkg, package, leaf, depth: 0, out channels))
                return true;

            // Texture-only / MTM-only: synthesize Diffuse from MaterialTextureMap.
            if (pkg.TextureLeaves.TryGetValue(leaf, out List<string> leaves)
                && leaves != null && leaves.Count > 0)
            {
                channels = new Ue2ShaderChannels
                {
                    Package = package,
                    ShaderName = leaf,
                    DiffuseLeaf = leaves[0],
                };
                return true;
            }

            return false;
        }

        /// <summary>
        /// Walk <c>UTexModifier.Material</c> (incl. ColorModifier) to a Shader/Combiner leaf.
        /// ColorModifier defaults: <c>RenderTwoSided=true</c> (UT2 ColorModifier.uc).
        /// </summary>
        bool TryGetChannelsViaTexModifier(
            PackageCache pkg, string package, string leaf, int depth, out Ue2ShaderChannels channels)
        {
            channels = null;
            const int maxDepth = 8;
            if (depth >= maxDepth || pkg == null || string.IsNullOrEmpty(leaf))
                return false;

            if (!pkg.TexModifiers.TryGetValue(StripExportSuffix(leaf), out TexModifierCache mod)
                || mod == null
                || string.IsNullOrWhiteSpace(mod.Material))
                return false;

            ParseRef(mod.Material.Contains('.')
                    ? mod.Material
                    : package + "." + StripExportSuffix(mod.Material),
                out string innerPkgName, out string innerLeaf);
            if (string.IsNullOrEmpty(innerLeaf))
                innerLeaf = StripExportSuffix(mod.Material);

            PackageCache innerPkg = pkg;
            if (!string.IsNullOrEmpty(innerPkgName)
                && !innerPkgName.Equals(package, StringComparison.OrdinalIgnoreCase))
                innerPkg = LoadPackage(innerPkgName);
            innerPkg ??= pkg;

            string innerPackage = !string.IsNullOrEmpty(innerPkgName) ? innerPkgName : package;

            if (innerPkg.Shaders.TryGetValue(StripExportSuffix(innerLeaf), out channels))
            {
                EnrichLeaves(innerPkg, channels);
                ApplyColorModifierDefaults(mod, channels);
                return true;
            }

            // Nested modifier (ColorModifier → TexPanner → Texture, etc.).
            if (TryGetChannelsViaTexModifier(
                    innerPkg, innerPackage, StripExportSuffix(innerLeaf), depth + 1, out channels))
            {
                ApplyColorModifierDefaults(mod, channels);
                return true;
            }

            // Modifier points at a texture leaf.
            if (innerPkg.TextureLeaves.TryGetValue(StripExportSuffix(innerLeaf), out List<string> leaves)
                && leaves != null && leaves.Count > 0)
            {
                channels = new Ue2ShaderChannels
                {
                    Package = innerPackage,
                    ShaderName = StripExportSuffix(innerLeaf),
                    DiffuseLeaf = leaves[0],
                };
                ApplyColorModifierDefaults(mod, channels);
                return true;
            }

            return false;
        }

        static void ApplyColorModifierDefaults(TexModifierCache mod, Ue2ShaderChannels channels)
        {
            if (channels == null || mod == null)
                return;
            bool isColorMod = !string.IsNullOrEmpty(mod.ModifierType)
                && mod.ModifierType.IndexOf("ColorModifier", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isColorMod)
                return;

            // UT2 ColorModifier.uc defaults: RenderTwoSided=true, AlphaBlend=true, Color=white.
            channels.TwoSided = mod.RenderTwoSided ?? true;
            if (mod.ColorR.HasValue && mod.ColorG.HasValue && mod.ColorB.HasValue)
            {
                channels.ColorTint = new Color(
                    mod.ColorR.Value,
                    mod.ColorG.Value,
                    mod.ColorB.Value,
                    mod.ColorA ?? 1f);
            }
        }

        public bool IsCombiner(string package, string name)
        {
            if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(name))
                return false;
            var pkg = LoadPackage(package);
            return pkg != null && pkg.Combiners.ContainsKey(StripExportSuffix(name));
        }

        public bool TryGetCombiner(string package, string name, out CombinerCache combiner)
        {
            combiner = null;
            if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(name))
                return false;
            var pkg = LoadPackage(package);
            if (pkg == null) return false;
            return pkg.Combiners.TryGetValue(StripExportSuffix(name), out combiner) && combiner != null;
        }

        public bool TryGetTexModifierMaterial(string package, string name, out string material)
        {
            material = null;
            if (!TryGetTexModifier(package, name, out var mod) || mod == null)
                return false;
            material = mod.Material;
            return !string.IsNullOrWhiteSpace(material);
        }

        public bool TryGetTexModifier(string package, string name, out TexModifierCache modifier)
        {
            modifier = null;
            if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(name))
                return false;
            var pkg = LoadPackage(package);
            if (pkg == null) return false;
            return pkg.TexModifiers.TryGetValue(StripExportSuffix(name), out modifier) && modifier != null;
        }

        public bool TryGetConstantColor(string package, string name, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(name))
                return false;
            var pkg = LoadPackage(package);
            if (pkg == null) return false;
            return pkg.ConstantColors.TryGetValue(StripExportSuffix(name), out color);
        }

        public string FirstDiffuseLeaf(string materialRef)
        {
            if (!TryGetChannels(materialRef, out Ue2ShaderChannels ch) || ch == null)
                return null;
            return ch.DiffuseLeaf;
        }

        void EnrichLeaves(PackageCache pkg, Ue2ShaderChannels ch)
        {
            // Keep authored channel targets before MTM flatten (Opacity≠Diffuse identity).
            if (string.IsNullOrWhiteSpace(ch.DiffuseMaterial))
                ch.DiffuseMaterial = StripExportSuffix(ch.DiffuseLeaf);
            if (string.IsNullOrWhiteSpace(ch.OpacityMaterial))
                ch.OpacityMaterial = StripExportSuffix(ch.OpacityLeaf);

            // Specular TexEnvMap before MTM flatten — else leaf becomes a 2D face PNG on UV0.
            TryMarkSpecularEnvMap(pkg, ch);

            ch.DiffuseLeaf = ResolveLeaf(pkg, ch.DiffuseLeaf) ?? ch.DiffuseLeaf;
            ch.OpacityLeaf = ResolveLeaf(pkg, ch.OpacityLeaf) ?? ch.OpacityLeaf;
            if (!ch.SpecularIsEnvMap)
                ch.SpecularLeaf = ResolveLeaf(pkg, ch.SpecularLeaf) ?? ch.SpecularLeaf;
            ch.SpecularityMaskLeaf = ResolveLeaf(pkg, ch.SpecularityMaskLeaf) ?? ch.SpecularityMaskLeaf;
            ch.SelfIlluminationLeaf = ResolveLeaf(pkg, ch.SelfIlluminationLeaf) ?? ch.SelfIlluminationLeaf;
            ch.SelfIlluminationMaskLeaf = ResolveLeaf(pkg, ch.SelfIlluminationMaskLeaf)
                                          ?? ch.SelfIlluminationMaskLeaf;
            ch.DetailLeaf = ResolveLeaf(pkg, ch.DetailLeaf) ?? ch.DetailLeaf;
            ch.NormalMapLeaf = ResolveLeaf(pkg, ch.NormalMapLeaf) ?? ch.NormalMapLeaf;

            if (string.IsNullOrWhiteSpace(ch.DiffuseLeaf)
                && pkg.TextureLeaves.TryGetValue(ch.ShaderName, out List<string> map)
                && map != null && map.Count > 0)
            {
                ch.DiffuseLeaf = map[0];
            }

            if (pkg.BlendModes.TryGetValue(ch.ShaderName, out string bm))
                ch.BlendMode = bm;
        }

        void TryMarkSpecularEnvMap(PackageCache pkg, Ue2ShaderChannels ch)
        {
            if (ch == null || string.IsNullOrWhiteSpace(ch.SpecularLeaf))
                return;

            string core = StripExportSuffix(ch.SpecularLeaf);
            string envPkgName = pkg.PackageName;
            string envName = core;
            int dot = core.IndexOf('.');
            if (dot > 0)
            {
                envPkgName = core.Substring(0, dot);
                envName = core.Substring(dot + 1);
            }

            PackageCache envPkg = pkg;
            if (!string.Equals(envPkgName, pkg.PackageName, StringComparison.OrdinalIgnoreCase))
                envPkg = LoadPackage(envPkgName);

            if (envPkg == null || !envPkg.TexEnvMaps.TryGetValue(envName, out TexEnvMapCache env))
                return;

            ch.SpecularIsEnvMap = true;
            // UTexEnvMap::GetMatrix sets TexCoordSource from EnvMapType at draw time —
            // prefer EnvMapType when present (package may store a stale TexCoordSource).
            if (!string.IsNullOrWhiteSpace(env.EnvMapType)
                && env.EnvMapType.IndexOf("World", StringComparison.OrdinalIgnoreCase) >= 0)
                ch.SpecularEnvTexCoordSource = "TCS_WorldEnvMapCoords";
            else if (!string.IsNullOrWhiteSpace(env.EnvMapType)
                     && env.EnvMapType.IndexOf("Camera", StringComparison.OrdinalIgnoreCase) >= 0)
                ch.SpecularEnvTexCoordSource = "TCS_CameraEnvMapCoords";
            else
                ch.SpecularEnvTexCoordSource = env.TexCoordSource;
            ch.SpecularLeaf = null; // do not UV0-sample face as SpecGlossMap

            string cubeCore = StripExportSuffix(env.Material);
            if (string.IsNullOrWhiteSpace(cubeCore))
                return;

            string cubePkgName = envPkg.PackageName;
            string cubeName = cubeCore;
            int cdot = cubeCore.IndexOf('.');
            if (cdot > 0)
            {
                cubePkgName = cubeCore.Substring(0, cdot);
                cubeName = cubeCore.Substring(cdot + 1);
            }

            PackageCache cubePkg = envPkg;
            if (!string.Equals(cubePkgName, envPkg.PackageName, StringComparison.OrdinalIgnoreCase))
                cubePkg = LoadPackage(cubePkgName);

            if (cubePkg != null && cubePkg.Cubemaps.TryGetValue(cubeName, out string[] faces)
                && faces != null && faces.Length == 6)
            {
                ch.SpecularEnvFaces = new string[6];
                for (int i = 0; i < 6; i++)
                {
                    string f = faces[i];
                    if (string.IsNullOrWhiteSpace(f))
                        continue;
                    string resolved = ResolveLeaf(cubePkg, f) ?? StripExportSuffix(f);
                    resolved = StripExportSuffix(resolved);
                    // Qualify with cubemap package when bare.
                    if (!string.IsNullOrEmpty(resolved) && resolved.IndexOf('.') < 0)
                        resolved = cubePkg.PackageName + "." + resolved;
                    ch.SpecularEnvFaces[i] = resolved;
                }
            }
            else if (cubePkg != null
                     && cubePkg.TextureLeaves.TryGetValue(cubeName, out List<string> leaves)
                     && leaves != null && leaves.Count > 0)
            {
                // Cubemap missing Faces meta — fall back to single leaf on all faces.
                string leaf = leaves[0];
                if (leaf.IndexOf('.') < 0)
                    leaf = cubePkg.PackageName + "." + leaf;
                ch.SpecularEnvFaces = new[] { leaf, leaf, leaf, leaf, leaf, leaf };
            }
        }

        static string ResolveLeaf(PackageCache pkg, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            string core = StripExportSuffix(raw);
            if (pkg.TextureLeaves.TryGetValue(core, out List<string> leaves)
                && leaves != null && leaves.Count > 0)
                return StripExportSuffix(leaves[0]);
            // Already FilePackage.Object
            if (core.IndexOf('.') >= 0)
                return core;
            return core;
        }

        PackageCache LoadPackage(string package)
        {
            if (_cache.TryGetValue(package, out PackageCache cached))
                return cached;

            var pkg = new PackageCache { PackageName = package };
            string path = FindJsonPath(package);
            if (path != null && File.Exists(path))
            {
                string json = File.ReadAllText(path);
                ParseShaders(json, pkg);
                ParseFinalBlends(json, pkg);
                ParseTexEnvMaps(json, pkg);
                ParseCubemaps(json, pkg);
                ParseCombiners(json, pkg);
                ParseTexModifiers(json, pkg);
                ParseConstantColors(json, pkg);
                ParseTextureMap(json, pkg.TextureLeaves);
                ParseBlendModes(json, pkg.BlendModes);
            }

            _cache[package] = pkg;
            return pkg;
        }

        string FindJsonPath(string package)
        {
            if (!Directory.Exists(_materialsRootAbs))
                return null;
            string direct = Path.Combine(_materialsRootAbs, package + ".json");
            if (File.Exists(direct))
                return direct;
            foreach (string file in Directory.GetFiles(_materialsRootAbs, "*.json"))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(file), package,
                        StringComparison.OrdinalIgnoreCase))
                    return file;
            }

            return null;
        }

        static void ParseShaders(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"Shaders\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arr = json.IndexOf('[', idx);
            if (arr < 0) return;
            int end = FindMatchingBracket(json, arr);
            if (end < 0) return;
            string section = json.Substring(arr, end - arr + 1);

            // Simpler: split on "Name":
            int pos = 0;
            while (pos < section.Length)
            {
                int nameKey = section.IndexOf("\"Name\"", pos, StringComparison.Ordinal);
                if (nameKey < 0) break;
                int q1 = section.IndexOf('"', nameKey + 6);
                if (q1 < 0) break;
                int q2 = section.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                string name = section.Substring(q1 + 1, q2 - q1 - 1);
                int objStart = section.LastIndexOf('{', nameKey);
                int objEnd = objStart >= 0 ? FindMatchingBrace(section, objStart) : -1;
                if (objStart < 0 || objEnd < 0)
                {
                    pos = q2 + 1;
                    continue;
                }

                string body = section.Substring(objStart, objEnd - objStart + 1);
                var ch = new Ue2ShaderChannels
                {
                    Package = pkg.PackageName,
                    ShaderName = name,
                };
                foreach (Match m in StringPropRegex.Matches(body))
                {
                    string key = m.Groups["key"].Value;
                    string val = m.Groups["val"].Value;
                    if (val.Equals("None", StringComparison.OrdinalIgnoreCase))
                        val = null;
                    switch (key)
                    {
                        case "Diffuse": ch.DiffuseLeaf = val; break;
                        case "Opacity": ch.OpacityLeaf = val; break;
                        case "Specular": ch.SpecularLeaf = val; break;
                        case "SpecularityMask": ch.SpecularityMaskLeaf = val; break;
                        case "SelfIllumination": ch.SelfIlluminationLeaf = val; break;
                        case "SelfIlluminationMask": ch.SelfIlluminationMaskLeaf = val; break;
                        case "Detail": ch.DetailLeaf = val; break;
                        case "NormalMap": ch.NormalMapLeaf = val; break;
                        case "OutputBlending": ch.OutputBlending = val ?? "OB_Normal"; break;
                        case "BlendMode": ch.BlendMode = val ?? "Opaque"; break;
                        case "FrameBufferBlending": ch.FrameBufferBlending = val; break;
                        case "Material":
                            // FinalBlend.Material — treat as Diffuse channel target.
                            if (string.IsNullOrWhiteSpace(ch.DiffuseLeaf))
                                ch.DiffuseLeaf = val;
                            break;
                    }
                }

                foreach (Match m in BoolPropRegex.Matches(body))
                {
                    bool b = m.Groups["val"].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    switch (m.Groups["key"].Value)
                    {
                        case "TwoSided": ch.TwoSided = b; break;
                        case "AlphaTest": ch.AlphaTest = b; break;
                        case "ZWrite": ch.ZWrite = b; break;
                        case "Wireframe": ch.Wireframe = b; break;
                        case "ModulateSpecular2X": ch.ModulateSpecular2X = b; break;
                        case "PerformLightingOnSpecularPass": ch.PerformLightingOnSpecularPass = b; break;
                    }
                }

                Match ar = AlphaRefRegex.Match(body);
                if (ar.Success && byte.TryParse(ar.Groups["val"].Value, out byte aref))
                    ch.AlphaRef = aref;

                Match ds = DetailScaleRegex.Match(body);
                if (ds.Success && float.TryParse(ds.Groups["val"].Value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float dsf))
                    ch.DetailScale = dsf;

                if (!pkg.Shaders.ContainsKey(name))
                    pkg.Shaders[name] = ch;
                pos = objEnd + 1;
            }
        }

        /// <summary>
        /// FinalBlend slots are separate from Shaders[] but appear as mesh/BSP material refs.
        /// Interlude ApplyFinalBlend (FUN_1000f4a0) drives framebuffer from FrameBufferBlending.
        /// </summary>
        static void ParseFinalBlends(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"FinalBlends\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arr = json.IndexOf('[', idx);
            if (arr < 0) return;
            int end = FindMatchingBracket(json, arr);
            if (end < 0) return;
            string section = json.Substring(arr, end - arr + 1);

            int pos = 0;
            while (pos < section.Length)
            {
                int nameKey = section.IndexOf("\"Name\"", pos, StringComparison.Ordinal);
                if (nameKey < 0) break;
                int q1 = section.IndexOf('"', nameKey + 6);
                if (q1 < 0) break;
                int q2 = section.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                string name = section.Substring(q1 + 1, q2 - q1 - 1);
                int objStart = section.LastIndexOf('{', nameKey);
                int objEnd = objStart >= 0 ? FindMatchingBrace(section, objStart) : -1;
                if (objStart < 0 || objEnd < 0)
                {
                    pos = q2 + 1;
                    continue;
                }

                string body = section.Substring(objStart, objEnd - objStart + 1);
                var ch = new Ue2ShaderChannels
                {
                    Package = pkg.PackageName,
                    ShaderName = name,
                    OutputBlending = "OB_Normal",
                };
                foreach (Match m in StringPropRegex.Matches(body))
                {
                    string key = m.Groups["key"].Value;
                    string val = m.Groups["val"].Value;
                    if (val.Equals("None", StringComparison.OrdinalIgnoreCase))
                        val = null;
                    switch (key)
                    {
                        case "FrameBufferBlending": ch.FrameBufferBlending = val; break;
                        case "Material": ch.DiffuseLeaf = val; break;
                        case "BlendMode": ch.BlendMode = val ?? "Opaque"; break;
                    }
                }

                foreach (Match m in BoolPropRegex.Matches(body))
                {
                    bool b = m.Groups["val"].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    switch (m.Groups["key"].Value)
                    {
                        case "TwoSided": ch.TwoSided = b; break;
                        case "AlphaTest": ch.AlphaTest = b; break;
                        case "ZWrite": ch.ZWrite = b; break;
                    }
                }

                Match ar = AlphaRefRegex.Match(body);
                if (ar.Success && byte.TryParse(ar.Groups["val"].Value, out byte aref))
                    ch.AlphaRef = aref;

                // Do not overwrite a real Shader of the same name.
                if (!pkg.Shaders.ContainsKey(name))
                    pkg.Shaders[name] = ch;
                pos = objEnd + 1;
            }
        }

        static void ParseTextureMap(string json, Dictionary<string, List<string>> into)
        {
            int idx = json.IndexOf("\"MaterialTextureMap\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int brace = json.IndexOf('{', idx);
            if (brace < 0) return;
            int end = FindMatchingBrace(json, brace);
            if (end < 0) return;
            string section = json.Substring(brace, end - brace + 1);
            foreach (Match m in TextureMapArrayRegex.Matches(section))
            {
                string key = m.Groups[1].Value;
                if (into.ContainsKey(key)) continue;
                var leaves = new List<string>();
                foreach (Match q in QuotedStringRegex.Matches(m.Groups[2].Value))
                    leaves.Add(q.Groups[1].Value);
                if (leaves.Count > 0)
                    into[key] = leaves;
            }
        }

        static void ParseBlendModes(string json, Dictionary<string, string> into)
        {
            int idx = json.IndexOf("\"MaterialBlends\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int brace = json.IndexOf('{', idx);
            if (brace < 0) return;
            int end = FindMatchingBrace(json, brace);
            if (end < 0) return;
            string section = json.Substring(brace, end - brace + 1);
            var entry = new Regex(
                "\"([^\"]+)\"\\s*:\\s*\\{([^}]*)\\}",
                RegexOptions.Compiled);
            foreach (Match m in entry.Matches(section))
            {
                string key = m.Groups[1].Value;
                Match bm = Regex.Match(m.Groups[2].Value, "\"BlendMode\"\\s*:\\s*\"([^\"]+)\"");
                if (bm.Success && !into.ContainsKey(key))
                    into[key] = bm.Groups[1].Value;
            }
        }

        public static void ParseRef(string materialRef, out string package, out string leaf)
        {
            package = null;
            leaf = null;
            if (string.IsNullOrWhiteSpace(materialRef))
                return;
            string s = materialRef.Trim();
            int paren = s.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) s = s.Substring(0, paren);
            s = s.Trim('\'', '"');
            string[] parts = s.Split('.');
            if (parts.Length == 1)
            {
                leaf = parts[0];
                return;
            }

            package = parts[0];
            leaf = parts[^1];
        }

        public static string StripExportSuffix(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value;
            string t = value.Trim();
            int paren = t.IndexOf(" (", StringComparison.Ordinal);
            return paren > 0 ? t.Substring(0, paren).Trim() : t;
        }

        static int FindMatchingBrace(string s, int openIdx)
        {
            int depth = 0;
            for (int i = openIdx; i < s.Length; i++)
            {
                if (s[i] == '{') depth++;
                else if (s[i] == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }

            return -1;
        }

        static int FindMatchingBracket(string s, int openIdx)
        {
            char open = s[openIdx];
            char close = open == '{' ? '}' : ']';
            if (open != '[' && open != '{')
                return -1;
            int depth = 0;
            for (int i = openIdx; i < s.Length; i++)
            {
                if (s[i] == open) depth++;
                else if (s[i] == close)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }

            return -1;
        }

        static void ParseTexEnvMaps(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"TexEnvMaps\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arrStart = json.IndexOf('[', idx);
            if (arrStart < 0) return;
            int arrEnd = FindMatchingBracket(json, arrStart);
            if (arrEnd < 0) return;
            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            foreach (Match m in Regex.Matches(arr, "\\{[^\\{\\}]*\\}"))
            {
                string block = m.Value;
                Match nameM = Regex.Match(block, "\"Name\"\\s*:\\s*\"([^\"]+)\"");
                if (!nameM.Success) continue;
                var env = new TexEnvMapCache();
                Match matM = Regex.Match(block, "\"Material\"\\s*:\\s*\"([^\"]+)\"");
                if (matM.Success) env.Material = matM.Groups[1].Value;
                Match envTypeM = Regex.Match(block, "\"EnvMapType\"\\s*:\\s*\"([^\"]+)\"");
                if (envTypeM.Success) env.EnvMapType = envTypeM.Groups[1].Value;
                Match tcsM = Regex.Match(block, "\"TexCoordSource\"\\s*:\\s*\"([^\"]+)\"");
                if (tcsM.Success) env.TexCoordSource = tcsM.Groups[1].Value;
                pkg.TexEnvMaps[nameM.Groups[1].Value] = env;
            }
        }

        static void ParseCubemaps(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"Cubemaps\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arrStart = json.IndexOf('[', idx);
            if (arrStart < 0) return;
            int arrEnd = FindMatchingBracket(json, arrStart);
            if (arrEnd < 0) return;
            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            int pos = 0;
            while (pos < arr.Length)
            {
                int objStart = arr.IndexOf('{', pos);
                if (objStart < 0) break;
                int objEnd = FindMatchingBracket(arr, objStart);
                if (objEnd < 0) break;
                string block = arr.Substring(objStart, objEnd - objStart + 1);
                pos = objEnd + 1;
                Match nameM = Regex.Match(block, "\"Name\"\\s*:\\s*\"([^\"]+)\"");
                if (!nameM.Success) continue;

                var faces = new string[6];
                int facesKey = block.IndexOf("\"Faces\"", StringComparison.Ordinal);
                if (facesKey >= 0)
                {
                    int facesArr = block.IndexOf('[', facesKey);
                    if (facesArr >= 0)
                    {
                        int facesArrEnd = FindMatchingBracket(block, facesArr);
                        if (facesArrEnd > facesArr)
                        {
                            string facesInner = block.Substring(facesArr, facesArrEnd - facesArr + 1);
                            var faceVals = QuotedStringRegex.Matches(facesInner);
                            for (int i = 0; i < faceVals.Count && i < 6; i++)
                                faces[i] = faceVals[i].Groups[1].Value;
                        }
                    }
                }

                pkg.Cubemaps[nameM.Groups[1].Value] = faces;
            }
        }

        static void ParseCombiners(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"Combiners\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arrStart = json.IndexOf('[', idx);
            if (arrStart < 0) return;
            int arrEnd = FindMatchingBracket(json, arrStart);
            if (arrEnd < 0) return;
            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            int pos = 0;
            while (pos < arr.Length)
            {
                int objStart = arr.IndexOf('{', pos);
                if (objStart < 0) break;
                int objEnd = FindMatchingBracket(arr, objStart);
                if (objEnd < 0) break;
                string block = arr.Substring(objStart, objEnd - objStart + 1);
                pos = objEnd + 1;
                Match nameM = Regex.Match(block, "\"Name\"\\s*:\\s*\"([^\"]+)\"");
                if (!nameM.Success) continue;
                var c = new CombinerCache();
                Match m1 = Regex.Match(block, "\"Material1\"\\s*:\\s*\"([^\"]+)\"");
                if (m1.Success) c.Material1 = m1.Groups[1].Value;
                Match m2 = Regex.Match(block, "\"Material2\"\\s*:\\s*\"([^\"]+)\"");
                if (m2.Success) c.Material2 = m2.Groups[1].Value;
                Match mask = Regex.Match(block, "\"Mask\"\\s*:\\s*\"([^\"]+)\"");
                if (mask.Success) c.Mask = mask.Groups[1].Value;
                Match op = Regex.Match(block, "\"CombineOperation\"\\s*:\\s*\"([^\"]+)\"");
                if (op.Success) c.CombineOperation = op.Groups[1].Value;
                Match ao = Regex.Match(block, "\"AlphaOperation\"\\s*:\\s*\"([^\"]+)\"");
                if (ao.Success) c.AlphaOperation = ao.Groups[1].Value;
                c.InvertMask = Regex.IsMatch(block, "\"InvertMask\"\\s*:\\s*true", RegexOptions.IgnoreCase);
                c.Modulate2X = Regex.IsMatch(block, "\"Modulate2X\"\\s*:\\s*true", RegexOptions.IgnoreCase);
                c.Modulate4X = Regex.IsMatch(block, "\"Modulate4X\"\\s*:\\s*true", RegexOptions.IgnoreCase);
                pkg.Combiners[nameM.Groups[1].Value] = c;
            }
        }

        static void ParseTexModifiers(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"TexModifiers\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arrStart = json.IndexOf('[', idx);
            if (arrStart < 0) return;
            int arrEnd = FindMatchingBracket(json, arrStart);
            if (arrEnd < 0) return;
            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            int pos = 0;
            while (pos < arr.Length)
            {
                int objStart = arr.IndexOf('{', pos);
                if (objStart < 0) break;
                int objEnd = FindMatchingBracket(arr, objStart);
                if (objEnd < 0) break;
                string block = arr.Substring(objStart, objEnd - objStart + 1);
                pos = objEnd + 1;
                Match nameM = Regex.Match(block, "\"Name\"\\s*:\\s*\"([^\"]+)\"");
                if (!nameM.Success) continue;
                Match matM = Regex.Match(block, "\"Material\"\\s*:\\s*\"([^\"]+)\"");
                if (!matM.Success) continue;
                var mod = new TexModifierCache { Material = matM.Groups[1].Value };
                Match mt = Regex.Match(block, "\"[Mm]odifierType\"\\s*:\\s*\"([^\"]+)\"");
                if (mt.Success) mod.ModifierType = mt.Groups[1].Value;
                Match uot = Regex.Match(block, "\"UOscillationType\"\\s*:\\s*\"([^\"]+)\"");
                if (uot.Success) mod.UOscillationType = uot.Groups[1].Value;
                Match vot = Regex.Match(block, "\"VOscillationType\"\\s*:\\s*\"([^\"]+)\"");
                if (vot.Success) mod.VOscillationType = vot.Groups[1].Value;
                Match trt = Regex.Match(block, "\"TexRotationType\"\\s*:\\s*\"([^\"]+)\"");
                if (trt.Success) mod.TexRotationType = trt.Groups[1].Value;
                mod.PanRate = MatchFloat(block, "PanRate");
                mod.PanYaw = MatchInt(block, "PanYaw");
                mod.UOscillationRate = MatchFloat(block, "UOscillationRate");
                mod.VOscillationRate = MatchFloat(block, "VOscillationRate");
                mod.UOscillationAmplitude = MatchFloat(block, "UOscillationAmplitude");
                mod.VOscillationAmplitude = MatchFloat(block, "VOscillationAmplitude");
                mod.UOscillationPhase = MatchFloat(block, "UOscillationPhase");
                mod.VOscillationPhase = MatchFloat(block, "VOscillationPhase");
                mod.RotationYaw = MatchInt(block, "RotationYaw");
                mod.RotationPitch = MatchInt(block, "RotationPitch");
                mod.RotationRoll = MatchInt(block, "RotationRoll");
                mod.UOffset = MatchFloat(block, "UOffset");
                mod.VOffset = MatchFloat(block, "VOffset");
                mod.UScale = Regex.IsMatch(block, "\"UScale\"\\s*:")
                    ? MatchFloat(block, "UScale")
                    : 1f;
                if (Math.Abs(mod.UScale) < 1e-8f) mod.UScale = 1f;
                mod.VScale = Regex.IsMatch(block, "\"VScale\"\\s*:")
                    ? MatchFloat(block, "VScale")
                    : 1f;
                if (Math.Abs(mod.VScale) < 1e-8f) mod.VScale = 1f;
                if (string.IsNullOrWhiteSpace(mod.ModifierType))
                    mod.ModifierType = InferModifierType(mod);
                // ColorModifier extras (optional JSON fields).
                if (Regex.IsMatch(block, "\"ColorR\"\\s*:"))
                    mod.ColorR = MatchFloat(block, "ColorR");
                if (Regex.IsMatch(block, "\"ColorG\"\\s*:"))
                    mod.ColorG = MatchFloat(block, "ColorG");
                if (Regex.IsMatch(block, "\"ColorB\"\\s*:"))
                    mod.ColorB = MatchFloat(block, "ColorB");
                if (Regex.IsMatch(block, "\"ColorA\"\\s*:"))
                    mod.ColorA = MatchFloat(block, "ColorA");
                if (Regex.IsMatch(block, "\"RenderTwoSided\"\\s*:\\s*true", RegexOptions.IgnoreCase))
                    mod.RenderTwoSided = true;
                else if (Regex.IsMatch(block, "\"RenderTwoSided\"\\s*:\\s*false", RegexOptions.IgnoreCase))
                    mod.RenderTwoSided = false;
                if (Regex.IsMatch(block, "\"AlphaBlend\"\\s*:\\s*true", RegexOptions.IgnoreCase))
                    mod.AlphaBlend = true;
                else if (Regex.IsMatch(block, "\"AlphaBlend\"\\s*:\\s*false", RegexOptions.IgnoreCase))
                    mod.AlphaBlend = false;
                pkg.TexModifiers[nameM.Groups[1].Value] = mod;
            }
        }

        static void ParseConstantColors(string json, PackageCache pkg)
        {
            int idx = json.IndexOf("\"ConstantColors\"", StringComparison.Ordinal);
            if (idx < 0) return;
            int arrStart = json.IndexOf('[', idx);
            if (arrStart < 0) return;
            int arrEnd = FindMatchingBracket(json, arrStart);
            if (arrEnd < 0) return;
            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            foreach (Match m in Regex.Matches(arr, "\\{[^\\{\\}]*\\}"))
            {
                string block = m.Value;
                Match nameM = Regex.Match(block, "\"Name\"\\s*:\\s*\"([^\"]+)\"");
                if (!nameM.Success) continue;
                float r = MatchFloat(block, "R");
                float g = MatchFloat(block, "G");
                float b = MatchFloat(block, "B");
                float a = MatchFloat(block, "A");
                pkg.ConstantColors[nameM.Groups[1].Value] = new Color(r, g, b, a);
            }
        }

        static float MatchFloat(string block, string key)
        {
            Match m = Regex.Match(block, $"\"{key}\"\\s*:\\s*(-?[0-9.]+(?:[eE][-+]?[0-9]+)?)");
            if (!m.Success) return 0f;
            return float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float v)
                ? v
                : 0f;
        }

        static int MatchInt(string block, string key)
        {
            Match m = Regex.Match(block, $"\"{key}\"\\s*:\\s*(-?[0-9]+)");
            if (!m.Success) return 0;
            return int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int v)
                ? v
                : 0;
        }

        /// <summary>
        /// When JSON omits/odd-cases <c>modifierType</c>, infer from UT2 property clusters.
        /// </summary>
        static string InferModifierType(TexModifierCache mod)
        {
            if (mod == null) return "";
            if (mod.RotationYaw != 0 || mod.RotationPitch != 0 || mod.RotationRoll != 0)
                return "TexRotator";
            if (mod.UOscillationAmplitude != 0f || mod.VOscillationAmplitude != 0f
                || mod.UOscillationRate != 0f || mod.VOscillationRate != 0f)
                return "TexOscillator";
            if (mod.PanRate != 0f)
                return "TexPanner";
            if (Math.Abs(mod.UScale - 1f) > 1e-5f || Math.Abs(mod.VScale - 1f) > 1e-5f)
                return "TexScaler";
            if (mod.UOffset != 0f || mod.VOffset != 0f)
                return "TexOscillator"; // ocean-s offsets live on oscillator/triggered
            return "";
        }

        sealed class TexEnvMapCache
        {
            public string Material;
            public string EnvMapType;
            public string TexCoordSource = "TCS_CameraEnvMapCoords";
        }

        public sealed class CombinerCache
        {
            public string Material1;
            public string Material2;
            public string Mask;
            public string CombineOperation = "CO_Multiply";
            public string AlphaOperation = "AO_Use_Mask";
            public bool InvertMask;
            public bool Modulate2X;
            public bool Modulate4X;
        }

        /// <summary>Parsed UTexModifier / TexPanner / TexOscillator / TexRotator / TexScaler.</summary>
        public sealed class TexModifierCache
        {
            public string Material;
            public string ModifierType = "";
            public float PanRate;
            public int PanYaw;
            public float UOscillationRate;
            public float VOscillationRate;
            public float UOscillationAmplitude;
            public float VOscillationAmplitude;
            public float UOscillationPhase;
            public float VOscillationPhase;
            public string UOscillationType = "OT_Pan";
            public string VOscillationType = "OT_Pan";
            public string TexRotationType = "TR_FixedRotation";
            public int RotationYaw;
            public int RotationPitch;
            public int RotationRoll;
            public float UOffset;
            public float VOffset;
            public float UScale = 1f;
            public float VScale = 1f;
            public float? ColorR;
            public float? ColorG;
            public float? ColorB;
            public float? ColorA;
            public bool? RenderTwoSided;
            public bool? AlphaBlend;
        }

        sealed class PackageCache
        {
            public string PackageName;
            public readonly Dictionary<string, Ue2ShaderChannels> Shaders =
                new Dictionary<string, Ue2ShaderChannels>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, List<string>> TextureLeaves =
                new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> BlendModes =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, TexEnvMapCache> TexEnvMaps =
                new Dictionary<string, TexEnvMapCache>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string[]> Cubemaps =
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, CombinerCache> Combiners =
                new Dictionary<string, CombinerCache>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, TexModifierCache> TexModifiers =
                new Dictionary<string, TexModifierCache>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, Color> ConstantColors =
                new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
