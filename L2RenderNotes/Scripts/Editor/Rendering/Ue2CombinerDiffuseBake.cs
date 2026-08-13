using System;
using System.Collections.Generic;
using L2.Rendering;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Rendering
{
    /// <summary>
    /// Bakes UE2 <c>UCombiner</c> Diffuse graphs to a Texture2D (static snapshot).
    /// TexModifiers apply UT2 GetMatrix UV at t=0; nested Combiners recurse.
    /// Ops from UT2 <c>HandleCombinedMaterial</c> / Interlude <c>FUN_10014400</c>.
    /// </summary>
    public static class Ue2CombinerDiffuseBake
    {
        const int MaxDepth = 10;

        public static Texture2D TryBake(
            MaterialMetaChannelLookup lookup,
            string package,
            string materialName)
        {
            if (lookup == null || string.IsNullOrWhiteSpace(package)
                || string.IsNullOrWhiteSpace(materialName))
                return null;

            string core = MaterialMetaChannelLookup.StripExportSuffix(materialName);
            if (!lookup.IsCombiner(package, core))
                return null;

            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return Resolve(lookup, package, core, 0, visiting);
        }

        static Texture2D Resolve(
            MaterialMetaChannelLookup lookup,
            string package,
            string materialName,
            int depth,
            HashSet<string> visiting)
        {
            if (depth > MaxDepth || string.IsNullOrWhiteSpace(materialName))
                return null;

            string core = MaterialMetaChannelLookup.StripExportSuffix(materialName);
            string key = package + "." + core;
            if (!visiting.Add(key))
                return null;

            try
            {
                if (lookup.TryGetConstantColor(package, core, out Color cc))
                    return Ue2ChannelTextureBake.SolidColor(cc, core);

                if (lookup.TryGetTexModifier(package, core, out var mod)
                    && !string.IsNullOrWhiteSpace(mod.Material))
                {
                    Texture2D child = Resolve(lookup, package, mod.Material, depth + 1, visiting);
                    if (child == null)
                        return null;
                    // Static snapshot at t=0 (oscillator phase still shifts UV). Live anim → P6.3.
                    Texture2D baked = Ue2ChannelTextureBake.BakeTexModifierUv(child, mod, timeSeconds: 0f);
                    if (baked != null && !ReferenceEquals(baked, child)
                        && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(child)))
                        UnityEngine.Object.DestroyImmediate(child);
                    return baked ?? child;
                }

                if (lookup.TryGetCombiner(package, core, out var comb))
                    return BakeCombinerNode(lookup, package, comb, depth, visiting);

                return Ue2ArtTextureLoader.LoadLeaf(package, core);
            }
            finally
            {
                visiting.Remove(key);
            }
        }

        static Texture2D BakeCombinerNode(
            MaterialMetaChannelLookup lookup,
            string package,
            MaterialMetaChannelLookup.CombinerCache comb,
            int depth,
            HashSet<string> visiting)
        {
            string m1n = MaterialMetaChannelLookup.StripExportSuffix(comb.Material1);
            string m2n = MaterialMetaChannelLookup.StripExportSuffix(comb.Material2);
            if (string.IsNullOrWhiteSpace(m1n))
                return null;

            Texture2D t1 = Resolve(lookup, package, m1n, depth + 1, visiting);
            Texture2D t2 = string.IsNullOrWhiteSpace(m2n)
                ? null
                : Resolve(lookup, package, m2n, depth + 1, visiting);
            Texture2D mask = string.IsNullOrWhiteSpace(comb.Mask)
                ? null
                : Resolve(lookup, package, MaterialMetaChannelLookup.StripExportSuffix(comb.Mask),
                    depth + 1, visiting);

            if (t1 == null && t2 == null)
                return null;

            string op = comb.CombineOperation ?? "CO_Multiply";
            if (op.Equals("CO_Add_With_Mask_Modulation", StringComparison.OrdinalIgnoreCase))
            {
                // UT2 swaps so a simple bitmap is TEXTURE. Prefer non-Combiner operand as tex.
                bool m1Comb = lookup.IsCombiner(package, m1n);
                bool m2Comb = !string.IsNullOrWhiteSpace(m2n) && lookup.IsCombiner(package, m2n);
                if (m1Comb && !m2Comb)
                    return Ue2ChannelTextureBake.BakeModulateAlphaAdd(t1, t2); // CURRENT=M1, TEXTURE=M2
                if (!m1Comb && m2Comb)
                    return Ue2ChannelTextureBake.BakeModulateAlphaAdd(t2, t1); // swapped
                // Both simple or both complex — treat M2 as TEXTURE when present.
                return Ue2ChannelTextureBake.BakeModulateAlphaAdd(t1, t2 ?? t1);
            }

            return Ue2ChannelTextureBake.BakeCombiner(
                t1, t2, mask,
                op, comb.AlphaOperation,
                comb.InvertMask, comb.Modulate2X, comb.Modulate4X);
        }
    }
}
