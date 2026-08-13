Shader "L2/SkyCelestialUnlit"
{
    // Interlude DT_Sun (NSun/NMoon): FUN_10656c50 / FUN_10656160 wrap Skins[0] in a
    // UFinalBlend FrameBufferBlending=FB_Brighten → D3D SRCALPHA / ONE
    // (D3DMaterialState.cpp). Sun01/moon are RGB-on-black with alpha=255, so we
    // premultiply (tex.a * color.a) into RGB and use Blend One One — identical
    // result, and hardcoded because URP DrawMesh sampled stale blend enums.
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+30"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "SkyCelestial"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite Off
            ZTest Always
            Blend One One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseColor;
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
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                // FB_Brighten: framebuffer += src.rgb * src.a (premultiplied here).
                half3 rgb = tex.rgb * (half3)_BaseColor.rgb * (half)(tex.a * _BaseColor.a);
                return half4(rgb, 1.0h);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
