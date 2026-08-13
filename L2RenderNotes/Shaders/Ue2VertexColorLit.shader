Shader "L2/Ue2VertexColorLit"
{
    // URP Lit stand-in that multiplies mesh COLOR (USX ColorStream / glTF COLOR_0).
    // Stock URP Lit ignores vertex colors — FIX-P1.3-07 needs this for baked tints.
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0,1)) = 0.5
        _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1
        _EmissionMap("Emission Map", 2D) = "white" {}
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,0)
        _Surface("Surface", Float) = 0
        _Blend("Blend", Float) = 0
        _Cull("Cull", Float) = 2
        _AlphaClip("Alpha Clip", Float) = 0
        _ZWrite("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend("Src", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend("Dst", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha("SrcA", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha("DstA", Float) = 0
        _Smoothness("Smoothness", Float) = 0
        _Metallic("Metallic", Float) = 0
        _SpecColor("Specular", Color) = (0.2,0.2,0.2,1)
        _WorkflowMode("Workflow", Float) = 1
        // UE2/D3DDrv SetZBias equivalent. SMA coplanar with Level BSP (FIX-P6.1-09):
        // separate glTF converts yield near-equal Z, not bit-identical — Offset toward camera.
        // Default 0 keeps BSP / non-biased users unchanged.
        _ZBias("Z Bias (Offset units)", Float) = 0
        // L2 Actor.bSunAffect. Maze ZoneInfos author 0 — no directional fill underground.
        _L2SunAffect("Sun Affect", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Blend[_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite[_ZWrite]
            // Interlude SetShaderMaterial Opacity path keeps ZTest (FUN_1000ae10); ZWrite from Shader.
            ZTest LEqual
            Cull[_Cull]
            Offset [_ZBias], [_ZBias]
            // World-pos fog here; DistanceFog blit skips Ref 2 (must bind depth-stencil — FIX-P6.1-10).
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
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _FORWARD_PLUS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local _NORMALMAP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "L2DistanceFog.hlsl"
            #include "L2UnrealAttenuation.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Cutoff;
                half _BumpScale;
                half4 _EmissionColor;
                half _Surface;
                half _Cull;
                half _AlphaClip;
                half _ZWrite;
                half _SrcBlend;
                half _DstBlend;
                half _SrcBlendAlpha;
                half _DstBlendAlpha;
                half _Smoothness;
                half _Metallic;
                half4 _SpecColor;
                half _WorkflowMode;
                half _L2SunAffect;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                float4 uv2 : TEXCOORD2;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 bakedLight : TEXCOORD4;
                half sunAffect : TEXCOORD5;
                float4 color : COLOR;
#if defined(_NORMALMAP)
                float4 tangentWS : TEXCOORD3;
#endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs nrm = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                output.positionCS = pos.positionCS;
                output.positionWS = pos.positionWS;
                output.normalWS = nrm.normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.color = input.color;
                output.bakedLight = input.uv2.xyz;
                output.sunAffect = input.uv2.w;
#if defined(_NORMALMAP)
                real sign = input.tangentOS.w * GetOddNegativeScale();
                output.tangentWS = float4(nrm.tangentWS, sign);
#endif
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                albedo *= input.color;

#if defined(_ALPHATEST_ON)
                clip(albedo.a - _Cutoff);
#endif

                float3 normalWS = normalize(input.normalWS);
#if defined(_NORMALMAP)
                float3 nts = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv), _BumpScale);
                float sgn = input.tangentWS.w;
                float3 bitangent = sgn * cross(input.normalWS, input.tangentWS.xyz);
                normalWS = TransformTangentToWorld(nts, half3x3(input.tangentWS.xyz, bitangent, input.normalWS));
                normalWS = normalize(normalWS);
#endif

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);

                // COLOR1 emissive = baked ALights + zone FGetHSV ambient, then MODULATE2X.
                // NSun Lambert only where UV2.w = zone bSunAffect (maze ZoneInfos author 0).
                // Per-vertex: Level BSP is one mesh covering outdoor + dungeon.
                Light mainLight = GetMainLight();
                half ndl = saturate(dot(normalWS, mainLight.direction));
                half3 sun = mainLight.color * (ndl * mainLight.distanceAttenuation * input.sunAffect);
                half3 lighting = saturate(input.bakedLight * 2.0 + sun);
                lighting += L2UnrealAdditionalLights(inputData, normalWS);

                half3 rgb = albedo.rgb * lighting;
#if defined(_EMISSION)
                rgb += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
#endif
                rgb = ApplyL2DistanceFogWorld(rgb, input.positionWS);
                return half4(rgb, albedo.a);
            }
            ENDHLSL
        }

        // FIX-P6.1-10: also write DepthOnly so SSAO / depth copies see foliage.
        // Primary fog fix is world-pos fog + stencil skip on the blit (below).
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull[_Cull]
            Offset [_ZBias], [_ZBias]

            HLSLPROGRAM
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _ALPHATEST_ON

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Cutoff;
                half _BumpScale;
                half4 _EmissionColor;
                half _Surface;
                half _Cull;
                half _AlphaClip;
                half _ZWrite;
                half _SrcBlend;
                half _DstBlend;
                half _SrcBlendAlpha;
                half _DstBlendAlpha;
                half _Smoothness;
                half _Metallic;
                half4 _SpecColor;
                half _WorkflowMode;
            CBUFFER_END

            struct DepthAttrs
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct DepthVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            DepthVaryings DepthVert(DepthAttrs input)
            {
                DepthVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.color = input.color;
                return output;
            }

            half DepthFrag(DepthVaryings input) : SV_TARGET
            {
                UNITY_SETUP_INSTANCE_ID(input);
#if defined(_ALPHATEST_ON)
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                albedo *= input.color;
                clip(albedo.a - _Cutoff);
#endif
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull[_Cull]
            Offset [_ZBias], [_ZBias]

            HLSLPROGRAM
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _ALPHATEST_ON

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Cutoff;
                half _BumpScale;
                half4 _EmissionColor;
                half _Surface;
                half _Cull;
                half _AlphaClip;
                half _ZWrite;
                half _SrcBlend;
                half _DstBlend;
                half _SrcBlendAlpha;
                half _DstBlendAlpha;
                half _Smoothness;
                half _Metallic;
                half4 _SpecColor;
                half _WorkflowMode;
            CBUFFER_END

            struct DNAttrs
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            DNVaryings DepthNormalsVert(DNAttrs input)
            {
                DNVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.color = input.color;
                return output;
            }

            half4 DepthNormalsFrag(DNVaryings input) : SV_TARGET
            {
                UNITY_SETUP_INSTANCE_ID(input);
#if defined(_ALPHATEST_ON)
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                albedo *= input.color;
                clip(albedo.a - _Cutoff);
#endif
                return half4(NormalizeNormalPerPixel(input.normalWS), 0.0);
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}
