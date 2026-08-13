using UnityEngine;
using UnityEngine.Rendering;

namespace L2.Rendering
{
    /// <summary>
    /// ZoneInfo DistanceFog → shader globals. Interlude applies this as D3D
    /// <c>FOGTABLEMODE</c> / <c>D3DFOG_LINEAR</c> during the draw (not URP MixFog
    /// keywords, which Game view does not select). See docs/FINDINGS.md (sky / fog).
    /// </summary>
    public static class L2DistanceFogGlobals
    {
        public static readonly int ParamsId = Shader.PropertyToID("_L2FogParams");
        public static readonly int ColorId = Shader.PropertyToID("_L2FogColor");

        public static void PushFromRenderSettings()
        {
            bool on = RenderSettings.fog && RenderSettings.fogMode == FogMode.Linear;
            float start = RenderSettings.fogStartDistance;
            float end = Mathf.Max(start + 0.01f, RenderSettings.fogEndDistance);
            // D3D8 table fog lerps in the gamma framebuffer; the shader converts the
            // scene color to sRGB, mixes with this authored sRGB color, converts back.
            // Use SetGlobalVector (not SetGlobalColor) so the authored 0–1 sRGB bytes are
            // not reinterpreted by Unity's color-space upload path.
            Color c = RenderSettings.fogColor;

            Shader.SetGlobalVector(ParamsId, new Vector4(start, end, on ? 1f : 0f, 0f));
            Shader.SetGlobalVector(ColorId, new Vector4(c.r, c.g, c.b, c.a));
        }
    }
}
