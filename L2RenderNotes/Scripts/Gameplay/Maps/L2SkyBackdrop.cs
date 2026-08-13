using System.Collections.Generic;
using L2.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.Gameplay.Maps
{
    /// <summary>
    /// SkyZone backdrop for authored <c>L2_Skies.*</c> <c>sky.glb</c>.
    /// Placement: UT2 <c>FSkySceneNode</c> — <c>ViewOrigin - SkyZone.Location</c>.
    /// Draw: sky layer → depth clear via URP feature + <see cref="L2SkyCelestialRegistry"/>. See docs/FINDINGS.md (sky).
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class L2SkyBackdrop : MonoBehaviour
    {
        public const string SkyShaderName = "L2/SkyBackdropUnlit";

        public static readonly Color SkyBackgroundBlue = new Color(0f, 0.588f, 0.808f, 1f);
        public static readonly Color SkyHorizonWarm = new Color(1f, 0.894f, 0.584f, 1f);
        public static readonly Color CloudTint = new Color(1f, 0.7529412f, 0.5921569f, 1f);
        public static readonly Color DefaultDistanceFogColor = new Color(128f / 255f, 128f / 255f, 128f / 255f, 1f);

        /// <summary>
        /// UT2/Interlude <c>NEAR_CLIPPING_PLANE</c> = 10 UU (<c>Core.cpp</c>).
        /// Engine.dll import <c>?NEAR_CLIPPING_PLANE@@3MA</c>. Unity meters.
        /// Authored cloud sheet sits ~0.13 m above the eye — Unity's 0.3 m default
        /// near-clips the ceiling to a horizon strip.
        /// </summary>
        public const float UeNearClipMeters = 0.10f;

        /// <summary>
        /// Converter <c>DefaultTexelSize</c> used when Texture Diffuse=self cycled
        /// MaterialUSize to 0. Compensates live sky.glb until those tiles are reconverted.
        /// </summary>
        const float ExportDefaultTexelSize = 256f;

        public bool followCamera = true;
        public Vector3 cameraOffset = Vector3.zero;
        public Vector3 skyZoneAnchorUnity;

        [Tooltip("Keep 1 to match FSkySceneNode (ViewOrigin - SkyZone.Location).")]
        public float skyShellScale = 1f;

        public bool followCameraYaw;
        public bool suppressUnitySkybox = true;

        [Tooltip("Color buffer clear. Interlude only uses DistanceFogColor when bClearToFogColor; else SkybackgroundColor.")]
        public Color clearColor = SkyBackgroundBlue;

        static Shader _skyShader;

        readonly System.Collections.Generic.Dictionary<int, (CameraClearFlags flags, Color bg)> _clears =
            new System.Collections.Generic.Dictionary<int, (CameraClearFlags, Color)>();

        Material _savedRenderSkybox;
        bool _fogSaved;
        bool _prevFog;
        FogMode _prevFogMode;
        Color _prevFogColor;
        float _prevFogStart;
        float _prevFogEnd;

        [SerializeField] bool distanceFogApplied;
        [SerializeField] bool distanceFogClearToFog;
        [SerializeField] Color distanceFogColor = DefaultDistanceFogColor;
        [SerializeField] float distanceFogStartUeCm = 3000f;
        [SerializeField] float distanceFogEndUeCm = 15000f;

        [Header("UL2NEnvManager (Env.int / timeenv)")]
        [Tooltip("Converted Assets/_Project/Data/Env/env.json")]
        public TextAsset envJson;
        [Tooltip("Game hour 0–24. Env.int StartTime=12; dusk Interlude shots ~19–22.")]
        [Range(0f, 24f)]
        public float hourOfDay = 12f;
        [Tooltip("EnvType index into timeenv*.int (0 = TimeEnv0 / default).")]
        public int envType;
        [Tooltip("Advance hour while playing (Env.int IsClock). TimeRatio game-seconds per real-second.")]
        public bool advanceClock;

        [Header("Cloud TexPanner (l2_skies TexPanner0)")]
        [Tooltip("WhiteCloud TexPanner0 PanRate (l2_skies.json Export[2]).")]
        public float cloudPanRate = 0.002f;
        [Tooltip("PanDirection yaw=0 → UE Vector (1,0) → +U.")]
        public bool cloudPanEnabled = true;

        L2EnvFile _env;
        Color _skyBoxColor = SkyBackgroundBlue;
        float _lastAppliedHour = float.NaN;
        int _lastAppliedEnvType = int.MinValue;
        float _cloudPanSeconds;
        int _lastSkyTickFrame = -1;
        L2SkyCelestial[] _celestials = System.Array.Empty<L2SkyCelestial>();

        void OnEnable()
        {
            L2SkyCelestialRegistry.BindSkyToCamera = FollowCamera;
            // URP: BindSkyToCamera / beginCameraRendering only. Camera.onPreCull also
            // fired and double-advanced TickEnvClock + TexPanner → sky jitter.
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            NormalizeBackdropLocalPose();
            // Re-apply queues/blend every enable — scene materials go stale across
            // domain reloads and were shipping cloud-after-haze (roof edge).
            ConfigureBackdropRenderers();
            ApplyCameraClear(Camera.main);
            ReapplyStoredDistanceFog();
            PatchSkyDepthState();
            LoadEnv();
            ApplyEnvColors(force: true);
            RefreshCelestialCache();
            RestoreCelestialMaterials();
        }

        void OnDisable()
        {
            L2SkyCelestialRegistry.BindSkyToCamera = null;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RestoreAllCameraClears();
            // ExecuteAlways: keep ZoneInfo DistanceFog in the Lighting settings.
            if (Application.isPlaying)
                RestoreFog();
            if (_savedRenderSkybox != null)
            {
                RenderSettings.skybox = _savedRenderSkybox;
                _savedRenderSkybox = null;
            }
        }

        void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            FollowIfRenderable(cam);
            L2DistanceFogGlobals.PushFromRenderSettings();
        }

        void FollowIfRenderable(Camera cam)
        {
            if (cam == null || !isActiveAndEnabled)
                return;
            if (cam.cameraType is CameraType.Preview or CameraType.Reflection or CameraType.VR)
                return;
            FollowCamera(cam);
        }

        public static Camera ResolvePlayCamera() => Camera.main;

        public void FollowCamera() => FollowCamera(ResolvePlayCamera());

        public void FollowCamera(Camera cam)
        {
            if (cam == null)
                return;

            if (followCamera)
            {
                float s = skyShellScale > 0.01f ? skyShellScale : 1f;
                transform.position = cam.transform.position - skyZoneAnchorUnity * s + cameraOffset;
                transform.localScale = Vector3.one * s;

                if (followCameraYaw)
                {
                    Vector3 euler = cam.transform.eulerAngles;
                    transform.rotation = Quaternion.Euler(0f, euler.y, 0f);
                }
                else
                {
                    transform.rotation = Quaternion.identity;
                }
            }

            // Clock + TexPanner once per frame (PreCull+BeginCamera or Scene+Game
            // used to multi-tick → jitter). Celestials follow each camera.
            int frame = Time.frameCount;
            if (frame != _lastSkyTickFrame)
            {
                _lastSkyTickFrame = frame;
                TickEnvClock();
                ApplyEnvColors(force: false);
                TickCloudPan();
            }

            TickCelestials(cam);
            ApplyCameraClear(cam);
        }

        void ApplyCameraClear(Camera cam)
        {
            if (!suppressUnitySkybox || cam == null)
                return;

            int id = cam.GetInstanceID();
            if (!_clears.ContainsKey(id))
                _clears[id] = (cam.clearFlags, cam.backgroundColor);

            if (_savedRenderSkybox == null && RenderSettings.skybox != null)
                _savedRenderSkybox = RenderSettings.skybox;
            RenderSettings.skybox = null;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = clearColor;
            if (cam.nearClipPlane > UeNearClipMeters)
                cam.nearClipPlane = UeNearClipMeters;
        }

        void RestoreAllCameraClears()
        {
            var cams = Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < cams.Length; i++)
            {
                var cam = cams[i];
                if (cam == null) continue;
                if (!_clears.TryGetValue(cam.GetInstanceID(), out var saved))
                    continue;
                cam.clearFlags = saved.flags;
                cam.backgroundColor = saved.bg;
            }

            _clears.Clear();
        }

        /// <summary>
        /// Apply ZoneInfo DistanceFog (UE cm → meters). Clear color stays Skybg unless
        /// <paramref name="clearToFogColor"/> (Interlude <c>bClearToFogColor</c>).
        /// </summary>
        public void ApplyDistanceFog(
            bool distanceFog,
            bool clearToFogColor,
            Color fogColor,
            float startUeCm,
            float endUeCm)
        {
            distanceFogApplied = distanceFog;
            distanceFogClearToFog = clearToFogColor;
            distanceFogColor = fogColor;
            distanceFogStartUeCm = startUeCm;
            distanceFogEndUeCm = endUeCm;

            if (!distanceFog)
            {
                RestoreFog();
                if (clearToFogColor)
                    clearColor = _skyBoxColor;
                return;
            }

            if (!_fogSaved)
            {
                _fogSaved = true;
                _prevFog = RenderSettings.fog;
                _prevFogMode = RenderSettings.fogMode;
                _prevFogColor = RenderSettings.fogColor;
                _prevFogStart = RenderSettings.fogStartDistance;
                _prevFogEnd = RenderSettings.fogEndDistance;
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = fogColor;
            // UE DistanceFog* are Unreal units (cm); Unity world is meters.
            RenderSettings.fogStartDistance = Mathf.Max(0f, startUeCm * 0.01f);
            RenderSettings.fogEndDistance = Mathf.Max(RenderSettings.fogStartDistance + 0.01f, endUeCm * 0.01f);
            L2DistanceFogGlobals.PushFromRenderSettings();

            clearColor = clearToFogColor ? fogColor : _skyBoxColor;
            ApplyCameraClear(Camera.main);

            // Interlude still draws past DistanceFogEnd (fully fogged). Default Unity 1000
            // clipped nothing here, but Scene view uses 10000 — keep Game at least past fog.
            var main = Camera.main;
            if (main != null && main.farClipPlane < RenderSettings.fogEndDistance + 50f)
                main.farClipPlane = Mathf.Max(main.farClipPlane, RenderSettings.fogEndDistance * 8f);
        }

        void ReapplyStoredDistanceFog()
        {
            if (distanceFogApplied)
            {
                ApplyDistanceFog(
                    true,
                    distanceFogClearToFog,
                    distanceFogColor,
                    distanceFogStartUeCm,
                    distanceFogEndUeCm);
                return;
            }

            var markers = Object.FindObjectsByType<L2ZoneInfoMarker>(FindObjectsSortMode.None);
            L2ZoneInfoMarker view = null;
            for (int i = 0; i < markers.Length; i++)
            {
                var z = markers[i];
                if (z == null || !z.distanceFog)
                    continue;
                if (view == null || z.zoneName == "ZoneInfo0" || z.name.IndexOf("ZoneInfo0", System.StringComparison.Ordinal) >= 0)
                    view = z;
            }

            if (view != null)
            {
                ApplyDistanceFog(
                    view.distanceFog,
                    view.clearToFogColor,
                    view.distanceFogColor,
                    view.distanceFogStart,
                    view.distanceFogEnd);
            }
        }

        /// <summary>Kept for call sites; DistanceFog now lives on <see cref="L2DistanceFogGlobals"/>.</summary>
        static void PushFogGlobals() => L2DistanceFogGlobals.PushFromRenderSettings();

        void RestoreFog()
        {
            if (!_fogSaved)
                return;
            RenderSettings.fog = _prevFog;
            RenderSettings.fogMode = _prevFogMode;
            RenderSettings.fogColor = _prevFogColor;
            RenderSettings.fogStartDistance = _prevFogStart;
            RenderSettings.fogEndDistance = _prevFogEnd;
            _fogSaved = false;
        }

        public void AutoConfigureFollowFromBounds(Renderer rend)
        {
            if (skyZoneAnchorUnity.sqrMagnitude > 1e-6f)
            {
                followCamera = true;
                return;
            }

            if (rend == null)
            {
                followCamera = false;
                return;
            }

            Bounds b = rend.bounds;
            float maxExtent = Mathf.Max(b.extents.x, Mathf.Max(b.extents.y, b.extents.z));
            followCamera = maxExtent < 200f;
            if (!followCamera)
            {
                transform.localPosition = Vector3.zero;
                transform.localScale = Vector3.one;
                transform.localRotation = Quaternion.identity;
            }
        }

        /// <summary>
        /// Remap imported sky materials: ColorModifier tints + Opacity bitmaps.
        /// Puts renderers on <see cref="L2SkyCelestialRegistry.SkyLayerName"/>.
        /// </summary>
        public void ConfigureBackdropRenderers()
        {
            if (_skyShader == null)
                _skyShader = Shader.Find(SkyShaderName);

            DestroyOrphanHelpers();
            DestroySkySplits();
            // Mesh verts are already in SkyZone space. A non-zero FakeBackdrop local
            // pose double-applies skyZoneAnchor and pushes the shell past far clip
            // (~2.6 km on TI) → solid clear-color “sky” only.
            NormalizeBackdropLocalPose();
            int skyLayer = LayerMask.NameToLayer(L2SkyCelestialRegistry.SkyLayerName);
            if (skyLayer < 0)
                Debug.LogWarning($"[L2SkyBackdrop] Missing layer '{L2SkyCelestialRegistry.SkyLayerName}' — sky feature will not draw.");

            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                // NSun/NMoon own their materials (additive DT_Sun). Do not remap.
                if (renderer.GetComponentInParent<L2SkyCelestial>() != null)
                    continue;
                if (renderer.gameObject.name.StartsWith(SkySplitPrefix, System.StringComparison.Ordinal))
                    continue;

                if (skyLayer >= 0)
                    renderer.gameObject.layer = skyLayer;

                renderer.allowOcclusionWhenDynamic = false;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;

                var mats = renderer.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;

                var instanced = new Material[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                {
                    var src = mats[i];
                    if (src == null)
                    {
                        instanced[i] = null;
                        continue;
                    }

                    string n = src.name ?? string.Empty;
                    bool isHaze = n.IndexOf("Haze", System.StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("WhiteRing", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isStar = n.IndexOf("StarField", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isCloud = !isStar
                        && n.IndexOf("cloud", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isSkyBg = n.IndexOf("Skybackground", System.StringComparison.OrdinalIgnoreCase) >= 0
                        || n.IndexOf("WhiteChip", System.StringComparison.OrdinalIgnoreCase) >= 0;

                    Material mat;
                    if (_skyShader != null)
                    {
                        string matName = StripSkySuffix(n) + "_sky";
                        mat = new Material(_skyShader) { name = matName };

                        if (isSkyBg)
                        {
                            mat.SetTexture("_BaseMap", null);
                            mat.SetColor("_BaseColor", SkyBackgroundBlue);
                            mat.SetFloat("_Opaque", 1f);
                            mat.SetFloat("_FlipV", 0f);
                            mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                            mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
                            // WhiteChip.ZWrite=true (l2_skies.json).
                            mat.SetFloat("_ZWrite", 1f);
                            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                            if (mat.HasProperty("_ZBias"))
                                mat.SetFloat("_ZBias", 0f);
                            mat.renderQueue = (int)RenderQueue.Geometry - 10;
                        }
                        else if (isHaze)
                        {
                            Texture baseMap = ResolveOpacityMap(src, "WhiteRing");
                            if (baseMap != null)
                            {
                                EnsureRepeatWrap(baseMap);
                                mat.SetTexture("_BaseMap", baseMap);
                            }

                            mat.SetColor("_BaseColor", SkyHorizonWarm);
                            mat.SetFloat("_Opaque", 0f);
                            // glTFast already flips glTF V (top-left) → Unity V; do not FlipV again
                            // (double-flip made Haze disks opaque yellow — FINDINGS.md sky).
                            mat.SetFloat("_FlipV", 0f);
                            // UTX WhiteRing has no U/VClampMode props → UE2 default TC_Wrap
                            // (DumpClamp: UClamp/VClamp are sizes 512/128). D3D wraps; the old
                            // cream slab was LOD0/bilinear + the 256 V-divisor, not Repeat.
                            mat.SetFloat("_ClampV", 0f);
                            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                            mat.SetFloat("_ZWrite", 0f);
                            // FUN_1000ae10 ZTest on. Offset pulls the ring in front of Skybg
                            // WhiteChip ZWrite without Always (Always = yellow floor disks in sky).
                            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                            if (mat.HasProperty("_ZBias"))
                                mat.SetFloat("_ZBias", -1f);
                            // Interlude D3DDrv: hardware mips + DefaultTexMipBias −0.5.
                            // ForceLod0 carved a hard opaque lip and hid rim wisps into a
                            // flat peach shelf (Interlude beach A/B at hour 22). Soft mips
                            // match WhiteRing V-wrap wash so clouds can merge into haze.
                            if (mat.HasProperty("_ForceLod0"))
                                mat.SetFloat("_ForceLod0", 0f);
                            if (mat.HasProperty("_MipBias"))
                                mat.SetFloat("_MipBias", -0.5f); // D3DDrv DefaultTexMipBias
                            // Coplanar with Cloud_Final (~5 m). Interlude live shots show
                            // cloud wisps ON the horizon haze band (clouds emerge from haze).
                            mat.renderQueue = (int)RenderQueue.Transparent + 10;
                        }
                        else if (isCloud)
                        {
                            Texture baseMap = ResolveOpacityMap(src, "WhiteCloud");
                            if (baseMap != null)
                            {
                                EnsureRepeatWrap(baseMap);
                                mat.SetTexture("_BaseMap", baseMap);
                            }

                            mat.SetColor("_BaseColor", CloudTint);
                            mat.SetFloat("_Opaque", 0f);
                            mat.SetFloat("_FlipV", 0f);
                            mat.SetFloat("_ClampV", 0f);
                            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                            mat.SetFloat("_ZWrite", 0f);
                            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                            if (mat.HasProperty("_ZBias"))
                                mat.SetFloat("_ZBias", -1f);
                            if (mat.HasProperty("_ForceLod0"))
                                mat.SetFloat("_ForceLod0", 0f);
                            if (mat.HasProperty("_MipBias"))
                                mat.SetFloat("_MipBias", -0.5f); // D3DDrv DefaultTexMipBias
                            // After haze so rim wisps composite over the pale band (see haze).
                            mat.renderQueue = (int)RenderQueue.Transparent + 20;
                            ApplyDefaultTexelUvCompensation(mat, renderer, i);
                        }
                        else if (isStar)
                        {
                            Texture baseMap = src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null;
                            if (baseMap == null)
                                baseMap = ResolveOpacityMap(src, StarFieldLeaf(n));
                            if (baseMap != null)
                            {
                                EnsureRepeatWrap(baseMap);
                                mat.SetTexture("_BaseMap", baseMap);
                            }

                            mat.SetColor("_BaseColor", Color.white);
                            mat.SetFloat("_Opaque", 0f);
                            mat.SetFloat("_FlipV", 0f);
                            mat.SetFloat("_ClampV", 0f);
                            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                            mat.SetFloat("_ZWrite", 0f);
                            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                            if (mat.HasProperty("_ZBias"))
                                mat.SetFloat("_ZBias", -1f);
                            mat.renderQueue = (int)RenderQueue.Transparent + 20;
                        }
                        else
                        {
                            Texture baseMap = src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null;
                            Color baseColor = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white;
                            if (baseMap != null)
                                mat.SetTexture("_BaseMap", baseMap);
                            mat.SetColor("_BaseColor", baseColor);
                            mat.SetFloat("_Opaque", 0f);
                            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                            mat.SetFloat("_ZWrite", 0f);
                            mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                            if (mat.HasProperty("_ZBias"))
                                mat.SetFloat("_ZBias", -1f);
                            mat.renderQueue = (int)RenderQueue.Transparent + 5;
                        }
                    }
                    else
                    {
                        mat = new Material(src) { name = StripSkySuffix(n) + "_sky" };
                        mat.renderQueue = (int)RenderQueue.Transparent;
                    }

                    instanced[i] = mat;
                }

                renderer.sharedMaterials = instanced;

                // One MeshRenderer + mixed queues: URP draws submeshes in index order,
                // ignoring renderQueue. Split so haze (3010) then cloud (3020) can
                // composite wisps over the pale band. UE2 BSP is back-to-front.
                SplitSkySubmeshes(renderer, instanced, skyLayer);
            }

            ApplyEnvColors(force: true);
            RefreshCelestialCache();
            // Configure remaps FakeBackdrop only; re-apply DT_Sun additive after.
            RestoreCelestialMaterials();
            // New materials start at UV0; re-apply TexPanner (may be same frame as Follow).
            TickCloudPan();
            ApplyCameraClear(Camera.main);
        }

        void RestoreCelestialMaterials()
        {
            RefreshCelestialCache();
            for (int i = 0; i < _celestials.Length; i++)
            {
                var c = _celestials[i];
                if (c == null) continue;
#if UNITY_EDITOR
                // NSun0.Skins = FlareSet.Sun01, NMoon0.Skins = L2_Skies.moon.moon (UNR dump).
                string texPath = c.kind == L2SkyCelestial.Kind.Sun
                    ? "Assets/_Project/Art/Textures/l2_skies/Sun01.png"
                    : "Assets/_Project/Art/Textures/l2_skies/moon.png";
                var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
                c.EnsureMesh(tex, additive: true);
#else
                c.EnsureMesh(null, additive: true);
#endif
            }
        }

        /// <summary>
        /// Keep FakeBackdrop at local identity. Mesh verts are already in SkyZone space;
        /// <see cref="FollowCamera"/> subtracts <see cref="skyZoneAnchorUnity"/>.
        /// </summary>
        public void NormalizeBackdropLocalPose()
        {
            for (int i = 0; i < transform.childCount; i++)
            {
                var child = transform.GetChild(i);
                if (child == null || child.GetComponent<L2SkyCelestial>() != null)
                    continue;
                child.localPosition = Vector3.zero;
                child.localRotation = Quaternion.identity;
                child.localScale = Vector3.one;
            }
        }

        void OnValidate()
        {
            if (!isActiveAndEnabled)
                return;
            // Inspector hour/envType scrub — Edit mode.
            if (_env != null || envJson != null)
                ApplyEnvColors(force: true);
            ApplyCameraClear(Camera.main);
        }

        /// <summary>Cache <see cref="L2SkyCelestial"/> children after place / rebuild.</summary>
        public void RefreshCelestialCache()
        {
            _celestials = GetComponentsInChildren<L2SkyCelestial>(true);
            L2SkyCelestial sunCelestial = null;
            for (int i = 0; i < _celestials.Length; i++)
            {
                if (_celestials[i] == null)
                    continue;
                _celestials[i].sky = this;
                if (_celestials[i].kind == L2SkyCelestial.Kind.Sun)
                    sunCelestial = _celestials[i];
            }

            // SkyZoneInfo LensFlare chain follows the sun (FUN_10657c00).
            if (sunCelestial != null)
            {
                var flares = GetComponent<L2SkySunFlares>();
                if (flares == null)
                    flares = gameObject.AddComponent<L2SkySunFlares>();
                flares.sun = sunCelestial;
                flares.EnsureDefaultFlares();
            }
        }

        /// <summary>
        /// Interlude <c>FUN_1000ae10</c> ZTest on (LEqual). Live materials may still have
        /// Always from the prior workaround — patch without reallocating.
        /// </summary>
        void PatchSkyDepthState()
        {
            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (renderer.GetComponentInParent<L2SkyCelestial>() != null)
                    continue;
                var mats = renderer.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (mat == null || mat.shader == null) continue;
                    if (mat.shader.name != SkyShaderName) continue;
                    bool opaque = mat.HasProperty("_Opaque") && mat.GetFloat("_Opaque") > 0.5f;
                    if (mat.HasProperty("_ZTest"))
                        mat.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                    if (mat.HasProperty("_ZBias"))
                        mat.SetFloat("_ZBias", opaque ? 0f : -1f);

                    string mn = mat.name ?? string.Empty;
                    bool isHaze = mn.IndexOf("Haze", System.StringComparison.OrdinalIgnoreCase) >= 0
                        || mn.IndexOf("WhiteRing", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isCloud = mn.IndexOf("cloud", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isHaze && mat.HasProperty("_ClampV"))
                        mat.SetFloat("_ClampV", 0f);
                    if (isHaze && mat.HasProperty("_ForceLod0"))
                        mat.SetFloat("_ForceLod0", 0f);
                    if (isHaze && mat.HasProperty("_MipBias"))
                        mat.SetFloat("_MipBias", -0.5f);
                    if (isHaze && mat.HasProperty("_BaseMap"))
                        EnsureRepeatWrap(mat.GetTexture("_BaseMap"));
                    if (isCloud && mat.HasProperty("_ForceLod0"))
                        mat.SetFloat("_ForceLod0", 0f);
                    if (isCloud)
                        ApplyDefaultTexelUvCompensation(mat, renderer, i);
                }
            }
        }

        static Texture ResolveOpacityMap(Material src, string fallbackLeaf)
        {
            Texture fromSrc = src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null;
            if (fromSrc != null)
            {
                // Prefer *_opac when glTFast bound the diffuse leaf.
                string tn = fromSrc.name ?? string.Empty;
                if (tn.IndexOf("_opac", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return fromSrc;
            }

#if UNITY_EDITOR
            string opacPath = $"Assets/_Project/Art/Textures/l2_skies/{fallbackLeaf}_opac.png";
            var opac = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(opacPath);
            if (opac != null)
                return opac;
            string plainPath = $"Assets/_Project/Art/Textures/l2_skies/{fallbackLeaf}.png";
            var plain = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(plainPath);
            if (plain != null)
                return plain;
#endif
            return fromSrc;
        }

        static void EnsureRepeatWrap(Texture tex)
        {
            if (tex == null) return;
            tex.wrapModeU = TextureWrapMode.Repeat;
            tex.wrapModeV = TextureWrapMode.Repeat;
            tex.wrapMode = TextureWrapMode.Repeat;
            // Interlude ini (system/Option.ini + DevMode.ini [D3DDrv]):
            // UseTrilinear=True, LevelOfAnisotropy=1, DefaultTexMipBias=-0.5.
            // No aniso is what melts the grazing cloud sheet into the horizon haze —
            // aniso 8–16 kept it sharp to the rim and read as a hard "roof" edge.
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 1;
            tex.mipMapBias = -0.5f;
        }

        /// <summary>
        /// sky.glb UVs were divided by 256 when <c>UBitmapMaterial::MaterialUSize</c>
        /// (the PNG) was never reached — Texture Diffuse=self cycled to 0.
        /// WhiteCloud is 1024 → 4× tiling. Scale ST when the submesh UV span is still
        /// in the 256-divisor range (max ≥ 16). Reconverted glbs (span ~7) skip this.
        /// </summary>
        static void ApplyDefaultTexelUvCompensation(Material mat, Renderer renderer, int submesh)
        {
            if (mat == null || renderer == null || !mat.HasProperty("_BaseMap"))
                return;
            Texture tex = mat.GetTexture("_BaseMap");
            if (tex == null || tex.width <= 0 || tex.height <= 0)
                return;

            var mf = renderer.GetComponent<MeshFilter>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || mesh.uv == null || mesh.uv.Length == 0)
                return;

            float maxAbs = 0f;
            int[] tris = submesh >= 0 && submesh < mesh.subMeshCount
                ? mesh.GetTriangles(submesh)
                : mesh.triangles;
            Vector2[] uvs = mesh.uv;
            for (int t = 0; t < tris.Length; t++)
            {
                int vi = tris[t];
                if ((uint)vi >= (uint)uvs.Length)
                    continue;
                Vector2 uv = uvs[vi];
                maxAbs = Mathf.Max(maxAbs, Mathf.Abs(uv.x), Mathf.Abs(uv.y));
            }

            if (maxAbs < 16f)
            {
                mat.SetTextureScale("_BaseMap", Vector2.one);
                return;
            }

            mat.SetTextureScale("_BaseMap", new Vector2(
                ExportDefaultTexelSize / tex.width,
                ExportDefaultTexelSize / tex.height));
        }

        const string SkySplitPrefix = "_L2SkySplit_";

        void DestroySkySplits()
        {
            var doomed = new List<GameObject>();
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t != null && t.name.StartsWith(SkySplitPrefix, System.StringComparison.Ordinal))
                    doomed.Add(t.gameObject);
            }

            for (int i = 0; i < doomed.Count; i++)
            {
                if (doomed[i] != null)
                    DestroyImmediate(doomed[i]);
            }

            foreach (var mr in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || mr.GetComponentInParent<L2SkyCelestial>() != null)
                    continue;
                if (!mr.enabled && mr.GetComponent<MeshFilter>()?.sharedMesh != null
                    && mr.GetComponent<MeshFilter>().sharedMesh.subMeshCount > 1)
                    mr.enabled = true;
            }
        }

        static void SplitSkySubmeshes(Renderer renderer, Material[] mats, int skyLayer)
        {
            if (renderer == null || mats == null || mats.Length < 2)
                return;
            var mf = renderer.GetComponent<MeshFilter>();
            Mesh src = mf != null ? mf.sharedMesh : null;
            if (src == null || src.subMeshCount < 2)
                return;

            Transform parent = renderer.transform;
            for (int i = 0; i < src.subMeshCount && i < mats.Length; i++)
            {
                if (mats[i] == null)
                    continue;
                Mesh piece = ExtractSubMesh(src, i);
                if (piece == null || piece.vertexCount == 0)
                    continue;

                var go = new GameObject(SkySplitPrefix + i + "_" + mats[i].name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                if (skyLayer >= 0)
                    go.layer = skyLayer;

                var nMf = go.AddComponent<MeshFilter>();
                nMf.sharedMesh = piece;
                var nMr = go.AddComponent<MeshRenderer>();
                nMr.sharedMaterial = mats[i];
                nMr.allowOcclusionWhenDynamic = false;
                nMr.shadowCastingMode = ShadowCastingMode.Off;
                nMr.receiveShadows = false;
            }

            renderer.enabled = false;
        }

        static Mesh ExtractSubMesh(Mesh source, int subMeshIndex)
        {
            var dst = new Mesh
            {
                name = source.name + "_sub" + subMeshIndex,
                indexFormat = IndexFormat.UInt32,
            };
            int[] indices = source.GetIndices(subMeshIndex);
            Vector3[] srcV = source.vertices;
            Vector3[] srcN = source.normals;
            Vector2[] srcUv = source.uv;
            var remap = new Dictionary<int, int>(indices.Length / 2);
            var verts = new List<Vector3>(indices.Length);
            var norms = new List<Vector3>(indices.Length);
            var uvs = new List<Vector2>(indices.Length);
            var newIdx = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                int old = indices[i];
                if (!remap.TryGetValue(old, out int ni))
                {
                    ni = verts.Count;
                    remap[old] = ni;
                    verts.Add(srcV[old]);
                    norms.Add(srcN != null && old < srcN.Length ? srcN[old] : Vector3.up);
                    uvs.Add(srcUv != null && old < srcUv.Length ? srcUv[old] : Vector2.zero);
                }

                newIdx[i] = ni;
            }

            dst.SetVertices(verts);
            dst.SetNormals(norms);
            dst.SetUVs(0, uvs);
            dst.SetTriangles(newIdx, 0, true);
            dst.RecalculateBounds();
            return dst;
        }

        static void DestroyOrphanHelpers()
        {
            DestroyNamed("L2SkyGradientDome");
            DestroyNamed("L2SkyHorizonFill");
        }

        static void DestroyNamed(string name)
        {
            var go = GameObject.Find(name);
            if (go != null)
                Object.DestroyImmediate(go);
        }

        static string StripSkySuffix(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "sky";
            const string suffix = "_sky";
            while (name.EndsWith(suffix, System.StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - suffix.Length);
            return name;
        }

        /// <summary>No-op kept for MapSceneBuilder call sites.</summary>
        public void RebuildGradientDome() => DestroyOrphanHelpers();

        public void LoadEnv()
        {
#if UNITY_EDITOR
            if (envJson == null)
                envJson = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>(L2EnvFile.DefaultAssetPath);
#endif
            if (envJson == null || string.IsNullOrEmpty(envJson.text))
            {
                _env = null;
                return;
            }

            _env = JsonUtility.FromJson<L2EnvFile>(envJson.text);
            if (_env?.setup == null)
                return;

            advanceClock = _env.setup.isClock;
            if (_env.setup.timeRatio <= 0f)
                _env.setup.timeRatio = 1f;
        }

        void TickEnvClock()
        {
            if (!advanceClock || !Application.isPlaying || _env?.setup == null)
                return;
            float ratio = _env.setup.timeRatio > 0f ? _env.setup.timeRatio : 1f;
            hourOfDay = Repeat24(hourOfDay + Time.deltaTime * ratio / 3600f);
        }

        public void ApplyEnvColors(bool force)
        {
            if (_env == null)
                LoadEnv();
            if (_env == null)
                return;

            float hour = Repeat24(hourOfDay);
            if (!force
                && Mathf.Abs(hour - _lastAppliedHour) < 1f / 3600f
                && envType == _lastAppliedEnvType)
                return;

            var te = _env.FindTimeEnv(envType);
            if (te == null)
                return;

            _skyBoxColor = L2EnvFile.SampleColor(te.skyBoxColor, hour);
            Color haze = L2EnvFile.SampleColor(te.hazeRingColor, hour);
            Color cloud0 = L2EnvFile.SampleColor(te.cloudColor1, hour);
            Color cloud1 = L2EnvFile.SampleColor(te.cloudColor2, hour);
            Color cloud2 = L2EnvFile.SampleColor(te.cloudColor3, hour);

            if (!distanceFogClearToFog)
                clearColor = _skyBoxColor;

            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                var mats = renderer.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (mat == null || !mat.HasProperty("_BaseColor"))
                        continue;
                    string n = mat.name ?? string.Empty;
                    if (n.StartsWith("NSun", System.StringComparison.OrdinalIgnoreCase)
                        || n.StartsWith("NMoon", System.StringComparison.OrdinalIgnoreCase))
                        continue;
                    int layer = CloudLayerIndex(n);
                    if (IsSkyBgName(n))
                        mat.SetColor("_BaseColor", _skyBoxColor);
                    else if (IsHazeName(n))
                        mat.SetColor("_BaseColor", haze);
                    else if (layer == 1)
                        mat.SetColor("_BaseColor", cloud1);
                    else if (layer == 2)
                        mat.SetColor("_BaseColor", cloud2);
                    else if (layer == 0 || IsCloudName(n))
                        mat.SetColor("_BaseColor", cloud0);
                }
            }

            _lastAppliedHour = hour;
            _lastAppliedEnvType = envType;
            ApplyCameraClear(Camera.main);
        }

        void TickCloudPan()
        {
            if (!cloudPanEnabled || cloudPanRate == 0f)
                return;

            // UT2 TexPanner GetMatrix: offset = TimeSeconds * PanRate * PanDirection
            // (yaw=0 → +U). Play uses Time.time (Level TimeSeconds). Edit Game view
            // used to freeze at UV 0 — this yaw then sampled empty WhiteCloud from
            // the rim to ~8° elev (no wisps on haze). Interlude is always running.
            float t = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            _cloudPanSeconds = t;
            float u = Mathf.Repeat(t * cloudPanRate, 8f);
            Vector2 offset = new Vector2(u, 0f);

            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                var mats = renderer.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (mat == null || !mat.HasProperty("_BaseMap"))
                        continue;
                    if (!IsCloudName(mat.name ?? string.Empty))
                        continue;
                    // Preserve MaterialUSize compensation scale; only shift offset.
                    Vector2 scale = mat.GetTextureScale("_BaseMap");
                    mat.SetTextureOffset("_BaseMap", offset);
                    mat.SetTextureScale("_BaseMap", scale);
                }
            }
        }

        void TickCelestials(Camera cam)
        {
            if (_celestials == null || _celestials.Length == 0)
                RefreshCelestialCache();
            if (_celestials == null || _celestials.Length == 0)
                return;

            if (_env == null)
                LoadEnv();
            var te = _env?.FindTimeEnv(envType);
            float hour = Repeat24(hourOfDay);
            Color sunTint = te != null ? L2EnvFile.SampleColor(te.sunColor, hour) : Color.white;
            float sunScale = te != null ? L2EnvFile.SampleScale(te.sunScale, hour) : 1f;
            float slope = _env?.setup != null ? _env.setup.slopeSunAngle : 30f;

            for (int i = 0; i < _celestials.Length; i++)
            {
                var c = _celestials[i];
                if (c == null) continue;
                if (c.kind == L2SkyCelestial.Kind.Sun)
                    c.TickCelestial(cam, hour, sunTint, sunScale, slope);
                else
                    // Moon is static + white (FUN_10656160); env Moon ramps are lighting-only.
                    c.TickCelestial(cam, hour, Color.white, 1f, slope);
            }
        }

        static bool IsSkyBgName(string n) =>
            n.IndexOf("Skybackground", System.StringComparison.OrdinalIgnoreCase) >= 0
            || n.IndexOf("WhiteChip", System.StringComparison.OrdinalIgnoreCase) >= 0;

        static bool IsHazeName(string n) =>
            n.IndexOf("Haze", System.StringComparison.OrdinalIgnoreCase) >= 0
            || n.IndexOf("WhiteRing", System.StringComparison.OrdinalIgnoreCase) >= 0;

        static bool IsCloudName(string n) =>
            n.IndexOf("cloud", System.StringComparison.OrdinalIgnoreCase) >= 0
            && n.IndexOf("StarField", System.StringComparison.OrdinalIgnoreCase) < 0;

        static int CloudLayerIndex(string n)
        {
            if (n.IndexOf("StarField02", System.StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("StarField_Final02", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return 2;
            if (n.IndexOf("StarField01", System.StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("StarField_Final01", System.StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("StarField", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return 1;
            if (IsCloudName(n))
                return 0;
            return -1;
        }

        static string StarFieldLeaf(string n)
        {
            if (n.IndexOf("02", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return "StarField02";
            return "StarField01";
        }

        static float Repeat24(float hour)
        {
            hour %= 24f;
            if (hour < 0f)
                hour += 24f;
            return hour;
        }
    }
}
