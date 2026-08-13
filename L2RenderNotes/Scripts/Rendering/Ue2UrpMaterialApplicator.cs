using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.Rendering
{
    /// <summary>
    /// Applies full UE2 <c>Engine.Shader</c> channels onto URP Lit.
    /// Textures must be resolved by the caller — no invented maps.
    /// </summary>
    public static class Ue2UrpMaterialApplicator
    {
        public const string UrpLitShaderName = "Universal Render Pipeline/Lit";
        /// <summary>Additive TexEnvMap-only pass (overlay child renderer). Forward+ safe.</summary>
        public const string EnvSpecularAddShaderName = "L2/Ue2EnvSpecularAdd";
        /// <summary>Legacy Lit+env multipass — URP draws one pass per material; unused.</summary>
        public const string EnvSpecularShaderName = "L2/Ue2LitWithEnvSpecular";
        /// <summary>URP Lit stand-in that multiplies mesh COLOR (USX ColorStream / glTF COLOR_0).</summary>
        public const string VertexColorLitShaderName = "L2/Ue2VertexColorLit";
        /// <summary>OB_Normal+Opacity: SRCALPHA, ZWrite Off, ZTest LEqual, no DepthOnly pass.</summary>
        public const string OpacityShaderName = "L2/Ue2Opacity";

        static readonly int BaseMap = Shader.PropertyToID("_BaseMap");
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly int Cutoff = Shader.PropertyToID("_Cutoff");
        static readonly int BumpMap = Shader.PropertyToID("_BumpMap");
        static readonly int BumpScale = Shader.PropertyToID("_BumpScale");
        static readonly int EmissionMap = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        static readonly int Surface = Shader.PropertyToID("_Surface");
        static readonly int Blend = Shader.PropertyToID("_Blend");
        static readonly int Cull = Shader.PropertyToID("_Cull");
        static readonly int AlphaClip = Shader.PropertyToID("_AlphaClip");
        static readonly int SpecGlossMap = Shader.PropertyToID("_SpecGlossMap");
        static readonly int SpecColor = Shader.PropertyToID("_SpecColor");
        static readonly int WorkflowMode = Shader.PropertyToID("_WorkflowMode");
        static readonly int Metallic = Shader.PropertyToID("_Metallic");
        static readonly int Smoothness = Shader.PropertyToID("_Smoothness");
        static readonly int SmoothnessSource = Shader.PropertyToID("_SmoothnessMapChannel");
        static readonly int DetailAlbedoMap = Shader.PropertyToID("_DetailAlbedoMap");
        static readonly int DetailAlbedoMapScale = Shader.PropertyToID("_DetailAlbedoMapScale");
        static readonly int DetailNormalMap = Shader.PropertyToID("_DetailNormalMap");
        static readonly int DetailNormalMapScale = Shader.PropertyToID("_DetailNormalMapScale");
        static readonly int ZWriteProp = Shader.PropertyToID("_ZWrite");
        static readonly int SrcBlend = Shader.PropertyToID("_SrcBlend");
        static readonly int DstBlend = Shader.PropertyToID("_DstBlend");
        static readonly int SrcBlendAlpha = Shader.PropertyToID("_SrcBlendAlpha");
        static readonly int DstBlendAlpha = Shader.PropertyToID("_DstBlendAlpha");
        static readonly int Ue2EnvCube = Shader.PropertyToID("_Ue2EnvCube");
        static readonly int Ue2EnvMask = Shader.PropertyToID("_Ue2EnvMask");
        static readonly int Ue2EnvIntensity = Shader.PropertyToID("_Ue2EnvIntensity");
        static readonly int Ue2EnvUseMask = Shader.PropertyToID("_Ue2EnvUseMask");
        static readonly int Ue2EnvSrcBlend = Shader.PropertyToID("_Ue2EnvSrcBlend");
        static readonly int Ue2EnvDstBlend = Shader.PropertyToID("_Ue2EnvDstBlend");
        static readonly int Ue2EnvWorldSpace = Shader.PropertyToID("_Ue2EnvWorldSpace");
        static readonly int BlendModePreserveSpecular = Shader.PropertyToID("_BlendModePreserveSpecular");

        public static bool IsEnvAddMaterial(Material mat) =>
            mat != null && mat.shader != null
            && string.Equals(mat.shader.name, EnvSpecularAddShaderName, StringComparison.Ordinal);

        /// <summary>
        /// Stock URP Lit ignores mesh colors. When a MeshFilter has non-default COLOR_0
        /// (FIX-P1.3-07), switch URP Lit / vertex-color Lit materials on this renderer
        /// to <see cref="VertexColorLitShaderName"/> (same property names).
        /// </summary>
        public static void EnableVertexColorLitIfNeeded(Renderer renderer)
        {
            if (renderer == null) return;
            var mf = renderer.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return;
            var mesh = mf.sharedMesh;
            if (mesh.colors == null || mesh.colors.Length != mesh.vertexCount) return;

            bool any = false;
            var cols = mesh.colors;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c.r < 0.999f || c.g < 0.999f || c.b < 0.999f || c.a < 0.999f)
                {
                    any = true;
                    break;
                }
            }
            if (!any) return;

            var vcLit = Shader.Find(VertexColorLitShaderName);
            if (vcLit == null) return;

            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0) return;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null || m.shader == null) continue;
                if (IsEnvAddMaterial(m)) continue;
                string sn = m.shader.name;
                if (!string.Equals(sn, UrpLitShaderName, StringComparison.Ordinal)
                    && !string.Equals(sn, VertexColorLitShaderName, StringComparison.Ordinal)
                    && sn.IndexOf("Lit", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (m.shader == vcLit) continue;
                m.shader = vcLit;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = mats;
        }

        public static Material EnsureUrpLit(Material source, Shader urpLit)
        {
            if (urpLit == null)
                urpLit = Shader.Find(UrpLitShaderName);
            if (urpLit == null)
                return source != null ? new Material(source) : null;

            if (source != null && source.shader != null
                && source.shader.name.IndexOf("Lit", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var m = new Material(source);
                // Strip legacy multipass env wrapper / keep URP Lit for diffuse pass.
                if (m.shader != urpLit)
                    m.shader = urpLit;
                return m;
            }

            return new Material(urpLit);
        }

        public static void Apply(
            Material mat,
            Ue2ShaderChannels channels,
            Ue2ChannelTextures tex,
            bool preserveDoubleSided = false,
            Ue2UrpSurfaceKind? preserveBlendSurface = null) =>
            Apply(mat, channels, tex, preserveDoubleSided, preserveBlendSurface, out _);

        /// <summary>
        /// Applies UE2 channels onto URP Lit. When SpecularIsEnvMap + cubemap resolve,
        /// keeps Lit matte and returns an additive env material for the env overlay child
        /// (URP: one material per submesh — cannot stack env in sharedMaterials).
        /// </summary>
        public static void Apply(
            Material mat,
            Ue2ShaderChannels channels,
            Ue2ChannelTextures tex,
            bool preserveDoubleSided,
            Ue2UrpSurfaceKind? preserveBlendSurface,
            out Material envAddMaterial)
        {
            envAddMaterial = null;
            if (mat == null || channels == null || tex == null)
                return;

            var surface = Ue2BlendMapping.SurfaceFromMeta(
                channels.OutputBlending, channels.BlendMode, channels.AlphaTest, channels.HasOpacity,
                channels.FrameBufferBlending);

            // OB_Normal+Opacity+AlphaTest+ZWrite (Gludio tree leaves): Interlude still uses
            // SRCALPHA in FUN_1000ae10, but AlphaRef + ZWrite makes binary coverage. URP
            // Transparent + linear DistanceFog washes distant canopies white/see-through —
            // map to Masked (AlphaTest queue, depth write, opaque fog). Water keeps
            // ZWrite=false → stays Transparent.
            if (surface == Ue2UrpSurfaceKind.Transparent
                && channels.HasOpacity && channels.AlphaTest && channels.ZWrite)
            {
                surface = Ue2UrpSurfaceKind.Masked;
            }

            // UE2 BSP: PF_Translucent / PF_AlphaTexture / water sheets are encoded as glTF
            // alphaMode at convert. Shader.OutputBlending may stay OB_Normal (WaterShader01)
            // — poly flags win when Shader surface is Opaque.
            if (surface == Ue2UrpSurfaceKind.Opaque
                && preserveBlendSurface is Ue2UrpSurfaceKind.Transparent
                    or Ue2UrpSurfaceKind.Masked)
            {
                surface = preserveBlendSurface.Value;
            }

            // Diffuse + Opacity (UE2: Opacity α replaces Diffuse α when Opacity is used).
            // Identity is authored Shader channel targets, not flattened PNG leaves —
            // Combiner Diffuse + Texture Opacity often share a GetParams leaf (water).
            Texture baseMap = tex.Diffuse;
            bool opacitySeparateChannel = OpacityIsSeparateChannel(channels);
            if (opacitySeparateChannel && tex.Opacity != null)
            {
                baseMap = Ue2ChannelTextureBake.BakeDiffuseWithOpacity(tex.Diffuse, tex.Opacity);
                // Opacity alone does not change OutputBlending (UE2). Only bake α into the
                // map; translucent/masked draw comes from OB_* or preserved poly flags.
            }
            else if (baseMap == null && tex.Opacity != null)
            {
                // Diffuse missing (env/combiner not loaded) — Opacity Texture is still valid RGB+A.
                baseMap = tex.Opacity;
            }

            if (baseMap != null && mat.HasProperty(BaseMap))
            {
                mat.SetTexture(BaseMap, baseMap);
                mat.SetColor(BaseColor, channels.ColorTint ?? Color.white);
            }
            else if (channels.ColorTint.HasValue && mat.HasProperty(BaseColor))
            {
                mat.SetColor(BaseColor, channels.ColorTint.Value);
            }

            if (surface == Ue2UrpSurfaceKind.Invisible)
            {
                // OB_Invisible / FB_Invisible: ZERO / ONE (fully non-drawing).
                mat.SetColor(BaseColor, new Color(0, 0, 0, 0));
                SetTransparent(mat, blendMode: 0);
                if (mat.HasProperty(SrcBlend))
                    mat.SetFloat(SrcBlend, (float)BlendMode.Zero);
                if (mat.HasProperty(DstBlend))
                    mat.SetFloat(DstBlend, (float)BlendMode.One);
                surface = Ue2UrpSurfaceKind.Transparent;
            }

            ApplySurface(mat, surface, channels);

            bool twoSided = channels.TwoSided || preserveDoubleSided;

            if (channels.SpecularIsEnvMap)
            {
                // Env specular is a separate UniversalForward material — not UV0 SpecGloss.
                ApplyMatteDefaults(mat);
                if (tex.SpecularEnvCube != null)
                {
                    envAddMaterial = CreateEnvAddMaterial(
                        tex.SpecularEnvCube,
                        tex.SpecularityMask,
                        channels.ModulateSpecular2X,
                        twoSided,
                        IsWorldEnvMap(channels));
                }
            }
            else if (tex.Specular != null || tex.SpecularityMask != null)
                ApplySpecular(mat, tex.Specular, tex.SpecularityMask, channels.ModulateSpecular2X);
            else
                ApplyMatteDefaults(mat);

            ApplyEmission(mat, tex.SelfIllumination, tex.SelfIlluminationMask);
            ApplyNormal(mat, tex.NormalMap);
            ApplyDetail(mat, tex.Detail, channels.DetailScale);

            // Shader.TwoSided is the Material bit. Level BSP glTF also sets doubleSided
            // (CSG hole walls / PF_TwoSided) — do not strip that with Cull Back.
            if (mat.HasProperty(Cull))
                mat.SetFloat(Cull, twoSided ? (float)CullMode.Off : (float)CullMode.Back);

            // Shader.ZWrite defaults false in L2 Shader.uc — that flag is for the *specular*
            // multipass (env add hardcodes ZWrite Off). URP Lit ForwardLit is the
            // diffuse pass and must depth-write for Opaque/Masked or geometry sorts as
            // holes (SMA9 pendant; SMA2259 ToI door after TexEnvMap swap).
            // OB_Normal+Opacity tree leaves author ZWrite=true (FUN_1000ae10 reads Shader bit).
            bool zwrite = channels.ZWrite;
            if (surface == Ue2UrpSurfaceKind.Opaque || surface == Ue2UrpSurfaceKind.Masked)
                zwrite = true;
            if (mat.HasProperty(ZWriteProp))
                mat.SetFloat(ZWriteProp, zwrite ? 1f : 0f);
            if (surface == Ue2UrpSurfaceKind.Transparent)
            {
                mat.SetShaderPassEnabled("DepthOnly", zwrite);
                mat.SetShaderPassEnabled("DepthNormals", zwrite);
                mat.SetShaderPassEnabled("SHADOWCASTER", zwrite);
                // Re-assert alpha blend — URP surface setup can flip Premultiply (Src=One).
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                if (mat.HasProperty(SrcBlend))
                    mat.SetFloat(SrcBlend, (float)BlendMode.SrcAlpha);
                if (mat.HasProperty(DstBlend))
                    mat.SetFloat(DstBlend, (float)BlendMode.OneMinusSrcAlpha);
            }
        }

        /// <summary>
        /// Additive TexEnvMap pass (UniversalForward, Transparent queue, ZWrite Off).
        /// Interlude: no mask → ONE/ONE; SpecularityMask → SRCALPHA/ONE.
        /// WorldEnv (EM_WorldSpace): world-space reflect — D3D transpose(WorldToCamera) on
        /// camera reflection. CameraEnv: sample with view-space reflection vector.
        /// </summary>
        public static Material CreateEnvAddMaterial(
            Cubemap cube, Texture mask, bool modulate2X, bool twoSided, bool worldEnvSpace = true)
        {
            if (cube == null)
                return null;
            var sh = Shader.Find(EnvSpecularAddShaderName);
            if (sh == null)
                return null;

            var m = new Material(sh) { name = "Ue2EnvAdd" };
            if (m.HasProperty(Ue2EnvCube))
                m.SetTexture(Ue2EnvCube, cube);
            bool useMask = mask != null;
            if (m.HasProperty(Ue2EnvMask) && useMask)
                m.SetTexture(Ue2EnvMask, mask);
            if (m.HasProperty(Ue2EnvUseMask))
                m.SetFloat(Ue2EnvUseMask, useMask ? 1f : 0f);
            if (m.HasProperty(Ue2EnvIntensity))
                m.SetFloat(Ue2EnvIntensity, modulate2X ? 2f : 1f);
            if (m.HasProperty(Ue2EnvSrcBlend))
                m.SetFloat(Ue2EnvSrcBlend, useMask ? (float)BlendMode.SrcAlpha : (float)BlendMode.One);
            if (m.HasProperty(Ue2EnvDstBlend))
                m.SetFloat(Ue2EnvDstBlend, (float)BlendMode.One);
            if (m.HasProperty(Ue2EnvWorldSpace))
                m.SetFloat(Ue2EnvWorldSpace, worldEnvSpace ? 1f : 0f);
            if (m.HasProperty(Cull))
                m.SetFloat(Cull, twoSided ? (float)CullMode.Off : (float)CullMode.Back);
            return m;
        }

        /// <summary>
        /// UT2/Interlude: EM_WorldSpace → WorldEnvMapCoords (world sample via
        /// transpose(WorldToCamera)); else CameraEnvMapCoords.
        /// </summary>
        public static bool IsWorldEnvMap(Ue2ShaderChannels channels)
        {
            if (channels == null) return true;
            string tcs = channels.SpecularEnvTexCoordSource ?? "";
            if (tcs.IndexOf("World", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (tcs.IndexOf("Camera", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return true; // L2 default EM_WorldSpace
        }

        /// <summary>
        /// True when Shader.Opacity names a different Material than Shader.Diffuse
        /// (before MaterialTextureMap flatten).
        /// </summary>
        public static bool OpacityIsSeparateChannel(Ue2ShaderChannels channels)
        {
            if (channels == null || !channels.HasOpacity)
                return false;
            string diff = channels.DiffuseMaterial ?? channels.DiffuseLeaf;
            string opac = channels.OpacityMaterial ?? channels.OpacityLeaf;
            if (string.IsNullOrWhiteSpace(opac))
                return false;
            if (string.IsNullOrWhiteSpace(diff))
                return true;
            return !string.Equals(
                MaterialMetaChannelLookup.StripExportSuffix(diff),
                MaterialMetaChannelLookup.StripExportSuffix(opac),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Legacy overload used by early P6.0 menu.</summary>
        public static void Apply(
            Material mat,
            Ue2ShaderChannels channels,
            Texture diffuse,
            Texture opacity,
            Texture specular,
            Texture specularityMask,
            Texture selfIllumination,
            Texture selfIlluminationMask)
        {
            Apply(mat, channels, new Ue2ChannelTextures
            {
                Diffuse = diffuse,
                Opacity = opacity,
                Specular = specular,
                SpecularityMask = specularityMask,
                SelfIllumination = selfIllumination,
                SelfIlluminationMask = selfIlluminationMask,
            });
        }

        static void ApplySurface(Material mat, Ue2UrpSurfaceKind kind, Ue2ShaderChannels channels)
        {
            // FB_AlphaBlend / OB_Normal+Opacity: always L2/Ue2Opacity.
            // URP Lit Transparent defaults _BlendModePreserveSpecular=1 → _ALPHAPREMULTIPLY_ON
            // (Src=One). MixFog then One/InvSrcAlpha leaves bright RGB (qa001 cloth) unfogged.
            if (kind == Ue2UrpSurfaceKind.Transparent)
            {
                ApplyUe2OpacityShader(mat, channels);
                return;
            }

            if (!mat.HasProperty(Surface))
                return;

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");

            switch (kind)
            {
                case Ue2UrpSurfaceKind.Masked:
                    mat.SetFloat(Surface, 0f);
                    if (mat.HasProperty(AlphaClip))
                        mat.SetFloat(AlphaClip, 1f);
                    mat.EnableKeyword("_ALPHATEST_ON");
                    if (mat.HasProperty(Cutoff))
                        mat.SetFloat(Cutoff, Ue2BlendMapping.MaskedCutoff(channels.AlphaRef, channels.AlphaTest));

                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                    mat.renderQueue = (int)RenderQueue.AlphaTest;
                    break;

                case Ue2UrpSurfaceKind.Additive:
                    SetTransparent(mat, blendMode: 2);
                    // Interlude ApplyFinalBlend / SetShaderMaterial blend factors:
                    //   OB_Translucent / FB_Add → One/One
                    //   OB_Brighten / FB_Translucent → One/InvSrcColor
                    //   FB_Brighten → SrcAlpha/One
                    ApplyAdditiveFactors(mat, channels);
                    break;

                case Ue2UrpSurfaceKind.Multiply:
                    SetTransparent(mat, blendMode: 3);
                    break;

                case Ue2UrpSurfaceKind.Darken:
                    // OB_Darken / FB_Darken: ZERO / INVSRCCOLOR
                    SetTransparent(mat, blendMode: 0);
                    if (mat.HasProperty(SrcBlend))
                        mat.SetFloat(SrcBlend, (float)BlendMode.Zero);
                    if (mat.HasProperty(DstBlend))
                        mat.SetFloat(DstBlend, (float)BlendMode.OneMinusSrcColor);
                    break;

                default:
                    mat.SetFloat(Surface, 0f);
                    if (mat.HasProperty(AlphaClip))
                        mat.SetFloat(AlphaClip, 0f);
                    mat.SetOverrideTag("RenderType", "Opaque");
                    mat.renderQueue = (int)RenderQueue.Geometry;
                    break;
            }
        }

        /// <summary>
        /// Interlude <c>FUN_1000ae10</c> / <c>ApplyFinalBlend</c> case 2: SRCALPHA/INVSRCALPHA.
        /// Custom shader so URP Lit Preserve Specular cannot re-enable premultiply.
        /// </summary>
        static void ApplyUe2OpacityShader(Material mat, Ue2ShaderChannels channels)
        {
            var op = Shader.Find(OpacityShaderName);
            if (op != null)
                mat.shader = op;

            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            if (mat.HasProperty(BlendModePreserveSpecular))
                mat.SetFloat(BlendModePreserveSpecular, 0f);

            bool zwrite = channels != null && channels.ZWrite;
            if (mat.HasProperty(ZWriteProp))
                mat.SetFloat(ZWriteProp, zwrite ? 1f : 0f);
            // D3DDrv DefaultTexMipBias (−0.5) — same as sky Opacity path.
            if (mat.HasProperty("_MipBias"))
                mat.SetFloat("_MipBias", -0.5f);
            mat.SetShaderPassEnabled("DepthOnly", zwrite);
            mat.SetShaderPassEnabled("DepthNormals", zwrite);
            mat.SetShaderPassEnabled("SHADOWCASTER", zwrite);

            if (mat.HasProperty(SrcBlend))
                mat.SetFloat(SrcBlend, (float)BlendMode.SrcAlpha);
            if (mat.HasProperty(DstBlend))
                mat.SetFloat(DstBlend, (float)BlendMode.OneMinusSrcAlpha);

            mat.DisableKeyword("_ALPHATEST_ON");
            if (channels != null && (channels.AlphaTest || channels.AlphaRef != 0))
            {
                if (mat.HasProperty(AlphaClip))
                    mat.SetFloat(AlphaClip, 1f);
                mat.EnableKeyword("_ALPHATEST_ON");
                if (mat.HasProperty(Cutoff))
                    mat.SetFloat(Cutoff, Ue2BlendMapping.AlphaRefToUrpCutoff(channels.AlphaRef));
            }
        }

        static void ApplyAdditiveFactors(Material mat, Ue2ShaderChannels channels)
        {
            string ob = channels.OutputBlending ?? "";
            string fb = channels.FrameBufferBlending ?? "";
            if (ob.Equals("OB_Translucent", StringComparison.OrdinalIgnoreCase)
                || fb.Equals("FB_Add", StringComparison.OrdinalIgnoreCase))
            {
                if (mat.HasProperty(SrcBlend))
                    mat.SetFloat(SrcBlend, (float)BlendMode.One);
                if (mat.HasProperty(DstBlend))
                    mat.SetFloat(DstBlend, (float)BlendMode.One);
            }
            else if (ob.Equals("OB_Brighten", StringComparison.OrdinalIgnoreCase)
                     || fb.Equals("FB_Translucent", StringComparison.OrdinalIgnoreCase))
            {
                if (mat.HasProperty(SrcBlend))
                    mat.SetFloat(SrcBlend, (float)BlendMode.One);
                if (mat.HasProperty(DstBlend))
                    mat.SetFloat(DstBlend, (float)BlendMode.OneMinusSrcColor);
            }
            else
            {
                // FB_Brighten and default additive
                if (mat.HasProperty(SrcBlend))
                    mat.SetFloat(SrcBlend, (float)BlendMode.SrcAlpha);
                if (mat.HasProperty(DstBlend))
                    mat.SetFloat(DstBlend, (float)BlendMode.One);
            }
        }

        static void SetTransparent(Material mat, float blendMode)
        {
            mat.SetFloat(Surface, 1f);
            if (mat.HasProperty(Blend))
                mat.SetFloat(Blend, blendMode);
            if (mat.HasProperty(BlendModePreserveSpecular))
                mat.SetFloat(BlendModePreserveSpecular, 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        /// <summary>
        /// Diffuse-only UE2 materials are matte. URP Lit defaults to Smoothness 0.5, which
        /// reads as a plastic film (especially floors at glancing angles). Match glTF export
        /// roughnessFactor=1 → Smoothness 0 when no Specular channel is present.
        /// </summary>
        static void ApplyMatteDefaults(Material mat)
        {
            if (mat.HasProperty(WorkflowMode))
                mat.SetFloat(WorkflowMode, 1f); // Metallic
            if (mat.HasProperty(Metallic))
                mat.SetFloat(Metallic, 0f);
            if (mat.HasProperty(Smoothness))
                mat.SetFloat(Smoothness, 0f);
            if (mat.HasProperty(SpecColor))
                mat.SetColor(SpecColor, Color.black);
            mat.DisableKeyword("_SPECULAR_SETUP");
            mat.DisableKeyword("_METALLICSPECGLOSSMAP");
            if (mat.HasProperty(SpecGlossMap))
                mat.SetTexture(SpecGlossMap, null);
        }

        static void ApplySpecular(Material mat, Texture specular, Texture mask, bool modulate2X)
        {
            if (specular == null && mask == null)
                return;

            Texture map = Ue2ChannelTextureBake.BakeSpecularWithMask(specular, mask);
            if (map == null)
                return;

            if (mat.HasProperty(WorkflowMode))
                mat.SetFloat(WorkflowMode, 0f); // Specular
            if (mat.HasProperty(SpecGlossMap))
            {
                mat.SetTexture(SpecGlossMap, map);
                mat.EnableKeyword("_SPECULAR_SETUP");
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            }

            float boost = modulate2X ? 2f : 1f;
            if (mat.HasProperty(SpecColor))
                mat.SetColor(SpecColor, new Color(boost, boost, boost, 1f));
            // UE2 has no URP Smoothness — keep 0; Specular map/mask carry intensity.
            if (mat.HasProperty(Smoothness))
                mat.SetFloat(Smoothness, 0f);
            if (mat.HasProperty(SmoothnessSource))
                mat.SetFloat(SmoothnessSource, 0f); // alpha channel
            if (mat.HasProperty(Metallic))
                mat.SetFloat(Metallic, 0f);
        }

        static void ApplyEmission(Material mat, Texture emission, Texture mask)
        {
            if (emission == null && mask == null)
                return;

            Texture map = Ue2ChannelTextureBake.BakeEmissionWithMask(emission, mask);
            if (map == null)
                return;

            if (mat.HasProperty(EmissionMap))
                mat.SetTexture(EmissionMap, map);
            if (mat.HasProperty(EmissionColor))
                mat.SetColor(EmissionColor, Color.white);

            mat.EnableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive
                                          | MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }

        static void ApplyNormal(Material mat, Texture normal)
        {
            if (normal == null || !mat.HasProperty(BumpMap))
                return;
            mat.SetTexture(BumpMap, normal);
            if (mat.HasProperty(BumpScale))
                mat.SetFloat(BumpScale, 1f);
            mat.EnableKeyword("_NORMALMAP");
        }

        static void ApplyDetail(Material mat, Texture detail, float detailScale)
        {
            if (detail == null || !mat.HasProperty(DetailAlbedoMap))
                return;
            mat.SetTexture(DetailAlbedoMap, detail);
            if (mat.HasProperty(DetailAlbedoMapScale))
                mat.SetFloat(DetailAlbedoMapScale, detailScale > 0 ? detailScale : 8f);
            if (mat.HasProperty(DetailNormalMapScale))
                mat.SetFloat(DetailNormalMapScale, 1f);
            mat.EnableKeyword("_DETAIL_MULX2");
        }
    }
}
