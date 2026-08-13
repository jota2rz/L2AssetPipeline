using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace L2.Convert.Mesh
{
    // Test harness for the mesh converter library.
    // Supports both single-file and batch conversion.
    public static class Program
    {
        public static int Main(string[] args)
        {
            return MainInternal(args);
        }

        public static int MainInternal(string[] args)
        {
            Console.WriteLine("L2.Convert.Mesh — USX→GLB Static Mesh Converter");
            Console.WriteLine("Usage: dotnet run -- [input-usx-file-or-directory] [output-folder] [material-meta-dir] [texture-dir] [texture-asset-root] [systexture-dir]");
            Console.WriteLine();

            if (args.Length == 0)
            {
                return 0;
            }

            try
            {
                var input = args[0];
                var outDir = args.Length > 1 ? args[1] : Directory.GetCurrentDirectory();
                var metaDir = args.Length > 2 ? args[2] : null;
                var textureDir = args.Length > 3 ? args[3] : null;
                var textureAssetRoot = args.Length > 4 ? args[4] : null;
                var systextureDir = args.Length > 5 ? args[5] : null;

                // Backward-compatible positional parsing:
                // if only one optional directory is provided and it looks like a texture tree,
                // treat it as texture-dir (meta remains null).
                if (string.IsNullOrWhiteSpace(textureDir)
                    && !string.IsNullOrWhiteSpace(metaDir)
                    && Directory.Exists(metaDir)
                    && LooksLikeTextureDirectory(metaDir)
                    && !LooksLikeMetaDirectory(metaDir))
                {
                    textureDir = metaDir;
                    metaDir = null;
                }

                // When converting into Unity Art/, infer Data/Materials + Art/Textures if omitted
                // (OB_Brighten / AlphaTest need MaterialBlends; leaf PNGs need path lookup).
                TryInferUnityArtSiblingDirs(outDir, ref metaDir, ref textureDir, ref systextureDir);

                // If textureAssetRoot is not provided, derive it from textureDir
                if (string.IsNullOrWhiteSpace(textureAssetRoot) && !string.IsNullOrWhiteSpace(textureDir))
                    textureAssetRoot = Path.GetFullPath(textureDir);

                // Load material texture lookup from metadata JSON files
                var textureLookup = LoadTextureLookup(metaDir, textureDir, systextureDir);
                var materialAlphaLookup = LoadMaterialAlphaLookup(metaDir);

                // Build a combined texture URI lookup from ALL texture directories.
                // Maps basename (no ext) → relative URI from GLB position.
                var textureUriLookup = BuildTextureUriLookup(outDir, textureDir, systextureDir);

                // Build path lookups from all dirs for fallback resolution
                var texturePathLookup = LoadTexturePathLookup(textureDir);
                var systexturePathLookup = LoadTexturePathLookup(systextureDir);
                var combinedPathLookup = MergeLookups(texturePathLookup, systexturePathLookup);

                // Check if input is a directory (batch mode)
                if (Directory.Exists(input))
                {
                    return BatchConvert(input, outDir, textureLookup, combinedPathLookup, textureAssetRoot, textureUriLookup, materialAlphaLookup);
                }

                if (!File.Exists(input))
                {
                    Console.Error.WriteLine($"Input file not found: {input}");
                    return 2;
                }

                // Match batch layout: Art/StaticMeshes/<Package>/mesh.glb
                string packageName = Path.GetFileNameWithoutExtension(input);
                string packageOutDir = Path.Combine(outDir, packageName);
                Directory.CreateDirectory(packageOutDir);

                var result = MeshConverter.Convert(input, packageOutDir, textureLookup, combinedPathLookup,
                    textureRelPathPrefix: null, textureUriLookup: textureUriLookup,
                    materialAlphaLookup: materialAlphaLookup);
                PrintResult(result);

                return result.FailureCount > 0 ? 1 : 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FATAL: {ex}");
                return 3;
            }
        }

        private static int BatchConvert(
            string inputDir,
            string outDir,
            IReadOnlyDictionary<string, string>? textureLookup,
            IReadOnlyDictionary<string, string>? texturePathLookup,
            string? textureAssetDir = null,
            IReadOnlyDictionary<string, string>? textureUriLookup = null,
            IReadOnlyDictionary<string, MaterialAlphaInfo>? materialAlphaLookup = null)
        {
            string[] usxFiles = Directory.GetFiles(inputDir, "*.usx", SearchOption.AllDirectories);
            Console.WriteLine($"Batch converting {usxFiles.Length} USX packages...");
            if (textureUriLookup != null)
                Console.WriteLine($"  Texture URI lookup: {textureUriLookup.Count} entries (Textures + systextures combined)");
            if (materialAlphaLookup != null)
                Console.WriteLine($"  Material alpha lookup: {materialAlphaLookup.Count} entries");

            int totalSuccess = 0;
            int totalFail = 0;
            var allErrors = new System.Collections.Generic.List<string>();

            foreach (string usxFile in usxFiles)
            {
                string packageName = Path.GetFileNameWithoutExtension(usxFile);
                Console.WriteLine($"\n-- {packageName} --");
                try
                {
                    // Output to outDir/<packageName>/
                    string packageOutDir = Path.Combine(outDir, packageName);
                    Directory.CreateDirectory(packageOutDir);

                    // We no longer need a single textureRelPathPrefix because
                    // textureUriLookup handles per-texture URIs from both roots.
                    var result = MeshConverter.Convert(
                        usxFile, packageOutDir,
                        textureLookup, texturePathLookup,
                        textureRelPathPrefix: null,
                        textureUriLookup: textureUriLookup,
                        materialAlphaLookup: materialAlphaLookup);
                    totalSuccess += result.SuccessCount;
                    totalFail += result.FailureCount;
                    allErrors.AddRange(result.Errors);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"  ERROR: {ex.Message}");
                    totalFail++;
                }
            }

            Console.WriteLine($"\n{new string('=', 60)}");
            Console.WriteLine($"Batch complete: {totalSuccess} meshes, {totalFail} failures");
            if (allErrors.Count > 0)
            {
                Console.WriteLine($"Errors ({allErrors.Count}):");
                foreach (var err in allErrors.Take(20))
                    Console.Error.WriteLine($"  {err}");
                if (allErrors.Count > 20)
                    Console.Error.WriteLine($"  ... and {allErrors.Count - 20} more");
            }
            return totalFail > 0 ? 1 : 0;
        }

        private static void PrintResult(MeshConversionResult result)
        {
            Console.WriteLine($"\nPackage: {result.TotalExports} exports, {result.StaticMeshExports} StaticMesh");
            Console.WriteLine($"Result: {result.SuccessCount} converted, {result.FailureCount} failed");
            if (result.Errors.Count > 0)
            {
                foreach (var err in result.Errors)
                    Console.Error.WriteLine($"  ERROR: {err}");
            }
        }

        /// <summary>
        /// Builds a combined texture URI lookup from both Textures/ and systextures/ dirs.
        /// Maps texture basename (no extension) → relative URI from a GLB's position.
        ///
        /// Folder layout:
        ///   Art/StaticMeshes/<Pkg>/mesh.glb
        ///   Art/Textures/<Pkg>/texture.png
        ///   Art/systextures/<Pkg>/texture.png
        ///
        /// Relative path from GLB to a texture:
        ///   ../../Textures/<Pkg>/texture.png   or   ../../systextures/<Pkg>/texture.png
        /// </summary>
        private static IReadOnlyDictionary<string, string> BuildTextureUriLookup(
            string meshOutDir,
            string? textureDir,
            string? systextureDir)
        {
            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            void IndexDir(string? dir, string artSubfolder)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    return;

                foreach (string pngFile in Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories))
                {
                    string fullPath = Path.GetFullPath(pngFile);
                    string baseName = Path.GetFileNameWithoutExtension(pngFile);
                    string fileName = Path.GetFileName(pngFile);

                    string? parentDir = Path.GetDirectoryName(fullPath);
                    string packageName = parentDir != null ? Path.GetFileName(parentDir) : "";
                    string uri = $"../../{artSubfolder}/{packageName}/{fileName}";

                    void Register(string key)
                    {
                        if (!string.IsNullOrWhiteSpace(key) && !lookup.ContainsKey(key))
                            lookup[key] = uri;
                    }

                    Register(baseName);
                    // Package-qualified key wins for basename collisions across UTX packages.
                    if (!string.IsNullOrWhiteSpace(packageName))
                        Register($"{packageName}/{baseName}");

                    // UE export names sometimes keep trailing spaces ("nationalC_tombline ").
                    // Material refs are trimmed — register trimmed aliases to the same URI.
                    string trimmed = baseName.Trim();
                    if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                    {
                        Register(trimmed);
                        Register(trimmed + ".png");
                        if (!string.IsNullOrWhiteSpace(packageName))
                        {
                            Register($"{packageName}/{trimmed}");
                            Register($"{packageName}/{trimmed}.png");
                        }
                    }

                    // Exact basename (+ trailing-space trim above). No _A/_B/_m strip —
                    // Diffuse leaf comes from MaterialTextureMap (UModel GetParams).
                }
            }

            // Index Textures first (higher priority), then systextures
            IndexDir(textureDir, "Textures");
            IndexDir(systextureDir, "systextures");

            Console.WriteLine($"  Built {lookup.Count} texture URI entries (Textures + systextures → relative paths)");
            return lookup;
        }

        /// <summary>
        /// Loads UE2 blend / alpha-test flags from material metadata JSON.
        /// Keys are Shader / FinalBlend / Texture / Combiner <b>object names only</b>
        /// (plus package-qualified short form). Never registers under a Diffuse leaf —
        /// mesh sections must keep the slot Material ObjectIndex for flag lookup
        /// (UE2 <c>GetSkin</c> / <c>Materials(Index).Material</c>).
        /// </summary>
        private static IReadOnlyDictionary<string, MaterialAlphaInfo>? LoadMaterialAlphaLookup(string? metaDir)
        {
            if (string.IsNullOrEmpty(metaDir) || !Directory.Exists(metaDir))
                return null;

            var lookup = new Dictionary<string, MaterialAlphaInfo>(StringComparer.OrdinalIgnoreCase);

            void Register(string? key, MaterialAlphaInfo info)
            {
                if (string.IsNullOrWhiteSpace(key))
                    return;

                string leaf = StripMetaExportSuffix(key);
                if (string.IsNullOrWhiteSpace(leaf))
                    return;

                if (lookup.TryGetValue(leaf, out MaterialAlphaInfo? existing) && existing != null)
                    lookup[leaf] = MergeAlphaInfo(existing, info);
                else
                    lookup[leaf] = info;

                // Also register package-qualified short form if present: "pkg.Name"
                int dot = leaf.LastIndexOf('.');
                if (dot >= 0 && dot < leaf.Length - 1)
                {
                    string shortLeaf = leaf.Substring(dot + 1);
                    if (lookup.TryGetValue(shortLeaf, out MaterialAlphaInfo? existingShort) && existingShort != null)
                        lookup[shortLeaf] = MergeAlphaInfo(existingShort, info);
                    else
                        lookup[shortLeaf] = info;
                }
            }

            try
            {
                foreach (string jsonFile in Directory.GetFiles(metaDir, "*.json"))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jsonFile));
                    var root = doc.RootElement;

                    if (root.TryGetProperty("MaterialBlends", out var blends)
                        && blends.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in blends.EnumerateObject())
                            Register(prop.Name, AlphaInfoFromBlendElement(prop.Value));
                    }

                    // Shaders carry AlphaTest/TwoSided/Opacity even when MaterialBlends
                    // still reports BlendMode=Opaque (OB_Normal + AlphaTest on foliage).
                    if (root.TryGetProperty("Shaders", out var shaders)
                        && shaders.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var shader in shaders.EnumerateArray())
                        {
                            string? name = shader.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                                ? n.GetString()
                                : null;
                            if (string.IsNullOrEmpty(name)) continue;

                            bool alphaTest = shader.TryGetProperty("AlphaTest", out var at)
                                && at.ValueKind == JsonValueKind.True;
                            bool twoSided = shader.TryGetProperty("TwoSided", out var ts)
                                && ts.ValueKind == JsonValueKind.True;
                            bool bAlphaTexture = shader.TryGetProperty("BAlphaTexture", out var ba)
                                && ba.ValueKind == JsonValueKind.True;
                            bool bMasked = shader.TryGetProperty("BMasked", out var bm)
                                && bm.ValueKind == JsonValueKind.True;
                            string? outputBlending = shader.TryGetProperty("OutputBlending", out var ob)
                                && ob.ValueKind == JsonValueKind.String
                                ? ob.GetString()
                                : null;
                            string? opacity = shader.TryGetProperty("Opacity", out var op)
                                && op.ValueKind == JsonValueKind.String
                                ? op.GetString()
                                : null;
                            bool hasOpacity = !string.IsNullOrWhiteSpace(opacity)
                                && !opacity.Equals("None", StringComparison.OrdinalIgnoreCase);
                            byte alphaRef = 0;
                            if (shader.TryGetProperty("AlphaRef", out var ar))
                            {
                                if (ar.ValueKind == JsonValueKind.Number && ar.TryGetByte(out byte b))
                                    alphaRef = b;
                                else if (ar.ValueKind == JsonValueKind.Number && ar.TryGetInt32(out int i))
                                    alphaRef = (byte)Math.Clamp(i, 0, 255);
                            }

                            // Texture bAlphaTexture → SRCALPHA blend (not AlphaTest→MASK).
                            string? blendMode = bAlphaTexture && !bMasked ? "Translucent" : null;
                            var info = BuildAlphaInfo(
                                blendMode: blendMode,
                                outputBlending: outputBlending,
                                alphaTest: alphaTest,
                                alphaRef: alphaRef,
                                twoSided: twoSided,
                                hasOpacity: hasOpacity);
                            if (info.IsOpaque && !info.DoubleSided) continue;

                            Register(name, info);
                        }
                    }
                }

                Console.WriteLine($"  Loaded {lookup.Count} material alpha mappings from {metaDir}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Warning: Failed to load material alpha metadata: {ex.Message}");
            }

            return lookup.Count > 0 ? lookup : null;
        }

        private static MaterialAlphaInfo AlphaInfoFromBlendElement(JsonElement el)
        {
            string? blendMode = el.TryGetProperty("BlendMode", out var bm) && bm.ValueKind == JsonValueKind.String
                ? bm.GetString()
                : null;
            string? outputBlending = el.TryGetProperty("OutputBlending", out var ob) && ob.ValueKind == JsonValueKind.String
                ? ob.GetString()
                : null;
            bool alphaTest = el.TryGetProperty("AlphaTest", out var at) && at.ValueKind == JsonValueKind.True;
            bool twoSided = el.TryGetProperty("TwoSided", out var ts) && ts.ValueKind == JsonValueKind.True;
            byte alphaRef = 0;
            if (el.TryGetProperty("AlphaRef", out var ar))
            {
                if (ar.ValueKind == JsonValueKind.Number && ar.TryGetByte(out byte b))
                    alphaRef = b;
                else if (ar.ValueKind == JsonValueKind.Number && ar.TryGetInt32(out int i))
                    alphaRef = (byte)Math.Clamp(i, 0, 255);
            }

            return BuildAlphaInfo(blendMode, outputBlending, alphaTest, alphaRef, twoSided);
        }

        /// <summary>
        /// Infer P1.4 Materials JSON + Art texture trees from an output under
        /// <c>Assets/_Project/Art/StaticMeshes</c> (or any Art subdirectory).
        /// </summary>
        private static void TryInferUnityArtSiblingDirs(
            string outDir,
            ref string? metaDir,
            ref string? textureDir,
            ref string? systextureDir)
        {
            string full = Path.GetFullPath(outDir);
            // Walk up to find .../Art
            string? art = full;
            for (int i = 0; i < 6 && art != null; i++)
            {
                if (string.Equals(Path.GetFileName(art), "Art", StringComparison.OrdinalIgnoreCase))
                    break;
                art = Directory.GetParent(art)?.FullName;
            }
            if (art == null || !string.Equals(Path.GetFileName(art), "Art", StringComparison.OrdinalIgnoreCase))
                return;

            string? project = Directory.GetParent(art)?.FullName; // _Project
            if (project == null) return;

            if (string.IsNullOrWhiteSpace(metaDir) || !LooksLikeMetaDirectory(metaDir))
            {
                string inferredMeta = Path.Combine(project, "Data", "Materials");
                if (LooksLikeMetaDirectory(inferredMeta))
                    metaDir = inferredMeta;
            }

            if (string.IsNullOrWhiteSpace(textureDir) || !Directory.Exists(textureDir))
            {
                string inferredTex = Path.Combine(art, "Textures");
                if (Directory.Exists(inferredTex))
                    textureDir = inferredTex;
            }

            if (string.IsNullOrWhiteSpace(systextureDir) || !Directory.Exists(systextureDir))
            {
                string inferredSys = Path.Combine(art, "systextures");
                if (Directory.Exists(inferredSys))
                    systextureDir = inferredSys;
            }
        }

        private static MaterialAlphaInfo BuildAlphaInfo(
            string? blendMode,
            string? outputBlending,
            bool alphaTest,
            byte alphaRef,
            bool twoSided,
            bool hasOpacity = false)
        {
            string? mode = null;
            float? cutoff = null;

            // Texture bAlphaTexture: FB_AlphaBlend + AlphaTest@0 (via blendMode Translucent).
            // Texture bMasked / OB_Masked: opaque MASK @127.
            // Interlude SetShaderMaterial: OB_Normal + Opacity → SRCALPHA blend;
            // AlphaTest may also enable (does not promote to opaque MASK).
            // UShader OB_Translucent is ONE/ONE additive — not SRCALPHA.
            bool translucent = string.Equals(blendMode, "Translucent", StringComparison.OrdinalIgnoreCase)
                || string.Equals(blendMode, "Alpha", StringComparison.OrdinalIgnoreCase);
            bool additive = string.Equals(blendMode, "Add", StringComparison.OrdinalIgnoreCase)
                || string.Equals(outputBlending, "OB_Brighten", StringComparison.OrdinalIgnoreCase)
                || string.Equals(outputBlending, "OB_Translucent", StringComparison.OrdinalIgnoreCase);
            bool normalWithOpacity = hasOpacity
                && (string.IsNullOrWhiteSpace(outputBlending)
                    || string.Equals(outputBlending, "OB_Normal", StringComparison.OrdinalIgnoreCase));
            bool masked = string.Equals(outputBlending, "OB_Masked", StringComparison.OrdinalIgnoreCase)
                || (string.Equals(blendMode, "Masked", StringComparison.OrdinalIgnoreCase)
                    && !normalWithOpacity && !translucent)
                || (alphaTest && !translucent && !normalWithOpacity && !additive);

            if (masked)
            {
                mode = "MASK";
                // OB_Masked / bMasked: AlphaRef=127 from meta, or default 128/255 when 0.
                cutoff = MaskedAlphaCutoff(alphaRef, alphaTest);
            }
            else if (translucent || normalWithOpacity)
            {
                mode = "BLEND";
                if (alphaTest || alphaRef != 0)
                    cutoff = Math.Clamp((alphaRef + 1) / 255f, 0f, 1f);
            }
            else if (additive)
            {
                mode = "BLEND";
            }
            else if (string.Equals(blendMode, "Darken", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(outputBlending, "OB_Darken", StringComparison.OrdinalIgnoreCase))
            {
                mode = "BLEND";
            }
            // Note: BlendMode "Modulate" is the Combiner default — do not treat as transparent.

            return new MaterialAlphaInfo
            {
                AlphaMode = mode,
                AlphaCutoff = cutoff,
                DoubleSided = twoSided,
                IsAdditive = additive,
            };
        }

        private static MaterialAlphaInfo MergeAlphaInfo(MaterialAlphaInfo a, MaterialAlphaInfo b)
        {
            return new MaterialAlphaInfo
            {
                AlphaMode = PreferAlphaMode(a.AlphaMode, b.AlphaMode),
                AlphaCutoff = PreferCutoff(a, b),
                DoubleSided = a.DoubleSided || b.DoubleSided,
                IsAdditive = a.IsAdditive || b.IsAdditive,
            };
        }

        private static string? PreferAlphaMode(string? a, string? b)
        {
            // Interlude: OB_Normal+Opacity is SRCALPHA blend (AlphaTest may clip on top).
            // Stale MaterialBlends "Masked" from AlphaTest-first must not beat Shader Opacity→BLEND.
            int Rank(string? m) => m switch
            {
                null => 0,
                _ when m.Equals("OPAQUE", StringComparison.OrdinalIgnoreCase) => 0,
                _ when m.Equals("MASK", StringComparison.OrdinalIgnoreCase) => 1,
                _ when m.Equals("BLEND", StringComparison.OrdinalIgnoreCase) => 2,
                _ => 0,
            };
            return Rank(b) > Rank(a) ? b : a;
        }

        private static float? PreferCutoff(MaterialAlphaInfo a, MaterialAlphaInfo b)
        {
            bool aMask = string.Equals(a.AlphaMode, "MASK", StringComparison.OrdinalIgnoreCase);
            bool bMask = string.Equals(b.AlphaMode, "MASK", StringComparison.OrdinalIgnoreCase);
            if (bMask && !aMask) return b.AlphaCutoff;
            if (aMask && !bMask) return a.AlphaCutoff;
            if (a.AlphaCutoff.HasValue && b.AlphaCutoff.HasValue)
                return Math.Min(a.AlphaCutoff.Value, b.AlphaCutoff.Value);
            return a.AlphaCutoff ?? b.AlphaCutoff;
        }

        /// <summary>
        /// MASK cutoff: authored AlphaTest/AlphaRef → (ref+1)/255; OB_Masked default → 128/255.
        /// </summary>
        private static float MaskedAlphaCutoff(byte alphaRef, bool alphaTest)
        {
            if (alphaTest || alphaRef != 0)
                return Math.Clamp((alphaRef + 1) / 255f, 0f, 1f);
            return 128f / 255f;
        }

        private static string StripMetaExportSuffix(string value)
        {
            string trimmed = value.Trim();
            var match = System.Text.RegularExpressions.Regex.Match(
                trimmed, @"^(.+?)\s*\((?:E|I)xport\[\d+\]\)$");
            return match.Success ? match.Groups[1].Value.Trim() : trimmed;
        }

        /// <summary>
        /// Loads a material→texture file mapping from material metadata JSON files.
        /// Maps shader/combiner export names to .png texture filenames (relative to Textures/ folder).
        /// </summary>
        private static IReadOnlyDictionary<string, string>? LoadTextureLookup(
            string? metaDir,
            string? textureDir = null,
            string? systextureDir = null)
        {
            if (string.IsNullOrEmpty(metaDir) || !Directory.Exists(metaDir))
                return null;

            var pngBasenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pngPkgKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void IndexPngs(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                foreach (string f in Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories))
                {
                    string baseName = Path.GetFileNameWithoutExtension(f);
                    string? parent = Path.GetDirectoryName(f);
                    string pkg = parent != null ? Path.GetFileName(parent) : "";
                    pngBasenames.Add(baseName);
                    pngBasenames.Add(baseName.Trim());
                    if (!string.IsNullOrWhiteSpace(pkg))
                    {
                        pngPkgKeys.Add($"{pkg}/{baseName}");
                        pngPkgKeys.Add($"{pkg}/{baseName.Trim()}");
                    }
                }
            }
            IndexPngs(textureDir);
            IndexPngs(systextureDir);

            string PickLeaf(IEnumerable<string> leaves)
            {
                var candidates = new List<(string TexName, string? FilePkg)>();
                void AddCandidate(string? texName, string? filePkg)
                {
                    if (string.IsNullOrWhiteSpace(texName)) return;
                    texName = texName.Trim();
                    if (candidates.Exists(x =>
                            string.Equals(x.TexName, texName, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(x.FilePkg, filePkg, StringComparison.OrdinalIgnoreCase)))
                        return;
                    candidates.Add((texName, filePkg));
                }

                // Leaves come from MaterialTextureMap (UE2/UModel GetParams Diffuse walk).
                // Cross-package imports are FilePackage.ObjectName.
                foreach (string leaf in leaves)
                {
                    if (TrySplitPackageTextureLeaf(leaf, out string? filePkg, out string texName))
                        AddCandidate(texName, filePkg);
                    else
                        AddCandidate(texName, null);
                }

                string? first = null;
                foreach (var (texName, filePkg) in candidates)
                {
                    string asBare = texName + ".png";
                    first ??= string.IsNullOrWhiteSpace(filePkg) ? asBare : $"{filePkg}/{texName}.png";

                    if (pngBasenames.Count == 0 && pngPkgKeys.Count == 0)
                        return first;

                    if (!string.IsNullOrWhiteSpace(filePkg)
                        && pngPkgKeys.Contains($"{filePkg}/{texName}"))
                        return $"{filePkg}/{texName}.png";

                    if (pngBasenames.Contains(texName))
                    {
                        // Prefer package-qualified when we know the file package.
                        if (!string.IsNullOrWhiteSpace(filePkg))
                            return $"{filePkg}/{texName}.png";
                        return asBare;
                    }
                }
                return first ?? string.Empty;
            }

            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Bare material names collide across UTX packages (WALL06, z_arm38, …).
            // Track conflicts and drop ambiguous bare keys so callers must use pkg.Name.
            var bareAmbiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void RegisterMapping(string? key, string picked, string? packageName)
            {
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(picked))
                    return;

                string leaf = key.Trim();
                int dot = leaf.LastIndexOf('.');
                if (dot >= 0 && dot < leaf.Length - 1)
                    leaf = leaf[(dot + 1)..];

                if (!string.IsNullOrWhiteSpace(packageName))
                    lookup[$"{packageName}.{leaf}"] = picked;

                if (bareAmbiguous.Contains(leaf))
                    return;

                if (!lookup.TryGetValue(leaf, out string? existing))
                {
                    lookup[leaf] = picked;
                    return;
                }

                if (!string.Equals(existing, picked, StringComparison.OrdinalIgnoreCase))
                {
                    lookup.Remove(leaf);
                    bareAmbiguous.Add(leaf);
                }
            }

            try
            {
                foreach (string jsonFile in Directory.GetFiles(metaDir, "*.json"))
                {
                    string json = File.ReadAllText(jsonFile);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    string? packageName = null;
                    if (root.TryGetProperty("PackageName", out var pkgEl)
                        && pkgEl.ValueKind == JsonValueKind.String)
                        packageName = pkgEl.GetString();
                    if (string.IsNullOrWhiteSpace(packageName))
                        packageName = Path.GetFileNameWithoutExtension(jsonFile);

                    if (root.TryGetProperty("MaterialTextureMap", out var matMap)
                        && matMap.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in matMap.EnumerateObject())
                        {
                            if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                            var leaves = new List<string>();
                            foreach (var tf in prop.Value.EnumerateArray())
                            {
                                if (tf.ValueKind == JsonValueKind.String)
                                    leaves.Add(tf.GetString()!);
                            }
                            if (leaves.Count == 0) continue;
                            string picked = PickLeaf(leaves);
                            RegisterMapping(prop.Name, picked, packageName);
                        }
                    }

                    if (root.TryGetProperty("Shaders", out var shaders))
                    {
                        foreach (var shader in shaders.EnumerateArray())
                        {
                            string? shaderName = shader.GetProperty("Name").GetString();
                            if (string.IsNullOrEmpty(shaderName))
                                continue;

                            string? picked = null;
                            if (shader.TryGetProperty("Diffuse", out var diffuse)
                                && diffuse.ValueKind == JsonValueKind.String)
                            {
                                picked = ResolveExportRefToFilename(diffuse.GetString()!);
                            }
                            else if (shader.TryGetProperty("TextureFiles", out var texFiles)
                                     && texFiles.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var tf in texFiles.EnumerateArray())
                                {
                                    if (tf.ValueKind != JsonValueKind.String) continue;
                                    picked = ResolveExportRefToFilename(tf.GetString()!);
                                    break;
                                }
                            }

                            if (string.IsNullOrWhiteSpace(picked))
                                continue;
                            // Prefer MaterialTextureMap; fill Shader Diffuse only if unset for pkg.key.
                            string leaf = shaderName;
                            int d = leaf.LastIndexOf('.');
                            if (d >= 0 && d < leaf.Length - 1)
                                leaf = leaf[(d + 1)..];
                            string pkgKey = $"{packageName}.{leaf}";
                            if (!lookup.ContainsKey(pkgKey))
                                RegisterMapping(shaderName, picked, packageName);
                        }
                    }
                }

                var shortNameLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in lookup)
                {
                    var match = System.Text.RegularExpressions.Regex.Match(kv.Key, @"^(.+?)\s*\((E|I)");
                    if (match.Success)
                        shortNameLookup[match.Groups[1].Value.Trim()] = kv.Value;
                }

                foreach (var kv in shortNameLookup)
                    RegisterMapping(kv.Key, kv.Value, packageName: null);

                Console.WriteLine(
                    $"  Loaded {lookup.Count} material→texture mappings from {metaDir}"
                    + (bareAmbiguous.Count > 0
                        ? $" ({bareAmbiguous.Count} ambiguous bare names require package.Name)"
                        : ""));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Warning: Failed to load material metadata: {ex.Message}");
            }
            return lookup.Count > 0 ? lookup : null;
        }

        private static bool LooksLikeMetaDirectory(string dir)
        {
            try
            {
                return Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool LooksLikeTextureDirectory(string dir)
        {
            try
            {
                return Directory.GetFiles(dir, "*.tga", SearchOption.AllDirectories).Length > 0
                    || Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories).Length > 0
                    || Directory.GetFiles(dir, "*.dds", SearchOption.AllDirectories).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveExportRefToFilename(string refStr)
        {
            // "package.TextureName (Export[N])" or "TextureName (Export[N])" → basename.png
            // Cross-package leaves may already be "FX_E_T.Water02".
            if (TrySplitPackageTextureLeaf(refStr, out string? filePkg, out string texName))
                return string.IsNullOrWhiteSpace(filePkg) ? texName + ".png" : $"{filePkg}/{texName}.png";
            return texName + ".png";
        }

        /// <summary>
        /// Parse MaterialTextureMap leaf: <c>FilePackage.Object</c> or
        /// <c>FilePackage.Group.Object</c> (UE path). File package = first segment,
        /// texture basename = last. Strips <c>(Export|Import[N])</c>.
        /// </summary>
        private static bool TrySplitPackageTextureLeaf(
            string leaf,
            out string? filePackage,
            out string textureName)
        {
            filePackage = null;
            textureName = "";
            if (string.IsNullOrWhiteSpace(leaf))
                return false;

            string core = leaf.Trim();
            int paren = core.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0)
                core = core[..paren].Trim();
            if (core.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || core.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
                core = Path.GetFileNameWithoutExtension(core);

            // Already "pkg/name.png" style from a prior PickLeaf
            if (core.Contains('/') || core.Contains('\\'))
            {
                string norm = core.Replace('\\', '/');
                int slash = norm.LastIndexOf('/');
                filePackage = norm[..slash];
                textureName = norm[(slash + 1)..];
                return !string.IsNullOrWhiteSpace(filePackage);
            }

            string[] parts = core.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                filePackage = parts[0];
                textureName = parts[^1];
                return true;
            }

            textureName = core;
            return false;
        }

        /// <summary>
        /// Merges two path lookups. First lookup has priority (Textures over systextures).
        /// </summary>
        private static IReadOnlyDictionary<string, string>? MergeLookups(
            IReadOnlyDictionary<string, string>? first,
            IReadOnlyDictionary<string, string>? second)
        {
            if (first == null) return second;
            if (second == null) return first;

            var merged = new Dictionary<string, string>(first, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in second)
            {
                if (!merged.ContainsKey(kv.Key))
                    merged[kv.Key] = kv.Value;
            }
            return merged;
        }

        /// <summary>
        /// Builds a filename/basename → absolute path lookup for source textures.
        /// This enables embedding textures into GLB even when metadata only carries short names.
        /// </summary>
        private static IReadOnlyDictionary<string, string>? LoadTexturePathLookup(string? textureDir)
        {
            if (string.IsNullOrWhiteSpace(textureDir) || !Directory.Exists(textureDir))
                return null;

            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string file in Directory.GetFiles(textureDir, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file);
                    if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".tga", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".dds", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(file);
                    string baseName = Path.GetFileNameWithoutExtension(file);
                    string? parentDir = Path.GetDirectoryName(file);
                    string packageName = parentDir != null ? Path.GetFileName(parentDir) : "";

                    void Reg(string key)
                    {
                        if (!string.IsNullOrWhiteSpace(key) && !lookup.ContainsKey(key))
                            lookup[key] = file;
                    }

                    Reg(fileName);
                    Reg(baseName);

                    // Metadata commonly points to .png names even when source exists as png/dds.
                    string asPngKey = baseName + ".png";
                    Reg(asPngKey);

                    // Trailing-space UE names → trimmed material refs.
                    string trimmed = baseName.Trim();
                    if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                    {
                        Reg(trimmed);
                        Reg(trimmed + ".png");
                    }

                    if (!string.IsNullOrWhiteSpace(packageName))
                    {
                        Reg($"{packageName}/{baseName}");
                        Reg($"{packageName}/{fileName}");
                        Reg($"{packageName}/{asPngKey}");
                        if (!string.Equals(trimmed, baseName, StringComparison.Ordinal))
                        {
                            Reg($"{packageName}/{trimmed}");
                            Reg($"{packageName}/{trimmed}.png");
                        }
                    }
                }

                Console.WriteLine($"  Indexed {lookup.Count} texture keys from {textureDir}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  Warning: Failed to index texture directory: {ex.Message}");
            }

            return lookup.Count > 0 ? lookup : null;
        }
    }
}