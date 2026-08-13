using System;
using System.IO;
using L2.Rendering;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Rendering
{
    /// <summary>Loads Art/Textures + systextures PNGs for UE2 channel leaves.</summary>
    public static class Ue2ArtTextureLoader
    {
        const string TexturesRoot = "Assets/_Project/Art/Textures";
        const string SystexturesRoot = "Assets/_Project/Art/systextures";

        public static Texture2D LoadLeaf(string materialPackage, string leaf)
        {
            if (string.IsNullOrWhiteSpace(leaf))
                return null;

            string core = MaterialMetaChannelLookup.StripExportSuffix(leaf);
            // Cubemap / TexEnvMap class-name leaves are not 2D UV maps.
            if (core.StartsWith("TexEnvMap", StringComparison.OrdinalIgnoreCase)
                || core.StartsWith("Cubemap", StringComparison.OrdinalIgnoreCase))
                return null;

            string filePkg = materialPackage;
            string texName = core;
            string[] parts = core.Split('.');
            if (parts.Length >= 2)
            {
                filePkg = parts[0];
                texName = parts[^1];
            }

            // MTM leaves / face refs may still carry " (Export[N])" after a Split.
            filePkg = MaterialMetaChannelLookup.StripExportSuffix(filePkg);
            texName = MaterialMetaChannelLookup.StripExportSuffix(texName);
            if (string.IsNullOrWhiteSpace(filePkg) || string.IsNullOrWhiteSpace(texName))
                return null;
            if (texName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;

            string path = FindPng(filePkg, texName);
            if (path == null && !string.IsNullOrEmpty(materialPackage)
                && !string.Equals(materialPackage, filePkg, StringComparison.OrdinalIgnoreCase))
                path = FindPng(materialPackage, texName);
            // Do not FindPngAnywhere — cross-package basename collisions (arch05, etc.).
            return path != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(path) : null;
        }

        public static Ue2ChannelTextures LoadAll(
            Ue2ShaderChannels channels,
            MaterialMetaChannelLookup lookup = null)
        {
            var t = new Ue2ChannelTextures();
            if (channels == null) return t;
            string pkg = channels.Package;

            // FIX-P6.0-11: when authored Diffuse is a Combiner, bake M1⊗M2 (+mask) instead of
            // MTM first-leaf flatten (UT2 HandleCombinedMaterial / Interlude FUN_10014400).
            lookup ??= MaterialMetaChannelLookup.FromUnityProject();
            string authoredDiffuse = channels.DiffuseMaterial ?? channels.DiffuseLeaf;
            Texture2D combinerBake = Ue2CombinerDiffuseBake.TryBake(lookup, pkg, authoredDiffuse);
            t.Diffuse = combinerBake != null
                ? combinerBake
                : LoadLeaf(pkg, channels.DiffuseLeaf);

            t.Opacity = LoadLeaf(pkg, channels.OpacityLeaf);
            if (!channels.SpecularIsEnvMap)
                t.Specular = LoadLeaf(pkg, channels.SpecularLeaf);
            t.SpecularityMask = LoadLeaf(pkg, channels.SpecularityMaskLeaf);
            t.SelfIllumination = LoadLeaf(pkg, channels.SelfIlluminationLeaf);
            t.SelfIlluminationMask = LoadLeaf(pkg, channels.SelfIlluminationMaskLeaf);
            t.Detail = LoadLeaf(pkg, channels.DetailLeaf);
            t.NormalMap = LoadLeaf(pkg, channels.NormalMapLeaf);
            if (channels.SpecularIsEnvMap)
                t.SpecularEnvCube = LoadCubemap(pkg, channels.SpecularEnvFaces);
            return t;
        }

        /// <summary>
        /// Builds a runtime Cubemap from UCubemap.Faces PNG leaves (often the same Texture ×6).
        /// </summary>
        public static Cubemap LoadCubemap(string materialPackage, string[] faces)
        {
            if (faces == null || faces.Length < 6)
                return null;

            // Some UCubemap exports only tag a subset of Faces[] (odd slots null). L2 often
            // stamps one Texture on every face — fill holes from the first available leaf.
            string fallback = null;
            for (int i = 0; i < 6; i++)
            {
                if (!string.IsNullOrWhiteSpace(faces[i]))
                {
                    fallback = faces[i];
                    break;
                }
            }

            if (fallback == null)
                return null;

            Texture2D[] faceTex = new Texture2D[6];
            int size = 0;
            for (int i = 0; i < 6; i++)
            {
                string leaf = string.IsNullOrWhiteSpace(faces[i]) ? fallback : faces[i];
                faceTex[i] = LoadLeaf(materialPackage, leaf);
                if (faceTex[i] == null)
                    return null;
                if (size == 0)
                    size = Math.Max(faceTex[i].width, faceTex[i].height);
            }

            if (size <= 0)
                return null;

            // Readable copy — imported PNGs are often non-readable.
            var cube = new Cubemap(size, TextureFormat.RGBA32, false)
            {
                name = "Ue2EnvCube",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };

            // Unity CubemapFace order: +X -X +Y -Y +Z -Z matches UE2 Faces[0..5].
            var unityFaces = new[]
            {
                CubemapFace.PositiveX, CubemapFace.NegativeX,
                CubemapFace.PositiveY, CubemapFace.NegativeY,
                CubemapFace.PositiveZ, CubemapFace.NegativeZ,
            };

            for (int i = 0; i < 6; i++)
            {
                Texture2D readable = MakeReadable(faceTex[i], size);
                if (readable == null)
                    return null;
                Color[] pixels = readable.GetPixels();
                cube.SetPixels(pixels, unityFaces[i]);
                if (readable != faceTex[i])
                    UnityEngine.Object.DestroyImmediate(readable);
            }

            cube.Apply(false, true);
            return cube;
        }

        static Texture2D MakeReadable(Texture2D src, int size)
        {
            if (src == null) return null;
            if (src.isReadable && src.width == size && src.height == size)
                return src;

            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            tex.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }

        static string FindPng(string pkg, string leaf)
        {
            if (string.IsNullOrEmpty(pkg) || string.IsNullOrEmpty(leaf))
                return null;
            foreach (string root in new[] { TexturesRoot, SystexturesRoot })
            {
                string rel = $"{root}/{pkg}/{leaf}.png";
                if (File.Exists(ToAbs(rel)))
                    return rel;

                string parent = ToAbs(root);
                if (!Directory.Exists(parent)) continue;
                foreach (string d in Directory.GetDirectories(parent))
                {
                    if (!string.Equals(Path.GetFileName(d), pkg, System.StringComparison.OrdinalIgnoreCase))
                        continue;
                    foreach (string f in Directory.GetFiles(d, "*.png"))
                    {
                        if (string.Equals(Path.GetFileNameWithoutExtension(f), leaf,
                                System.StringComparison.OrdinalIgnoreCase))
                            return $"{root}/{Path.GetFileName(d)}/{Path.GetFileName(f)}";
                    }
                }
            }

            return null;
        }

        static string ToAbs(string assetPath) =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
    }
}
