Shader "Hidden/L2/DistanceFog"
{
    // Table-fog equivalent after world draws. Skip far-plane pixels (sky depth
    // clear — Interlude UseStencil=False RI->Clear depth after sky child).
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off
        // Skip pixels already fogged in Ue2VertexColorLit / Ue2Opacity (stencil Ref 2).
        // Those use world-position fog; depth blit would under-fog Offset-biased SMA (trees).
        Stencil
        {
            Ref 2
            Comp NotEqual
            Pass Keep
        }

        Pass
        {
            Name "L2DistanceFog"

            HLSLPROGRAM
            #pragma editor_sync_compilation
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "L2DistanceFog.hlsl"

            TEXTURE2D_X_FLOAT(_L2SceneDepth);

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                half4 col = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

                if (_L2FogParams.z < 0.5)
                    return col;

                float raw = SAMPLE_TEXTURE2D_X(_L2SceneDepth, sampler_PointClamp, uv).r;
                float viewZ = LinearEyeDepth(raw, _ZBufferParams);
                // Sky shell was depth-cleared to the far plane — do not fog backdrop.
                if (viewZ >= _ProjectionParams.z * 0.995)
                    return col;

                col.rgb = ApplyL2DistanceFog(col.rgb, viewZ);
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
