#ifndef L2_UNREAL_ATTENUATION_INCLUDED
#define L2_UNREAL_ATTENUATION_INCLUDED

// Interlude FUN_10670550 / UT2 UnrealAttenuation distance factor: 2 * (2A³ − 3A² + 1).
// NdotL is applied by the caller (D3D hardware path / URP Lambert). DAT_1085b788 = 2.0.
float L2UnrealCubicDistance(float distance, float radius)
{
    if (radius < 1e-6 || distance >= radius)
        return 0.0;
    float A = distance / radius;
    float B = (2.0 * A * A * A - 3.0 * A * A + 1.0);
    return 2.0 * B;
}

// Additional URP lights using Interlude cubic instead of 1/r².
// Requires Lighting.hlsl. Cluster/Forward+ uses LIGHT_LOOP_BEGIN (needs InputData in scope).
half3 L2UnrealAdditionalLights(InputData inputData, float3 normalWS)
{
    half3 sum = 0;
#if defined(_ADDITIONAL_LIGHTS)
    uint lightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(lightCount)
        int perObjectIndex;
#if USE_CLUSTER_LIGHT_LOOP
        perObjectIndex = (int)lightIndex;
#else
        perObjectIndex = GetPerObjectLightIndex(lightIndex);
#endif

#if USE_STRUCTURED_BUFFER_FOR_LIGHT_DATA
        float4 lightPositionWS = _AdditionalLightsBuffer[perObjectIndex].position;
        half3 color = _AdditionalLightsBuffer[perObjectIndex].color.rgb;
        half4 distanceAndSpotAttenuation = _AdditionalLightsBuffer[perObjectIndex].attenuation;
        half4 spotDirection = _AdditionalLightsBuffer[perObjectIndex].spotDirection;
#else
        float4 lightPositionWS = _AdditionalLightsPosition[perObjectIndex];
        half3 color = _AdditionalLightsColor[perObjectIndex].rgb;
        half4 distanceAndSpotAttenuation = _AdditionalLightsAttenuation[perObjectIndex];
        half4 spotDirection = _AdditionalLightsSpotDir[perObjectIndex];
#endif

        float3 lightVector = lightPositionWS.xyz - inputData.positionWS * lightPositionWS.w;
        float distanceSqr = max(dot(lightVector, lightVector), HALF_MIN);
        float dist = sqrt(distanceSqr);
        float rangeSqr = rcp(max((float)distanceAndSpotAttenuation.x, 1e-12));
        float range = sqrt(rangeSqr);
        float cubic = L2UnrealCubicDistance(dist, range);
        half3 lightDirection = half3(lightVector * rsqrt(distanceSqr));
        half ndl = saturate(dot(normalWS, lightDirection));
        half spot = AngleAttenuation(spotDirection.xyz, lightDirection, distanceAndSpotAttenuation.zw);
        sum += color * cubic * ndl * spot;
    LIGHT_LOOP_END
#endif
    return sum;
}

#endif
