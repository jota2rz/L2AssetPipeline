Shader "L2/SkyBackdropUnlit"
{
    // SkyZone mesh. Normal clip Z — depth wiped after draw by L2SkyBackdropFeature
    // (Interlude UseStencil=False). Opacity: FUN_1000ae10 SRCALPHA/INVSRCALPHA.
    // Opaque Skybg: LOD0 (solid tint). Cloud/Haze: mips — LOD0 made the
    // grazing WhiteCloud sheet a hard tiled strip (D3D uses mipmaps).
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        [Toggle] _Opaque("Opaque (no alpha blend)", Float) = 0
        // Optional. glTFast already flips glTF→Unity V; leave 0 for sky.glb (NOTES-P6-SKY).
        [Toggle] _FlipV("Flip V", Float) = 0
        // WhiteRing is a V-gradient (file top α=0). Haze UV V is 1–6 after glTFast;
        // Repeat reprinted the opaque row as a cream horizon slab. Clamp V (U still wraps).
        [Toggle] _ClampV("Clamp V", Float) = 0
        // D3DDrv DefaultTexMipBias (-0.5). Applied in-shader because URP's
        // SAMPLE_TEXTURE2D ignores Texture.mipMapBias on some backends.
        _MipBias("Mip Bias", Float) = -0.5
        // Opaque Skybg only. Haze/Cloud use hardware mips + DefaultTexMipBias
        // (ForceLod0 on haze carved a hard lip vs Interlude beach).
        // Clouds: SAMPLE_TEXTURE2D_BIAS — GRAD zeroed grazing α.
        [Toggle] _ForceLod0("Force LOD0", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend("Dst Blend", Float) = 10
        [Enum(Off, 0, On, 1)] _ZWrite("Z Write", Float) = 0
        // FUN_1000ae10 ZTest on → LEqual. Always drew Haze floor disks over Skybg
        // (yellow/cyan bands). Coplanar haze/cloud use a small Offset toward the camera.
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest("Z Test", Float) = 4
        _ZBias("Z Bias (Offset units)", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "SkyBackdrop"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Offset [_ZBias], [_ZBias]
            Blend [_SrcBlend] [_DstBlend]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
                float _Opaque;
                float _FlipV;
                float _ClampV;
                float _MipBias;
                float _ForceLod0;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                float2 uv = TRANSFORM_TEX(input.uv, _BaseMap);
                if (_FlipV > 0.5)
                    uv.y = 1.0 - uv.y;
                if (_ClampV > 0.5)
                    uv.y = saturate(uv.y);
                output.uv = uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 tex;
                if (_Opaque > 0.5 || _ForceLod0 > 0.5)
                {
                    tex = SAMPLE_TEXTURE2D_LOD(_BaseMap, sampler_BaseMap, input.uv, 0);
                }
                else
                {
                    // Hardware LOD + D3DDrv DefaultTexMipBias. SAMPLE_TEXTURE2D_GRAD
                    // with scaled ddx/ddy zeroed grazing Cloud_Final α (blue gap above
                    // haze) — isotropic LOD at the rim must stay on the real mip chain.
                    tex = SAMPLE_TEXTURE2D_BIAS(_BaseMap, sampler_BaseMap, input.uv, _MipBias);
                }
                half4 col = tex * (half4)_BaseColor;
                if (_Opaque > 0.5)
                    col.a = 1.0h;
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
