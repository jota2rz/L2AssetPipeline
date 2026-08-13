using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// UE2 / Interlude light color + radius.
    /// Color: <c>Engine.dll FGetHSV</c> (<c>1030c482</c>) then
    /// <c>FDynamicLight::Update</c> (<c>10306bef</c>) <c>Color *= LightBrightness/255</c>.
    /// Radius: UT2 <c>AActor.h WorldLightRadius</c> = 25 × (LightRadius + 1) UU;
    /// Interlude <c>Update</c> stores vtable <c>+0x84</c> into <c>FDynamicLight.Radius</c>.
    /// </summary>
    public static class L2Ue2LightColor
    {
        public const int LtNone = 0;
        public const int LtBackdropLight = 7;

        /// <summary>
        /// Interlude <c>ELightEffect</c> (no <c>LE_Negative</c>).
        /// <c>FDynamicLight::SampleIntensity</c> (<c>1030ee03</c>): StaticSpot=8, Spotlight=12,
        /// Sunlight=0x13 (19), QuadraticNonIncidence=0x14 (20).
        /// UT2 <c>Actor.uc</c> inserts <c>LE_Negative</c> before Sunlight, shifting those by +1.
        /// </summary>
        public const int LeStaticSpot = 8;
        public const int LeSpotlight = 12;
        public const int LeSunlight = 19;

        /// <summary>
        /// Static-mesh draw: <c>EnableLighting(UseHardware, 1, 1)</c> → D3D <c>MODULATE2X</c>
        /// (<c>UnRenderStaticMesh.cpp</c> ~534; <c>D3DMaterialState.cpp</c> HandleDiffuse).
        /// </summary>
        public const float LightingModulate2X = 2f;

        /// <summary>
        /// Peak of Interlude <c>FUN_10670550</c> / UT2 <c>UnrealAttenuation</c>:
        /// <c>2 * |L·N|/R * (2A³ − 3A² + 1) / A</c> with <c>DAT_1085b788 = 2.0</c>.
        /// Unnormalized L makes this <c>2 × NdotL × cubic(A)</c> (facing, A→0 → 2).
        /// L2 shaders apply <c>2 * cubic(A) * NdotL</c>; URP intensity is peak(Color) only.
        /// </summary>
        public const float UnrealAttenuationPeak = 2f;

        /// <summary>UE2 FGetHSV → linear RGB (LT_Steady intensity factor applied separately).</summary>
        public static Color HsvToRgb(byte hue, byte saturation, byte value = 255)
        {
            // Interlude FGetHSV @ 1030c482: V*1.4/255, * 0.7/(sqrt+0.01), clamp 0–1.
            // Doubles: DAT_108d9120≈1.4, DAT_108bc680≈0.7, DAT_108b57f0≈0.01, DAT_10853b38=255.
            float brightness = value * 1.4f / 255f;
            brightness *= 0.7f / (0.01f + Mathf.Sqrt(brightness));
            brightness = Mathf.Clamp01(brightness);

            // Hue splits 0x56=86, 0xab=171; divisors DAT_108dc5a0=85, last sector /84.
            Vector3 hueVec = hue < 86
                ? new Vector3((85f - hue) / 85f, hue / 85f, 0f)
                : hue < 171
                    ? new Vector3(0f, (170f - hue) / 85f, (hue - 85f) / 85f)
                    : new Vector3((hue - 170f) / 85f, 0f, (255f - hue) / 84f);

            float sat = saturation / 255f;
            Vector3 rgb = (hueVec + sat * (Vector3.one - hueVec)) * brightness;
            return new Color(rgb.x, rgb.y, rgb.z, 1f);
        }

        /// <summary>
        /// Steady UE point/spot color × <paramref name="lightBrightness"/> / 255
        /// (<c>FDynamicLight::Update</c> LT_Steady path, <c>DAT_10853b38 = 255</c>).
        /// </summary>
        public static Color SteadyLightColor(byte hue, byte saturation, float lightBrightness)
        {
            Color c = HsvToRgb(hue, saturation);
            float scale = Mathf.Max(0f, lightBrightness) / 255f;
            return new Color(c.r * scale, c.g * scale, c.b * scale, 1f);
        }

        /// <summary>
        /// URP <see cref="Light.intensity"/> for dynamic lights sampled by
        /// <c>L2UnrealAttenuation.hlsl</c> (×2 cubic, not 1/r²). Color is normalized
        /// onto <see cref="Light.color"/>; intensity is peak(Color).
        /// </summary>
        public static float UrpPunctualIntensity(Color steadyColor)
        {
            return Mathf.Max(steadyColor.r, Mathf.Max(steadyColor.g, steadyColor.b));
        }

        /// <summary>World attenuation radius in Unity meters.</summary>
        public static float WorldLightRadiusMeters(float lightRadius)
        {
            float ueCm = 25f * (lightRadius + 1f);
            return ueCm * L2.Core.Coords.UeCoords.UnrealUnitToMeter;
        }

        /// <summary>Map UE LightCone (1–255) to URP spot outer angle degrees.</summary>
        public static float SpotOuterAngleDegrees(int lightCone)
        {
            if (lightCone <= 0) return 45f;
            return Mathf.Clamp(lightCone / 255f * 90f, 5f, 89f);
        }
    }
}
