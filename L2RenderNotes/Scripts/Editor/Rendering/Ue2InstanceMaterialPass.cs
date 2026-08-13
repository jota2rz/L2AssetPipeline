using System;
using System.Collections.Generic;
using L2.Rendering;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Rendering
{
    /// <summary>
    /// Applies UE2 <c>Engine.Shader</c> channels using the exact material object path from
    /// convert (<c>Package.Group.Name</c> / <c>l2MaterialRef</c>). No package guessing.
    /// TexEnvMap specular uses a child overlay renderer (URP one-material-per-submesh limit).
    /// </summary>
    public static class Ue2InstanceMaterialPass
    {
        public static int ApplyAll(GameObject instance, MaterialMetaChannelLookup lookup = null)
        {
            if (instance == null) return 0;
            lookup ??= MaterialMetaChannelLookup.FromUnityProject();
            var lit = Shader.Find(Ue2UrpMaterialApplicator.UrpLitShaderName);
            int applied = 0;

            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (Ue2EnvOverlaySync.IsOverlayRenderer(renderer))
                    continue;

                var mats = renderer.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;

                var next = new List<Material>(mats.Length);
                var envBySlot = new List<Material>(mats.Length);
                bool changed = false;

                for (int i = 0; i < mats.Length; i++)
                {
                    // Strip prior in-slot env adds from the broken Forward+ multipass attempt.
                    if (Ue2UrpMaterialApplicator.IsEnvAddMaterial(mats[i]))
                    {
                        changed = true;
                        continue;
                    }

                    next.Add(mats[i]);
                    envBySlot.Add(null);

                    string matRef = MaterialRefFromGlbName(mats[i]);
                    if (string.IsNullOrWhiteSpace(matRef))
                        continue;
                    if (!lookup.TryGetChannels(matRef, out Ue2ShaderChannels channels) || channels == null)
                        continue;

                    var tex = Ue2ArtTextureLoader.LoadAll(channels, lookup);
                    if (!tex.Any)
                        continue;

                    bool preserveDoubleSided = IsDoubleSided(mats[i]);
                    var preserveBlend = TryReadBlendSurface(mats[i]);
                    Material inst = Ue2UrpMaterialApplicator.EnsureUrpLit(mats[i], lit);
                    inst.name = $"{channels.Package}.{channels.ShaderName}_ue2";
                    Ue2UrpMaterialApplicator.Apply(
                        inst, channels, tex, preserveDoubleSided, preserveBlend, out Material envAdd);
                    next[next.Count - 1] = inst;
                    envBySlot[envBySlot.Count - 1] = envAdd;
                    TryAttachTextureAnim(renderer, channels, inst);
                    changed = true;
                    applied++;
                }

                if (changed)
                {
                    renderer.sharedMaterials = next.ToArray();
                    Ue2EnvOverlaySync.Sync(renderer, envBySlot);
                }

                Ue2UrpMaterialApplicator.EnableVertexColorLitIfNeeded(renderer);
            }

            return applied;
        }

        public static bool ApplySlot(
            Material source,
            string materialRef,
            MaterialMetaChannelLookup lookup,
            Shader lit,
            out Material result) =>
            ApplySlot(source, materialRef, lookup, lit, out result, out _);

        public static bool ApplySlot(
            Material source,
            string materialRef,
            MaterialMetaChannelLookup lookup,
            Shader lit,
            out Material result,
            out Material envAddMaterial)
        {
            result = source;
            envAddMaterial = null;
            if (string.IsNullOrWhiteSpace(materialRef) || lookup == null)
                return false;
            if (!lookup.TryGetChannels(materialRef, out Ue2ShaderChannels channels) || channels == null)
                return false;
            var tex = Ue2ArtTextureLoader.LoadAll(channels, lookup);
            if (!tex.Any)
                return false;

            bool preserveDoubleSided = IsDoubleSided(source);
            var preserveBlend = TryReadBlendSurface(source);
            result = Ue2UrpMaterialApplicator.EnsureUrpLit(source, lit);
            result.name = $"{channels.Package}.{channels.ShaderName}_ue2";
            Ue2UrpMaterialApplicator.Apply(
                result, channels, tex, preserveDoubleSided, preserveBlend, out envAddMaterial);
            return true;
        }

        /// <summary>
        /// After skin slots are written (base mats only), attach/update env overlay children.
        /// </summary>
        public static void SyncEnvOverlaysForRenderer(Renderer renderer, MaterialMetaChannelLookup lookup)
        {
            if (renderer == null || Ue2EnvOverlaySync.IsOverlayRenderer(renderer))
                return;
            lookup ??= MaterialMetaChannelLookup.FromUnityProject();
            var mats = renderer.sharedMaterials;
            if (mats == null) return;

            var envBySlot = new List<Material>(mats.Length);
            for (int i = 0; i < mats.Length; i++)
            {
                Material env = null;
                string matRef = MaterialRefFromGlbName(mats[i]);
                if (!string.IsNullOrWhiteSpace(matRef)
                    && lookup.TryGetChannels(matRef, out Ue2ShaderChannels channels)
                    && channels != null
                    && channels.SpecularIsEnvMap)
                {
                    var tex = Ue2ArtTextureLoader.LoadAll(channels, lookup);
                    if (tex.SpecularEnvCube != null)
                    {
                        env = Ue2UrpMaterialApplicator.CreateEnvAddMaterial(
                            tex.SpecularEnvCube,
                            tex.SpecularityMask,
                            channels.ModulateSpecular2X,
                            channels.TwoSided || IsDoubleSided(mats[i]),
                            Ue2UrpMaterialApplicator.IsWorldEnvMap(channels));
                    }
                }
                envBySlot.Add(env);
            }
            Ue2EnvOverlaySync.Sync(renderer, envBySlot);
        }

        static bool IsDoubleSided(Material mat)
        {
            if (mat == null) return false;
            if (mat.HasProperty("_Cull") && Mathf.Approximately(mat.GetFloat("_Cull"), 0f))
                return true;
            return false;
        }

        static Ue2UrpSurfaceKind? TryReadBlendSurface(Material mat)
        {
            if (mat == null) return null;

            bool alphaClip = mat.HasProperty("_AlphaClip")
                             && mat.GetFloat("_AlphaClip") > 0.5f;
            bool transparent = mat.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")
                               || (mat.HasProperty("_Surface") && mat.GetFloat("_Surface") > 0.5f)
                               || mat.renderQueue >= (int)UnityEngine.Rendering.RenderQueue.Transparent;

            if (alphaClip && !transparent)
                return Ue2UrpSurfaceKind.Masked;
            if (transparent)
                return alphaClip ? Ue2UrpSurfaceKind.Masked : Ue2UrpSurfaceKind.Transparent;
            return null;
        }

        public static string MaterialRefFromGlbName(Material mat)
        {
            if (mat == null) return null;
            string n = mat.name ?? "";
            if (n.EndsWith("_ue2", StringComparison.Ordinal))
                n = n.Substring(0, n.Length - 4);
            int skin = n.LastIndexOf("_skin", StringComparison.Ordinal);
            if (skin > 0) n = n.Substring(0, skin);

            int paren = n.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) n = n.Substring(0, paren);
            n = n.Trim();
            if (string.IsNullOrEmpty(n) || n.Equals("Default", StringComparison.OrdinalIgnoreCase))
                return null;

            MaterialMetaChannelLookup.ParseRef(n, out string package, out string leaf);
            if (string.IsNullOrEmpty(package) || string.IsNullOrEmpty(leaf))
                return null;
            return n;
        }

        static void TryAttachTextureAnim(Renderer renderer, Ue2ShaderChannels channels, Material mat)
        {
            if (renderer == null || channels == null || mat == null)
                return;

            string leaf = channels.DiffuseLeaf ?? channels.DiffuseMaterial;
            if (string.IsNullOrWhiteSpace(leaf))
                return;

            string entry = L2TextureAnimLookup.ResolveEntryLeaf(channels.Package, leaf);
            if (string.IsNullOrEmpty(entry))
                return;
            if (!L2TextureAnimLookup.TryGetGraph(channels.Package, entry, out L2TextureAnimLookup.AnimGraph graph))
                return;

            var frames = new List<Texture2D>();
            if (graph.frames != null)
            {
                foreach (var frame in graph.frames)
                {
                    if (frame == null || !frame.hasPixels || string.IsNullOrEmpty(frame.png))
                        continue;
                    var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(frame.png);
                    if (tex != null)
                        frames.Add(tex);
                }
            }

            if (frames.Count == 0)
                return;

            var player = renderer.GetComponent<L2TextureAnimPlayer>();
            if (player == null)
                player = renderer.gameObject.AddComponent<L2TextureAnimPlayer>();
            player.frames = frames.ToArray();
            player.minFrameRate = graph.minFrameRate;
            player.maxFrameRate = graph.maxFrameRate;
            mat.SetTexture("_BaseMap", frames[0]);
        }
    }
}
