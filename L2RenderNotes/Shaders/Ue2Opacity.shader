Shader "L2/Ue2Opacity"
{
    // Interlude SetShaderMaterial OB_Normal+Opacity (FUN_1000ae10):
    // SRCALPHA / INVSRCALPHA, ZWrite from Shader (water = false), ZTest on.
    // Fog: Zone DistanceFog via _L2FogParams (D3D FOGTABLEMODE LINEAR; not URP MixFog).
    // Mip: D3DDrv TSS_MIPMAPLODBIAS = DefaultTexMipBias (−0.5).
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0,1)) = 0.5
        _Smoothness("Smoothness", Float) = 0
        _Metallic("Metallic", Float) = 0
        _Cull("Cull", Float) = 2
        [Enum(Off, 0, On, 1)] _ZWrite("Z Write", Float) = 0
        _MipBias("Mip Bias", Float) = -0.5
        _L2SunAffect("Sun Affect", Float) = 1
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
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_ZWrite]
            ZTest LEqual
            Cull Off
            // Already ApplyL2DistanceFogWorld — skip depth blit (same Ref as VertexColorLit).
            Stencil
            {
                Ref 2
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _FORWARD_PLUS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma shader_feature_local_fragment _ALPHATEST_ON

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "L2DistanceFog.hlsl"
            #include "L2UnrealAttenuation.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Cutoff;
                half _Smoothness;
                half _Metallic;
                half _Cull;
                half _ZWrite;
                float _MipBias;
                half _L2SunAffect;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 uv2 : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 bakedLight : TEXCOORD3;
                half sunAffect : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = pos.positionCS;
                output.positionWS = pos.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.bakedLight = input.uv2.xyz;
                output.sunAffect = input.uv2.w;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                // Hardware LOD + DefaultTexMipBias (−0.5). Same as L2SkyBackdropUnlit Haze/Cloud.
                half4 albedo = SAMPLE_TEXTURE2D_BIAS(_BaseMap, sampler_BaseMap, input.uv, _MipBias) * _BaseColor;

#if defined(_ALPHATEST_ON)
                clip(albedo.a - _Cutoff);
#endif

                half3 n = normalize(input.normalWS);
                Light mainLight = GetMainLight();
                half ndl = saturate(dot(n, mainLight.direction));
                half3 sun = mainLight.color * (ndl * mainLight.distanceAttenuation * input.sunAffect);
                half3 lighting = saturate(input.bakedLight * 2.0 + sun);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = n;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                lighting += L2UnrealAdditionalLights(inputData, n);

                half3 rgb = albedo.rgb * lighting;
                rgb = ApplyL2DistanceFogWorld(rgb, input.positionWS);
                return half4(rgb, albedo.a);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
