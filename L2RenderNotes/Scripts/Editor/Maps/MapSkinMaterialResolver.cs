using System;
using System.Collections.Generic;
using L2.Editor.Rendering;
using L2.Rendering;
using UnityEngine;

namespace L2.Editor.Maps
{
    /// <summary>
    /// Resolves UNR SMA <c>Skins[slot] → Material</c> via full UE2 Shader channels (P6.0).
    /// No invented textures — miss = leave mesh default.
    /// </summary>
    public sealed class MapSkinMaterialResolver
    {
        private readonly MaterialMetaChannelLookup _lookup = MaterialMetaChannelLookup.FromUnityProject();
        private Shader _urpLit;

        public int Applied { get; private set; }
        public int ChannelsApplied { get; private set; }
        public int MissingTexture { get; private set; }
        public int SlotOutOfRange { get; private set; }
        public int SkippedEmpty { get; private set; }

        /// <summary>Apply UE2 channels to every material slot (default GLB mats).</summary>
        public int ApplyAllChannels(GameObject instance)
        {
            int n = Ue2InstanceMaterialPass.ApplyAll(instance, _lookup);
            ChannelsApplied += n;
            return n;
        }

        public void ApplySkins(GameObject instance, MapSkinJson[] skins)
        {
            if (instance == null || skins == null || skins.Length == 0)
                return;

            var slots = BuildFlatMaterialSlots(instance);
            if (slots.Count == 0)
                return;

            var matsByRenderer = new Dictionary<Renderer, Material[]>();
            foreach (var (renderer, _) in slots)
            {
                if (!matsByRenderer.ContainsKey(renderer))
                {
                    // sharedMaterials — never .materials (edit-mode leak + "(Instance)" dupes).
                    // Strip prior in-slot env-add leftovers; env lives on overlay child.
                    var shared = renderer.sharedMaterials;
                    var copy = new List<Material>(shared.Length);
                    for (int i = 0; i < shared.Length; i++)
                    {
                        if (Ue2UrpMaterialApplicator.IsEnvAddMaterial(shared[i]))
                            continue;
                        copy.Add(shared[i]);
                    }
                    matsByRenderer[renderer] = copy.ToArray();
                }
            }

            var lit = ResolveLitShader();
            foreach (var skin in skins)
            {
                if (skin == null || string.IsNullOrWhiteSpace(skin.material))
                {
                    SkippedEmpty++;
                    continue;
                }

                if (skin.slot < 0 || skin.slot >= slots.Count)
                {
                    SlotOutOfRange++;
                    continue;
                }

                var (renderer, localIndex) = slots[skin.slot];
                Material[] mats = matsByRenderer[renderer];
                if (localIndex < 0 || localIndex >= mats.Length)
                {
                    SlotOutOfRange++;
                    continue;
                }

                if (!Ue2InstanceMaterialPass.ApplySlot(
                        mats[localIndex], skin.material, _lookup, lit,
                        out Material inst, out _))
                {
                    MissingTexture++;
                    continue;
                }

                inst.name = $"{inst.name}_skin{skin.slot}";
                mats[localIndex] = inst;
                Applied++;
            }

            foreach (var kv in matsByRenderer)
            {
                kv.Key.sharedMaterials = kv.Value;
                Ue2InstanceMaterialPass.SyncEnvOverlaysForRenderer(kv.Key, _lookup);
                Ue2UrpMaterialApplicator.EnableVertexColorLitIfNeeded(kv.Key);
            }
        }

        private static List<(Renderer renderer, int localIndex)> BuildFlatMaterialSlots(GameObject instance)
        {
            var list = new List<(Renderer, int)>();
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (Ue2EnvOverlaySync.IsOverlayRenderer(renderer))
                    continue;
                Material[] shared = renderer.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;
                int local = 0;
                for (int i = 0; i < shared.Length; i++)
                {
                    if (Ue2UrpMaterialApplicator.IsEnvAddMaterial(shared[i]))
                        continue;
                    list.Add((renderer, local));
                    local++;
                }
            }

            return list;
        }

        private Shader ResolveLitShader()
        {
            if (_urpLit == null)
                _urpLit = Shader.Find(Ue2UrpMaterialApplicator.UrpLitShaderName);
            if (_urpLit != null)
                return _urpLit;
            return Shader.Find("Standard");
        }
    }
}
