using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using static UnityEngine.Rendering.RenderGraphModule.Util.RenderGraphUtils;

namespace L2.Rendering
{
    /// <summary>
    /// Interlude <c>UseStencil=False</c> sky path (UT2 <c>UnRenderVisibility.cpp</c> ~1985–1996):
    /// draw SkyZone child first, then clear depth so world paints over the shell.
    /// After world + transparents: linear DistanceFog blit (<c>D3DRS_FOGTABLEMODE</c> /
    /// <c>D3DFOG_LINEAR</c>), skipping far-plane (sky) pixels.
    /// Sky renderers must live on layer <see cref="SkyLayerName"/>.
    /// </summary>
    public sealed class L2SkyBackdropFeature : ScriptableRendererFeature
    {
        public const string SkyLayerName = L2SkyCelestialRegistry.SkyLayerName;
        const string FogShaderName = "Hidden/L2/DistanceFog";

        /// <summary>Prefer <see cref="L2SkyCelestialRegistry.BindSkyToCamera"/> (Gameplay-safe).</summary>
        public static Action<Camera> BindSkyToCamera
        {
            get => L2SkyCelestialRegistry.BindSkyToCamera;
            set => L2SkyCelestialRegistry.BindSkyToCamera = value;
        }

        [System.Serializable]
        public sealed class Settings
        {
            public RenderPassEvent passEvent = RenderPassEvent.BeforeRenderingOpaques;
            public LayerMask skyLayerMask;
        }

        public Settings settings = new Settings();

        SkyPass _pass;
        DistanceFogPass _fogPass;
        LensFlarePass _flarePass;
        Material _fogMat;

        public override void Create()
        {
            if (settings.skyLayerMask.value == 0)
            {
                int layer = LayerMask.NameToLayer(SkyLayerName);
                if (layer >= 0)
                    settings.skyLayerMask = 1 << layer;
            }

            _pass = new SkyPass(settings);
            EnsureFogMaterial();
            _fogPass = new DistanceFogPass();
            _flarePass = new LensFlarePass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var cam = renderingData.cameraData.camera;
            if (cam != null &&
                (cam.cameraType == CameraType.Preview || cam.cameraType == CameraType.Reflection))
                return;

            if (_pass != null && settings.skyLayerMask.value != 0)
            {
                _pass.renderPassEvent = settings.passEvent;
                renderer.EnqueuePass(_pass);
            }

            EnsureFogMaterial();
            if (_fogMat != null && _fogPass != null
                && RenderSettings.fog && RenderSettings.fogMode == FogMode.Linear)
            {
                _fogPass.Setup(_fogMat);
                _fogPass.renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                _fogPass.ConfigureInput(ScriptableRenderPassInput.Depth);
                _fogPass.requiresIntermediateTexture = true;
                renderer.EnqueuePass(_fogPass);
            }

            // Interlude draws LensFlare as a canvas overlay after world+fog (FUN_10657c00).
            if (_flarePass != null && L2SkyCelestialRegistry.BuildLensFlareDraws != null)
            {
                _flarePass.renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
                renderer.EnqueuePass(_flarePass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (_fogMat != null)
            {
                CoreUtils.Destroy(_fogMat);
                _fogMat = null;
            }
        }

        void EnsureFogMaterial()
        {
            if (_fogMat != null)
                return;
            var sh = Shader.Find(FogShaderName);
            if (sh == null)
                return;
            _fogMat = CoreUtils.CreateEngineMaterial(sh);
            _fogMat.hideFlags = HideFlags.HideAndDontSave;
        }

        sealed class SkyPass : ScriptableRenderPass
        {
            static readonly List<ShaderTagId> ShaderTags = new List<ShaderTagId>
            {
                new ShaderTagId("UniversalForward"),
                new ShaderTagId("UniversalForwardOnly"),
                new ShaderTagId("SRPDefaultUnlit"),
            };

            readonly Settings _settings;

            public SkyPass(Settings settings)
            {
                _settings = settings;
                profilingSampler = new ProfilingSampler("L2SkyBackdrop");
                renderPassEvent = settings.passEvent;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resourceData = frameData.Get<UniversalResourceData>();
                var renderingData = frameData.Get<UniversalRenderingData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var lightData = frameData.Get<UniversalLightData>();

                L2SkyCelestialRegistry.BindSkyToCamera?.Invoke(cameraData.camera);
                L2DistanceFogGlobals.PushFromRenderSettings();

                int mask = _settings.skyLayerMask.value;
                if (mask == 0)
                    return;

                EnqueueDraw(renderGraph, resourceData, renderingData, cameraData, lightData,
                    new FilteringSettings(new RenderQueueRange(0, 2500), mask),
                    SortingCriteria.CommonOpaque,
                    "L2SkyOpaque");

                // Split translucent ranges so material renderQueue wins over
                // CommonTransparent depth sort. Haze (3010) is nearer than
                // Cloud_Final (~0.25 m vs ~2–5 m) — a single 2501–5000 list
                // drew far clouds first then opaque WhiteRing over them → roof.
                EnqueueDraw(renderGraph, resourceData, renderingData, cameraData, lightData,
                    new FilteringSettings(new RenderQueueRange(2501, 3015), mask),
                    SortingCriteria.CommonTransparent,
                    "L2SkyHaze");

                EnqueueDraw(renderGraph, resourceData, renderingData, cameraData, lightData,
                    new FilteringSettings(new RenderQueueRange(3016, 5000), mask),
                    SortingCriteria.CommonTransparent,
                    "L2SkyCloud");

                EnqueueCelestials(renderGraph, resourceData);

                using (var builder = renderGraph.AddRasterRenderPass<ClearPassData>(
                           "L2SkyDepthClear", out _, profilingSampler))
                {
                    builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (ClearPassData _, RasterGraphContext ctx) =>
                    {
                        // Interlude: RI->Clear(0, …, 1, 1.0f, 0, 0) after sky child.
                        ctx.cmd.ClearRenderTarget(RTClearFlags.Depth, Color.clear, 1f, 0u);
                    });
                }
            }

            void EnqueueCelestials(RenderGraph renderGraph, UniversalResourceData resourceData)
            {
                var live = new List<Renderer>(4);
                L2SkyCelestialRegistry.CopyLive(live);
                if (live.Count == 0)
                    return;

                int n = 0;
                for (int i = 0; i < live.Count; i++)
                {
                    var r = live[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                        continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null || r.sharedMaterial == null)
                        continue;
                    n++;
                }

                if (n == 0)
                    return;

                var meshes = new Mesh[n];
                var matrices = new Matrix4x4[n];
                var materials = new Material[n];
                int w = 0;
                for (int i = 0; i < live.Count; i++)
                {
                    var r = live[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                        continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null || r.sharedMaterial == null)
                        continue;
                    meshes[w] = mf.sharedMesh;
                    matrices[w] = r.localToWorldMatrix;
                    materials[w] = r.sharedMaterial;
                    w++;
                }

                using var builder = renderGraph.AddRasterRenderPass<CelestialPassData>(
                    "L2SkyCelestials", out var passData, profilingSampler);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Write);
                builder.AllowPassCulling(false);

                passData.meshes = meshes;
                passData.matrices = matrices;
                passData.materials = materials;
                builder.SetRenderFunc(static (CelestialPassData data, RasterGraphContext ctx) =>
                {
                    if (data.meshes == null)
                        return;
                    for (int i = 0; i < data.meshes.Length; i++)
                    {
                        if (data.meshes[i] == null || data.materials[i] == null)
                            continue;
                        ctx.cmd.DrawMesh(data.meshes[i], data.matrices[i], data.materials[i], 0, 0);
                    }
                });
            }

            void EnqueueDraw(
                RenderGraph renderGraph,
                UniversalResourceData resourceData,
                UniversalRenderingData renderingData,
                UniversalCameraData cameraData,
                UniversalLightData lightData,
                FilteringSettings filtering,
                SortingCriteria sorting,
                string passName)
            {
                using var builder = renderGraph.AddRasterRenderPass<DrawPassData>(
                    passName, out var passData, profilingSampler);

                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Write);

                var drawing = RenderingUtils.CreateDrawingSettings(
                    ShaderTags, renderingData, cameraData, lightData, sorting);
                var listParams = new RendererListParams(renderingData.cullResults, drawing, filtering);
                passData.rendererList = renderGraph.CreateRendererList(listParams);
                builder.UseRendererList(passData.rendererList);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext ctx) =>
                {
                    ctx.cmd.DrawRendererList(data.rendererList);
                });
            }

            sealed class DrawPassData
            {
                public RendererListHandle rendererList;
            }

            sealed class CelestialPassData
            {
                public Mesh[] meshes;
                public Matrix4x4[] matrices;
                public Material[] materials;
            }

            sealed class ClearPassData { }
        }

        sealed class DistanceFogPass : ScriptableRenderPass
        {
            static readonly int SceneDepthId = Shader.PropertyToID("_L2SceneDepth");
            static readonly int BlitTextureId = Shader.PropertyToID("_BlitTexture");

            Material _mat;

            public DistanceFogPass()
            {
                profilingSampler = new ProfilingSampler("L2DistanceFog");
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            }

            public void Setup(Material mat) => _mat = mat;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (_mat == null)
                    return;

                var resources = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                if (cameraData.renderType == CameraRenderType.Overlay)
                    return;
                if (!resources.activeColorTexture.IsValid())
                    return;

                // Depth sample for fog amount. Prefer live depth when valid; fall back to copy.
                // Foliage/SMA may still be missing from an early cameraDepthTexture — those
                // pixels write stencil Ref 2 in Forward and must be skipped (see below).
                TextureHandle depthSample = resources.cameraDepthTexture.IsValid()
                    ? resources.cameraDepthTexture
                    : resources.cameraDepth;
                if (!depthSample.IsValid())
                    return;

                // Stencil buffer lives on the active depth attachment. Blitter.BlitCameraTexture
                // only binds color — Comp NotEqual never ran, so world-fogged leaves got
                // far-terrain fog painted over them (FIX-P6.1-10).
                if (!resources.activeDepthTexture.IsValid())
                    return;

                L2DistanceFogGlobals.PushFromRenderSettings();

                var desc = renderGraph.GetTextureDesc(resources.activeColorTexture);
                desc.name = "_L2FogColorCopy";
                desc.clearBuffer = false;
                TextureHandle copied = renderGraph.CreateTexture(desc);
                renderGraph.AddBlitPass(
                    resources.activeColorTexture, copied, Vector2.one, Vector2.zero,
                    passName: "L2FogCopyColor");

                using var builder = renderGraph.AddRasterRenderPass<FogPassData>(
                    "L2DistanceFog", out var passData, profilingSampler);
                passData.material = _mat;
                passData.source = copied;
                passData.depthSample = depthSample;
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                // Load depth-stencil so Ref 2 from Ue2VertexColorLit / Ue2Opacity is visible;
                // Read-only — do not overwrite scene depth.
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.UseTexture(copied, AccessFlags.Read);
                builder.UseTexture(depthSample, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (FogPassData data, RasterGraphContext ctx) =>
                {
                    data.material.SetTexture(SceneDepthId, data.depthSample);
                    data.material.SetTexture(BlitTextureId, data.source);
                    // Fullscreen triangle; material Stencil Comp NotEqual Ref 2 skips SMA/water.
                    Blitter.BlitTexture(ctx.cmd, data.source, Vector2.one, data.material, 0);
                });
            }

            sealed class FogPassData
            {
                public Material material;
                public TextureHandle source;
                public TextureHandle depthSample;
            }
        }

        /// <summary>
        /// Interlude SkyZoneInfo LensFlare chain — screen-space quads via FCanvasUtil after
        /// world+fog (Engine.dll <c>FUN_10657c00</c>). Quads come from Gameplay through
        /// <see cref="L2SkyCelestialRegistry.BuildLensFlareDraws"/> as pixel-space TRS.
        /// </summary>
        sealed class LensFlarePass : ScriptableRenderPass
        {
            readonly List<Matrix4x4> _matrices = new List<Matrix4x4>(12);
            readonly List<Material> _materials = new List<Material>(12);

            public LensFlarePass()
            {
                profilingSampler = new ProfilingSampler("L2SunLensFlares");
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var build = L2SkyCelestialRegistry.BuildLensFlareDraws;
                var quadGetter = L2SkyCelestialRegistry.LensFlareQuad;
                if (build == null || quadGetter == null)
                    return;

                var resourceData = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var cam = cameraData.camera;
                if (cam == null || cam.cameraType == CameraType.Preview || cam.cameraType == CameraType.Reflection)
                    return;

                if (build(cam, _matrices, _materials) == 0)
                    return;

                Mesh quad = quadGetter();
                if (quad == null)
                    return;

                using var builder = renderGraph.AddRasterRenderPass<FlarePassData>(
                    "L2SunLensFlares", out var passData, profilingSampler);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                builder.AllowPassCulling(false);

                passData.quad = quad;
                passData.matrices = _matrices.ToArray();
                passData.materials = _materials.ToArray();
                passData.width = cam.pixelWidth;
                passData.height = cam.pixelHeight;
                passData.restoreView = cameraData.GetViewMatrix();
                passData.restoreProj = cameraData.GetGPUProjectionMatrix();

                builder.SetRenderFunc(static (FlarePassData data, RasterGraphContext ctx) =>
                {
                    var ortho = Matrix4x4.Ortho(0f, data.width, 0f, data.height, -1f, 1f);
                    ctx.cmd.SetViewProjectionMatrices(
                        Matrix4x4.identity, GL.GetGPUProjectionMatrix(ortho, true));
                    for (int i = 0; i < data.matrices.Length; i++)
                    {
                        if (data.materials[i] == null)
                            continue;
                        ctx.cmd.DrawMesh(data.quad, data.matrices[i], data.materials[i], 0, 0);
                    }

                    ctx.cmd.SetViewProjectionMatrices(data.restoreView, data.restoreProj);
                });
            }

            sealed class FlarePassData
            {
                public Mesh quad;
                public Matrix4x4[] matrices;
                public Material[] materials;
                public float width;
                public float height;
                public Matrix4x4 restoreView;
                public Matrix4x4 restoreProj;
            }
        }
    }
}
