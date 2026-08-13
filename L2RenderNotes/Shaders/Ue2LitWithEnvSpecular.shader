Shader "L2/Ue2LitWithEnvSpecular"
{
    // URP Lit channels (Diffuse/Opacity/Emission/…) plus Interlude TexEnvMap specular
    // as a second additive pass (ONE/ONE or SRCALPHA/ONE with SpecularityMask).
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0,1)) = 0.5
        _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1
        _EmissionMap("Emission Map", 2D) = "white" {}
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)
        _SpecGlossMap("Specular Map", 2D) = "white" {}
        _SpecColor("Specular Color", Color) = (0,0,0,1)
        _Metallic("Metallic", Range(0,1)) = 0
        _Smoothness("Smoothness", Range(0,1)) = 0
        _SmoothnessMapChannel("Smoothness Source", Float) = 0
        _WorkflowMode("Workflow", Float) = 1
        _Surface("Surface", Float) = 0
        _Blend("Blend", Float) = 0
        _Cull("Cull", Float) = 2
        _AlphaClip("Alpha Clip", Float) = 0
        _ZWrite("ZWrite", Float) = 1
        _SrcBlend("SrcBlend", Float) = 1
        _DstBlend("DstBlend", Float) = 0
        _DetailAlbedoMap("Detail Albedo", 2D) = "grey" {}
        _DetailAlbedoMapScale("Detail Scale", Float) = 1
        _DetailNormalMap("Detail Normal", 2D) = "bump" {}
        _DetailNormalMapScale("Detail Normal Scale", Float) = 1

        _Ue2EnvCube("Env Cubemap", Cube) = "" {}
        _Ue2EnvMask("Specularity Mask", 2D) = "white" {}
        _Ue2EnvIntensity("Env Intensity", Float) = 1
        _Ue2EnvUseMask("Env Use Mask", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _Ue2EnvSrcBlend("Env Src", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _Ue2EnvDstBlend("Env Dst", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        // Keep Lit lighting / shadows / meta — property names match URP Lit.
        UsePass "Universal Render Pipeline/Lit/ForwardLit"
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/DepthNormals"
        UsePass "Universal Render Pipeline/Lit/Meta"

        Pass
        {
            Name "Ue2EnvSpecular"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Blend [_Ue2EnvSrcBlend] [_Ue2EnvDstBlend]
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]
            ColorMask RGB

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURECUBE(_Ue2EnvCube);
            SAMPLER(sampler_Ue2EnvCube);
            TEXTURE2D(_Ue2EnvMask);
            SAMPLER(sampler_Ue2EnvMask);

            CBUFFER_START(UnityPerMaterial)
                float4 _Ue2EnvMask_ST;
                float _Ue2EnvIntensity;
                float _Ue2EnvUseMask;
                float _Cull;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 viewDirWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.viewDirWS = GetWorldSpaceViewDir(positionWS);
                output.uv = TRANSFORM_TEX(input.uv, _Ue2EnvMask);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 n = normalize(input.normalWS);
                float3 v = normalize(input.viewDirWS);
                float3 r = reflect(-v, n);
                half3 env = SAMPLE_TEXTURECUBE(_Ue2EnvCube, sampler_Ue2EnvCube, r).rgb;

                // Interlude multipass: SpecularityMask → stage alpha; Specular → RGB.
                // SRCALPHA/ONE then blends env*α — do NOT also multiply mask into RGB
                // (that was mask² and crushed crystal/door env to near-invisible).
                half mask = 1.h;
                if (_Ue2EnvUseMask > 0.5h)
                {
                    half4 m = SAMPLE_TEXTURE2D(_Ue2EnvMask, sampler_Ue2EnvMask, input.uv);
                    mask = max(max(m.r, m.g), max(m.b, m.a));
                }

                half3 rgb = env * _Ue2EnvIntensity;
                half a = _Ue2EnvUseMask > 0.5h ? mask : 1.h;
                return half4(rgb, a);
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
