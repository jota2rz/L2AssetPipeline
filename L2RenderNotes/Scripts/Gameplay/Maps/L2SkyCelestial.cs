using L2.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.Gameplay.Maps
{
    /// <summary>
    /// Interlude <c>NSun</c> / <c>NMoon</c> (<c>DrawType=DT_Sun</c>), Ghidra-verified:
    /// <list type="bullet">
    /// <item>Quad span: renderers <c>FUN_10656c50</c> (sun) / <c>FUN_10656160</c> (moon)
    /// use <c>Actor.Texture</c> MaterialUSize — the default <c>Engine.S_Actor</c> 32×32
    /// sprite — × DrawScale / 2. Skins[0] only feeds the FinalBlend material.</item>
    /// <item>Sun (<c>ANSun::Tick</c> @ 105d7580): Location = SkyZoneInfo.Location +
    /// dir(lat,lng) × Radius (authored 350 UU on TI); DrawScale = SunScale × env
    /// SunScale ramp × 8 (<c>DAT_10891830</c>); tint = env Sun color ramp; hidden
    /// when hour ∈ (1, 5) (<c>DAT_10891850</c>).</item>
    /// <item>Moon: no Tick — static at its authored Location (TI: 65.7 UU from the
    /// sky anchor → ≈27° disc), DrawScale = 1, drawn white (HSV tint is
    /// editor-only), visible hour ≤ 7 or ≥ 23 (<c>DAT_10891840/108d96f0</c>),
    /// alpha ramps during the env transition window.</item>
    /// <item>Blend: UFinalBlend FB_Brighten → D3D SRCALPHA/ONE, ZWrite off.</item>
    /// </list>
    /// Drawn via <see cref="L2SkyCelestialRegistry"/> + sky feature celestial pass (before depth clear).
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class L2SkyCelestial : MonoBehaviour
    {
        public enum Kind
        {
            Sun,
            Moon
        }

        /// <summary>NSun.uc / NMoon.uc default <c>Radius</c> (UE units).</summary>
        public const float DefaultRadiusUeCm = 32768f;

        /// <summary>TI authored NSun0.Radius / NMoon0.Radius (18_24.unr ActorPropDump).</summary>
        public const float TiSunRadiusUeCm = 350f;
        public const float TiMoonRadiusUeCm = 245f;

        /// <summary>ANSun::Tick multiplies DrawScale by this (<c>DAT_10891830</c> = 8.0).</summary>
        public const float DrawScaleEnvMul = 8f;

        /// <summary>
        /// DT_Sun quad span source: <c>Actor.Texture</c> = default <c>Engine.S_Actor</c>
        /// editor sprite (32×32) — not Skins[0]. Renderers: half-axis = USize × DrawScale / 2.
        /// </summary>
        public const float SpriteUSizeUu = 32f;

        public Kind kind = Kind.Sun;

        [Tooltip("UE units (= cm). Sun orbit radius around the sky anchor (TI: 350).")]
        public float radiusUeCm = DefaultRadiusUeCm;

        [Tooltip("Actor Display SunScale / MoonScale (authored 1).")]
        public float actorScale = 1f;

        [Tooltip("Moon only: authored Location − SkyZoneInfo.Location, Unity meters. The NMoon never ticks; it stays at this offset from the sky eye.")]
        public Vector3 staticOffsetUnity;

        [Tooltip("Legacy field (unused for sizing since the S_Actor fix); kept for scene serialization.")]
        public float textureUSize = SpriteUSizeUu;

        public L2SkyBackdrop sky;

        MeshRenderer _renderer;
        Material _mat;
        static Mesh _quad;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        public const string CelestialShaderName = "L2/SkyCelestialUnlit";

        public void EnsureMesh(Texture2D tex, bool additive)
        {
            var mf = gameObject.GetComponent<MeshFilter>();
            if (mf == null)
                mf = gameObject.AddComponent<MeshFilter>();
            mf.sharedMesh = SharedQuad();

            _renderer = gameObject.GetComponent<MeshRenderer>();
            if (_renderer == null)
                _renderer = gameObject.AddComponent<MeshRenderer>();

            int skyLayer = LayerMask.NameToLayer(L2SkyCelestialRegistry.SkyLayerName);
            if (skyLayer >= 0)
                gameObject.layer = skyLayer;

            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.allowOcclusionWhenDynamic = false;
            // Drawn only via L2SkyBackdropFeature celestial DrawMesh (before depth clear).
            // Skip RendererList so default URP / sky transparent cannot re-blend the quad.
            _renderer.forceRenderingOff = true;

            Shader shader = Shader.Find(CelestialShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[L2SkyCelestial] Missing {CelestialShaderName}");
                return;
            }

            if (_mat == null || _mat.shader != shader)
                _mat = new Material(shader) { name = kind == Kind.Sun ? "NSun_sky" : "NMoon_sky" };

            if (tex != null)
            {
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                _mat.SetTexture(BaseMapId, tex);
            }

            _mat.renderQueue = (int)RenderQueue.Transparent + 30;
            _mat.SetColor(BaseColorId, Color.white);
            _renderer.sharedMaterial = _mat;
            L2SkyCelestialRegistry.Register(_renderer);
        }

        public void TickCelestial(Camera cam, float hour, Color tint, float envScale, float slopeSunAngleDeg = 30f)
        {
            if (cam == null)
                return;
            if (_renderer == null)
                _renderer = GetComponent<MeshRenderer>();

            hour = Repeat24(hour);
            if (kind == Kind.Sun)
                TickSun(cam, hour, tint, envScale, slopeSunAngleDeg);
            else
                TickMoon(cam, hour);
        }

        void TickSun(Camera cam, float hour, Color tint, float envScale, float slopeSunAngleDeg)
        {
            // FUN_10656c50 gate: skip render when 1.0 < hour < 5.0 (DAT_10891850).
            bool visible = !(hour > 1f && hour < 5f);
            if (_renderer != null)
                _renderer.enabled = visible;
            if (!visible)
                return;

            // ANSun::Tick: dir = (sin(lat)cos(lng), sin(lat)sin(lng), cos(lat)),
            // rotated by SlopeSunAngle around UE X, × Radius, + SkyZoneInfo.Location.
            float lat = GetSunLatitude(hour);
            float lng = 0f;
            Vector3 ueDir = new Vector3(
                Mathf.Sin(lat) * Mathf.Cos(lng),
                Mathf.Sin(lat) * Mathf.Sin(lng),
                Mathf.Cos(lat));
            if (Mathf.Abs(slopeSunAngleDeg) > 1e-4f)
                ueDir = Quaternion.AngleAxis(slopeSunAngleDeg, Vector3.right) * ueDir;

            // Unity: (-UE.X, UE.Z, UE.Y). Sky anchor ≡ camera position after FollowCamera.
            Vector3 unityDir = new Vector3(-ueDir.x, ueDir.z, ueDir.y);
            if (unityDir.sqrMagnitude > 1e-8f)
                unityDir.Normalize();

            float radiusM = Mathf.Max(0.1f, radiusUeCm * 0.01f);
            PlaceBillboard(cam, cam.transform.position + unityDir * radiusM);

            // DrawScale = SunScale × env SunScale ramp × 8; span = S_Actor 32 × DrawScale.
            float drawScale = Mathf.Max(0f, actorScale) * Mathf.Max(0f, envScale) * DrawScaleEnvMul;
            float sizeM = Mathf.Max(0.01f, SpriteUSizeUu * drawScale * 0.01f);
            transform.localScale = new Vector3(sizeM, sizeM, sizeM);

            // Env Sun color ramp (bytes/255), alpha 1 — fades to black additive at night.
            if (_mat != null && _mat.HasProperty(BaseColorId))
                _mat.SetColor(BaseColorId, new Color(tint.r, tint.g, tint.b, 1f));
        }

        void TickMoon(Camera cam, float hour)
        {
            // FUN_10656160 gate: draw only when hour ≤ 7 or ≥ 23 (DAT_10891840/108d96f0).
            bool visible = hour <= 7f || hour >= 23f;
            if (_renderer != null)
                _renderer.enabled = visible;
            if (!visible)
                return;

            // Static authored offset from the sky eye (no ANMoon::Tick).
            Vector3 offset = staticOffsetUnity;
            if (offset.sqrMagnitude < 1e-6f)
            {
                // Scene not rebuilt with the authored offset yet — park the moon on the
                // legacy night arc at its authored radius so it stays visible.
                float lat = GetMoonLatitude(hour);
                Vector3 ueDir = new Vector3(Mathf.Sin(lat), 0f, Mathf.Cos(lat));
                offset = new Vector3(-ueDir.x, ueDir.z, ueDir.y).normalized
                    * Mathf.Max(0.1f, radiusUeCm * 0.01f);
            }

            PlaceBillboard(cam, cam.transform.position + offset);

            // DrawScale stays 1 (no tick, env MoonScale is lighting-only): 32 UU quad.
            float sizeM = Mathf.Max(0.01f, SpriteUSizeUu * Mathf.Max(0f, actorScale) * 0.01f);
            transform.localScale = new Vector3(sizeM, sizeM, sizeM);

            // White sprite (HSV tint is editor-only); alpha ramps over the env
            // transition window at the edges of the 23→7 visibility span.
            float alpha = 1f;
            if (hour >= 23f)
                alpha = Mathf.Clamp01(hour - 23f);
            else if (hour >= 6f)
                alpha = Mathf.Clamp01(7f - hour);
            if (_mat != null && _mat.HasProperty(BaseColorId))
                _mat.SetColor(BaseColorId, new Color(1f, 1f, 1f, alpha));
        }

        void PlaceBillboard(Camera cam, Vector3 worldPos)
        {
            transform.position = worldPos;
            Vector3 toCam = cam.transform.position - worldPos;
            if (toCam.sqrMagnitude > 1e-8f)
                transform.rotation = Quaternion.LookRotation(toCam.normalized, cam.transform.up);
            else
                transform.rotation = cam.transform.rotation;
        }

        /// <summary>
        /// <c>UL2NEnvManager::GetSunModifierInfo</c> @ <c>10514420</c>:
        /// hour∈[0,24) → lat = (hour−6)·(π/18) − π/2; else −π.
        /// </summary>
        public static float GetSunLatitude(float hour)
        {
            hour = Repeat24(hour);
            if (hour >= 0f && hour < 24f)
                return (hour - 6f) * (Mathf.PI / 18f) - (Mathf.PI * 0.5f);
            return -Mathf.PI;
        }

        /// <summary>
        /// <c>GetMoonModifierInfo</c> @ <c>105144e0</c> (lighting only — the sprite
        /// itself never moves): hour∈[7,23] → lat = −π; else hour·(π/6) − π/2.
        /// </summary>
        public static float GetMoonLatitude(float hour)
        {
            hour = Repeat24(hour);
            if (hour >= 7f && hour <= 23f)
                return -Mathf.PI;
            return hour * (Mathf.PI / 6f) - (Mathf.PI * 0.5f);
        }

        static float Repeat24(float hour)
        {
            hour %= 24f;
            if (hour < 0f)
                hour += 24f;
            return hour;
        }

        static Mesh SharedQuad()
        {
            if (_quad != null)
                return _quad;

            _quad = new Mesh
            {
                name = "L2SkyCelestialQuad",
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

        void OnEnable()
        {
            if (_renderer != null)
                L2SkyCelestialRegistry.Register(_renderer);
        }

        void OnDisable()
        {
            if (_renderer != null)
                L2SkyCelestialRegistry.Unregister(_renderer);
        }

        void OnDestroy()
        {
            if (_renderer != null)
                L2SkyCelestialRegistry.Unregister(_renderer);
            if (_mat != null)
            {
                if (Application.isPlaying)
                    Destroy(_mat);
                else
                    DestroyImmediate(_mat);
                _mat = null;
            }
        }
    }
}
