using System;
using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// UE2 <c>Engine.Shader</c> / MaterialMeta channels used by P6.0 URP mapping.
    /// Texture fields are package-qualified leaf names when cross-UTX (e.g. <c>FX_E_T.ocean030</c>).
    /// </summary>
    public sealed class Ue2ShaderChannels
    {
        public string Package { get; set; }
        public string ShaderName { get; set; }

        /// <summary>Resolved Texture leaf for PNG load (Combiner/TexCoord → first GetParams leaf).</summary>
        public string DiffuseLeaf { get; set; }
        public string OpacityLeaf { get; set; }

        /// <summary>
        /// Authored Shader.Diffuse / Shader.Opacity object names before MaterialTextureMap flatten.
        /// UE2 Opacity is a separate Material channel even when GetParams leaves collide
        /// (e.g. Diffuse=Combiner <c>reflection</c>, Opacity=Texture <c>base1</c>).
        /// </summary>
        public string DiffuseMaterial { get; set; }
        public string OpacityMaterial { get; set; }
        public string SpecularLeaf { get; set; }
        public string SpecularityMaskLeaf { get; set; }
        public string SelfIlluminationLeaf { get; set; }
        public string SelfIlluminationMaskLeaf { get; set; }
        public string DetailLeaf { get; set; }
        public string NormalMapLeaf { get; set; }

        public float DetailScale { get; set; } = 8f;
        public string OutputBlending { get; set; } = "OB_Normal";
        /// <summary>FinalBlend <c>FrameBufferBlending</c> when the slot is a FinalBlend (not a Shader).</summary>
        public string FrameBufferBlending { get; set; }
        public bool TwoSided { get; set; }
        public bool AlphaTest { get; set; }
        public byte AlphaRef { get; set; }
        public bool ZWrite { get; set; } = true;
        public bool Wireframe { get; set; }
        public bool ModulateSpecular2X { get; set; }
        public bool PerformLightingOnSpecularPass { get; set; }

        /// <summary>
        /// Specular channel is a TexEnvMap (reflection cubemap), not a UV0 2D map.
        /// Interlude samples via camera/world env texgen + additive specular pass.
        /// </summary>
        public bool SpecularIsEnvMap { get; set; }

        /// <summary>UE2 TexCoordSource on the TexEnvMap (CameraEnvMapCoords / WorldEnvMapCoords).</summary>
        public string SpecularEnvTexCoordSource { get; set; }

        /// <summary>
        /// Six Cubemap face leaves (package-qualified when cross-UTX). May repeat the same
        /// Texture (L2 often stamps one PNG on all faces).
        /// </summary>
        public string[] SpecularEnvFaces { get; set; }

        public string BlendMode { get; set; } = "Opaque";

        public bool HasSpecular =>
            !string.IsNullOrWhiteSpace(SpecularLeaf) || !string.IsNullOrWhiteSpace(SpecularityMaskLeaf)
            || SpecularIsEnvMap;

        public bool HasEmission =>
            !string.IsNullOrWhiteSpace(SelfIlluminationLeaf)
            || !string.IsNullOrWhiteSpace(SelfIlluminationMaskLeaf);

        public bool HasOpacity => !string.IsNullOrWhiteSpace(OpacityLeaf);
        public bool HasDetail => !string.IsNullOrWhiteSpace(DetailLeaf);
        public bool HasNormal => !string.IsNullOrWhiteSpace(NormalMapLeaf);

        /// <summary>ColorModifier tint (RGBA 0–1). Null = leave applicator default white.</summary>
        public Color? ColorTint { get; set; }
    }

    /// <summary>Resolved Texture objects for each UE2 channel (null = missing / skip).</summary>
    public sealed class Ue2ChannelTextures
    {
        public Texture Diffuse;
        public Texture Opacity;
        public Texture Specular;
        public Texture SpecularityMask;
        public Texture SelfIllumination;
        public Texture SelfIlluminationMask;
        public Texture Detail;
        public Texture NormalMap;
        /// <summary>Built from UCubemap.Faces when Specular is TexEnvMap.</summary>
        public Cubemap SpecularEnvCube;

        public bool Any =>
            Diffuse != null || Opacity != null || Specular != null || SpecularityMask != null
            || SelfIllumination != null || SelfIlluminationMask != null
            || Detail != null || NormalMap != null || SpecularEnvCube != null;
    }

    public enum Ue2UrpSurfaceKind
    {
        Opaque,
        Masked,
        Transparent,
        Additive,
        Multiply,
        Darken,
        Invisible,
    }

    public static class Ue2BlendMapping
    {
        public static Ue2UrpSurfaceKind SurfaceFromMeta(
            string outputBlending, string blendMode, bool alphaTest, bool hasOpacity = false,
            string frameBufferBlending = null)
        {
            if (!string.IsNullOrWhiteSpace(frameBufferBlending))
            {
                if (frameBufferBlending.Equals("FB_Overwrite", StringComparison.OrdinalIgnoreCase))
                    return alphaTest ? Ue2UrpSurfaceKind.Masked : Ue2UrpSurfaceKind.Opaque;
                if (frameBufferBlending.Equals("FB_AlphaBlend", StringComparison.OrdinalIgnoreCase)
                    || frameBufferBlending.Equals("FB_AlphaModulate_MightNotFogCorrectly",
                        StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Transparent;
                if (frameBufferBlending.Equals("FB_Modulate", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Multiply;
                // FB_Translucent = ONE/INVSRCCOLOR; FB_Brighten = SRCALPHA/ONE; FB_Add = ONE/ONE.
                if (frameBufferBlending.Equals("FB_Translucent", StringComparison.OrdinalIgnoreCase)
                    || frameBufferBlending.Equals("FB_Brighten", StringComparison.OrdinalIgnoreCase)
                    || frameBufferBlending.Equals("FB_Add", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Additive;
                if (frameBufferBlending.Equals("FB_Darken", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Darken;
                if (frameBufferBlending.Equals("FB_Invisible", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Invisible;
            }

            if (!string.IsNullOrWhiteSpace(outputBlending))
            {
                if (outputBlending.Equals("OB_Masked", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Masked;
                // UShader OB_Translucent is ONE/ONE additive (Interlude SetShaderMaterial case 3).
                // SRCALPHA blend is OB_Normal+Opacity or FinalBlend FB_AlphaBlend — not OB_Translucent.
                if (outputBlending.Equals("OB_Translucent", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Additive;
                if (outputBlending.Equals("OB_Modulate", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Multiply;
                // OB_Brighten is ONE/INVSRCCOLOR; OB_Darken is ZERO/INVSRCCOLOR.
                if (outputBlending.Equals("OB_Brighten", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Additive;
                if (outputBlending.Equals("OB_Invisible", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Invisible;
                if (outputBlending.Equals("OB_Darken", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Darken;
            }

            // Interlude D3DDrv SetShaderMaterial (FUN_1000ae10): OB_Normal + Opacity →
            // SRCALPHA/INVSRCALPHA blend; AlphaTest/AlphaRef may layer on top — never switches
            // to opaque OB_Masked. Prefer Opacity→Transparent before AlphaTest→Masked.
            if (hasOpacity)
                return Ue2UrpSurfaceKind.Transparent;

            if (alphaTest)
                return Ue2UrpSurfaceKind.Masked;

            if (!string.IsNullOrWhiteSpace(blendMode))
            {
                if (blendMode.Equals("Masked", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Masked;
                if (blendMode.Equals("Translucent", StringComparison.OrdinalIgnoreCase)
                    || blendMode.Equals("Alpha", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Transparent;
                if (blendMode.Equals("Modulate", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Multiply;
                if (blendMode.Equals("Add", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Additive;
                if (blendMode.Equals("Darken", StringComparison.OrdinalIgnoreCase))
                    return Ue2UrpSurfaceKind.Darken;
            }

            return Ue2UrpSurfaceKind.Opaque;
        }

        /// <summary>
        /// UE2 uses <c>glAlphaFunc(GL_GREATER, ref)</c> (discard when α ≤ ref).
        /// URP Lit uses <c>clip(α - _Cutoff)</c> (discard when α &lt; cutoff).
        /// Map authored refs with <c>(AlphaRef+1)/255</c>.
        /// </summary>
        public static float AlphaRefToUrpCutoff(byte alphaRef) =>
            Mathf.Clamp01((alphaRef + 1) / 255f);

        /// <summary>
        /// Cutoff for MASK / OB_Masked surfaces.
        /// L2 <c>AlphaTest</c> or non-zero <c>AlphaRef</c> → authored <see cref="AlphaRefToUrpCutoff"/>.
        /// Shader <c>OB_Masked</c> with default AlphaRef=0 (AlphaTest off) → classic UE masked
        /// threshold <c>128/255</c> (editor/wiki: α&lt;128 transparent). UModel viewer uses
        /// <c>GL_GREATER 0</c> + SRC_ALPHA blend; URP MASK is binary opaque, so 0→1/255 leaves
        /// soft DXT3 edge texels as solid black fringes (SMA578 shields/flags).
        /// </summary>
        public static float MaskedCutoff(byte alphaRef, bool alphaTest)
        {
            if (alphaTest || alphaRef != 0)
                return AlphaRefToUrpCutoff(alphaRef);
            return 128f / 255f;
        }
    }
}
