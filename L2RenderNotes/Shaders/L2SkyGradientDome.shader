Shader "L2/SkyGradientDome"
{
    // Full lower-sky fill behind Cloud_* sheet. Far-plane depth; colors from
    // SkybackgroundColor (zenith) + HazeRing_Final (horizon).
    Properties
    {
        _ZenithColor("Zenith", Color) = (0, 0.588, 0.808, 1)
        _HorizonColor("Horizon", Color) = (1, 0.894, 0.584, 1)
        _HorizonExponent("Horizon Exponent", Float) = 4
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Background+5"
            "RenderType" = "Background"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "SkyGradientDome"
            Tags { "LightMode" = "UniversalForward" }

            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ZenithColor;
                half4 _HorizonColor;
                half _HorizonExponent;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dirOS : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float4 positionCS = TransformWorldToHClip(positionWS);
                #if UNITY_REVERSED_Z
                // Slightly farther than Cloud_* (0.00001) so clouds composite on top.
                positionCS.z = positionCS.w * 0.000015;
                #else
                positionCS.z = positionCS.w * 0.999985;
                #endif
                output.positionCS = positionCS;
                // Object-space dir: dome is centered on camera via follow.
                output.dirOS = input.positionOS.xyz;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 dir = normalize(input.dirOS);
                // Mid-sky under the Cloud_* sheet must stay on SkybackgroundColor.
                // Warm HazeRing_Final only in a thin rim near the true horizon.
                half elev = (half)dir.y;
                half h = saturate(1.0h - elev * 6.0h);
                h = pow(h, max(_HorizonExponent, 0.01h));
                h *= 0.45h;
                half3 col = lerp(_ZenithColor.rgb, _HorizonColor.rgb, h);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
