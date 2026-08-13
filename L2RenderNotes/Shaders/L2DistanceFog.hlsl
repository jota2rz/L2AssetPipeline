// Interlude / UT2 linear DistanceFog: D3D FOGTABLEMODE D3DFOG_LINEAR
// (D3DRenderDevice.cpp, FD3DRenderInterface::SetDistanceFog).
// factor = saturate((end - viewZ) / (end - start)); 1 = no fog.
// D3D8 blends fog in the gamma-space framebuffer, so the lerp happens in sRGB;
// replicate that or gray-128 fog reads too dark in Unity's linear pipeline.
// Globals: _L2FogParams (start, end, enabled, _); _L2FogColor (sRGB, as authored).

#ifndef L2_DISTANCE_FOG_INCLUDED
#define L2_DISTANCE_FOG_INCLUDED

float4 _L2FogParams;
float4 _L2FogColor;

half3 ApplyL2DistanceFog(half3 color, float viewZ)
{
    if (_L2FogParams.z < 0.5)
        return color;

    float start = _L2FogParams.x;
    float end = _L2FogParams.y;
    float t = saturate((end - viewZ) / max(end - start, 1e-4));
#ifdef UNITY_COLORSPACE_GAMMA
    return color * t + _L2FogColor.rgb * (1.0 - t);
#else
    half3 srgb = LinearToSRGB(color);
    srgb = srgb * t + _L2FogColor.rgb * (1.0 - t);
    return SRGBToLinear(srgb);
#endif
}

half3 ApplyL2DistanceFogWorld(half3 color, float3 positionWS)
{
    float viewZ = -TransformWorldToView(positionWS).z;
    return ApplyL2DistanceFog(color, viewZ);
}

#endif
