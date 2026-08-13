using System;
using System.Collections.Generic;
using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// URP-free bridge so Gameplay can talk to the sky path without referencing
    /// <see cref="L2SkyBackdropFeature"/> (inherits <c>ScriptableRendererFeature</c>).
    /// </summary>
    public static class L2SkyCelestialRegistry
    {
        public const string SkyLayerName = "L2Sky";

        /// <summary>Gameplay assigns this so each camera's sky pass can FSkySceneNode-follow.</summary>
        public static Action<Camera> BindSkyToCamera;

        /// <summary>
        /// Gameplay assigns this to emit sun lens-flare quads (pixel-space TRS matrices +
        /// materials) for a camera. Returns the count added. See <c>L2SkySunFlares</c>.
        /// </summary>
        public static Func<Camera, List<Matrix4x4>, List<Material>, int> BuildLensFlareDraws;

        /// <summary>Unit quad (±0.5, UV 0-1) for lens-flare draws.</summary>
        public static Func<Mesh> LensFlareQuad;

        static readonly List<Renderer> Renderers = new List<Renderer>(4);

        public static int Count => Renderers.Count;

        public static void Register(Renderer renderer)
        {
            if (renderer == null)
                return;
            if (!Renderers.Contains(renderer))
                Renderers.Add(renderer);
        }

        public static void Unregister(Renderer renderer)
        {
            if (renderer == null)
                return;
            Renderers.Remove(renderer);
        }

        /// <summary>Prune nulls; copy live renderers into <paramref name="dst"/> (cleared first).</summary>
        public static void CopyLive(List<Renderer> dst)
        {
            if (dst == null)
                return;
            dst.Clear();
            for (int i = Renderers.Count - 1; i >= 0; i--)
            {
                if (Renderers[i] == null)
                {
                    Renderers.RemoveAt(i);
                    continue;
                }

                dst.Add(Renderers[i]);
            }
        }
    }
}
