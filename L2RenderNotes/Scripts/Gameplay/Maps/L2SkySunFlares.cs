using System.Collections.Generic;
using UnityEngine;

namespace L2.Gameplay.Maps
{
    /// <summary>
    /// Interlude sun lens-flare chain (Engine.dll <c>FUN_10657c00</c>, verified):
    /// SkyZoneInfo <c>LensFlare[12]</c> / <c>LensFlareOffset</c> / <c>LensFlareScale</c>.
    /// Screen-space: <c>flare = sun + 2*offset*(center - sun)</c>;
    /// <c>size = min(round(scale * round(W*0.12) * (diag-dist)/diag), round(W*0.4))</c> px
    /// (fades to 0 as the projected sun leaves the screen). Draws even when the sun
    /// sprite is behind the camera (no <c>sp.z&lt;=0</c> cull — Interlude projects
    /// through the view matrix either way). White, FB_Translucent (ONE/INVSRCCOLOR),
    /// no ZTest, drawn after world+fog; hidden when a line check to the sun is blocked.
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class L2SkySunFlares : MonoBehaviour
    {
        [System.Serializable]
        public struct Flare
        {
            public Texture2D texture;
            public float offset;
            public float scale;
        }

        /// <summary>18_24 SkyZoneInfo0 authored values (UNR ActorPropDump).</summary>
        public static readonly (string tex, float offset, float scale)[] DefaultTiFlares =
        {
            ("Flare02", -0.12f, 0.5f),
            ("Flare02", -0.1f, 0.38f),
            ("Flare02", 0.1f, 0.3f),
            ("Flare02", 0.12f, 0.4f),
            ("Flare01", 0.17f, 1f),
            ("Flare03", 0.2f, 1f),
            ("Flare04", 0.4f, 1f),
            ("Flare06", 0.5f, 2f),
            ("Flare06", 0.6f, 3f),
        };

        public const string FlareShaderName = "L2/SkyLensFlareUnlit";

        public Flare[] flares = System.Array.Empty<Flare>();
        public L2SkyCelestial sun;

        [Tooltip("Interlude line-checks camera->sun; needs world colliders to occlude.")]
        public bool occlusionRaycast = true;

        public static L2SkySunFlares Active { get; private set; }

        static Mesh _quad;
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        readonly Dictionary<Texture2D, Material> _materials = new Dictionary<Texture2D, Material>();

        void OnEnable()
        {
            Active = this;
            L2.Rendering.L2SkyCelestialRegistry.BuildLensFlareDraws = BuildDraws;
            L2.Rendering.L2SkyCelestialRegistry.LensFlareQuad = SharedQuad;
        }

        void OnDisable()
        {
            if (Active == this)
                Active = null;
            if (L2.Rendering.L2SkyCelestialRegistry.BuildLensFlareDraws == (System.Func<Camera, List<Matrix4x4>, List<Material>, int>)BuildDraws)
                L2.Rendering.L2SkyCelestialRegistry.BuildLensFlareDraws = null;
        }

        void OnDestroy()
        {
            foreach (var kv in _materials)
            {
                if (kv.Value == null) continue;
                if (Application.isPlaying)
                    Destroy(kv.Value);
                else
                    DestroyImmediate(kv.Value);
            }

            _materials.Clear();
        }

        /// <summary>Populate <see cref="flares"/> from <see cref="DefaultTiFlares"/> (editor).</summary>
        public void EnsureDefaultFlares()
        {
#if UNITY_EDITOR
            if (flares != null && flares.Length > 0)
                return;
            var list = new List<Flare>(DefaultTiFlares.Length);
            foreach (var (tex, offset, scale) in DefaultTiFlares)
            {
                var t = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(
                    $"Assets/_Project/Art/Textures/l2_skies/{tex}.png");
                if (t == null)
                    continue;
                list.Add(new Flare { texture = t, offset = offset, scale = scale });
            }

            flares = list.ToArray();
#endif
        }

        /// <summary>
        /// Compute this frame's flare quads in pixel space (origin bottom-left, y up).
        /// Matrices are TRS(pixelPos, identity, pixelSize) for a unit quad (±0.5).
        /// </summary>
        public int BuildDraws(Camera cam, List<Matrix4x4> matrices, List<Material> materials)
        {
            matrices.Clear();
            materials.Clear();
            if (cam == null || flares == null || flares.Length == 0 || sun == null)
                return 0;
            // ANSun visibility window (renderer disabled below horizon).
            var sunRenderer = sun.GetComponent<Renderer>();
            if (sunRenderer == null || !sunRenderer.enabled || !sun.gameObject.activeInHierarchy)
                return 0;

            Vector3 sunWorld = sun.transform.position;
            // FUN_10657c00: project sun through the view matrix and draw even when the
            // sprite is behind the camera. Unity WorldToScreenPoint still yields an (x,y)
            // for z<0 (often near screen center when the sun is anti-aligned) — that is
            // what paints the dusk bloom over open water while NSun sits inland.
            // Do not early-out on sp.z <= 0.
            Vector3 sp = cam.WorldToScreenPoint(sunWorld);

            float w = cam.pixelWidth;
            float h = cam.pixelHeight;
            if (w < 1f || h < 1f)
                return 0;

            Vector2 center = new Vector2(w * 0.5f, h * 0.5f);
            Vector2 sunPx = new Vector2(sp.x, sp.y);
            float diag = Mathf.Round(Mathf.Sqrt(center.x * center.x + center.y * center.y));
            float dist = Mathf.Round(Vector2.Distance(sunPx, center));
            float vis = (diag - dist) / Mathf.Max(diag, 1f);
            if (vis <= 0f)
                return 0;

            // Occlusion: Interlude line-checks cam→sun (FUN_10657c00). Keep for both
            // in-front and behind; a hit kills the flare chain.
            if (occlusionRaycast)
            {
                Vector3 dir = sunWorld - cam.transform.position;
                float len = dir.magnitude;
                if (len > 1e-3f
                    && Physics.Raycast(cam.transform.position, dir / len, len,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    return 0;
            }

            float sizeBase = Mathf.Round(w * 0.12f);
            float sizeCap = Mathf.Round(w * 0.4f);

            for (int i = 0; i < flares.Length; i++)
            {
                var f = flares[i];
                if (f.texture == null)
                    continue;

                float size = Mathf.Min(Mathf.Round(f.scale * sizeBase * vis), sizeCap);
                if (size < 1f)
                    continue;

                Vector2 pos = sunPx + 2f * f.offset * (center - sunPx);
                var mat = GetMaterial(f.texture);
                if (mat == null)
                    continue;

                matrices.Add(Matrix4x4.TRS(
                    new Vector3(pos.x, pos.y, 0f), Quaternion.identity,
                    new Vector3(size, size, 1f)));
                materials.Add(mat);
            }

            return matrices.Count;
        }

        Material GetMaterial(Texture2D tex)
        {
            if (_materials.TryGetValue(tex, out var mat) && mat != null)
                return mat;

            Shader shader = Shader.Find(FlareShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[L2SkySunFlares] Missing {FlareShaderName}");
                return null;
            }

            mat = new Material(shader) { name = $"LensFlare_{tex.name}" };
            mat.SetTexture(BaseMapId, tex);
            tex.wrapMode = TextureWrapMode.Clamp;
            _materials[tex] = mat;
            return mat;
        }

        public static Mesh SharedQuad()
        {
            if (_quad != null)
                return _quad;

            _quad = new Mesh
            {
                name = "L2SkyLensFlareQuad",
                vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f),
                    new Vector3(0.5f, 0.5f, 0f),
                },
                uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(0f, 1f),
                    new Vector2(1f, 1f),
                },
                triangles = new[] { 0, 2, 1, 2, 3, 1 },
            };
            _quad.RecalculateBounds();
            return _quad;
        }
    }
}
