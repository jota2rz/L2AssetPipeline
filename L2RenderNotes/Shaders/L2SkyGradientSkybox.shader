Shader "L2/SkyGradientSkybox"
{
    // Camera clear fill: SkybackgroundColor ↔ HazeRing_Final via authored WhiteRing α.
    // Vertex path matches URP skybox (GetVertexPositionInputs → positionWS as view dir).
    Properties
    {
        _ZenithColor("SkybackgroundColor", Color) = (0, 0.588, 0.808, 1)
        _HorizonColor("HazeRing_Final", Color) = (1, 0.894, 0.584, 1)
        _HorizonMap("WhiteRing (Opacity)", 2D) = "white" {}
        _HorizonStrength("Horizon Strength", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
        }

        Pass
        {
            ZWrite Off
            Cull Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_HorizonMap);
            SAMPLER(sampler_HorizonMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _ZenithColor;
                float4 _HorizonColor;
                float _HorizonStrength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 viewDirWS : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs vi = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = vi.positionCS;
                output.viewDirWS = vi.positionWS;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 dir = normalize(input.viewDirWS);
                // Below horizon: full HazeRing_Final (WhiteRing V=0 opaque).
                half elev = saturate((half)dir.y);
                half ringA = SAMPLE_TEXTURE2D_LOD(_HorizonMap, sampler_HorizonMap, float2(0.5h, elev), 0).a;
                half h = saturate(ringA * (half)_HorizonStrength);
                half3 col = lerp((half3)_ZenithColor.rgb, (half3)_HorizonColor.rgb, h);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
