using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// Interlude <c>FDynamicLight::SampleIntensity</c> (<c>1030ee03</c>) /
    /// <c>FUN_10670550</c> (<c>10670550</c>) evaluated in Unity world space.
    /// Positions/normals must already be Unity (UE Z-up → Y-up + X flip done at convert).
    /// </summary>
    public static class L2Ue2LightEval
    {
        public const int LeNonIncidence = 13;
        public const int LeCylinder = 17;
        public const int LeQuadraticNonIncidence = 20;

        /// <summary>UT2 <c>UnRenderLight.cpp</c> NonIncidence / Quadratic uses 1.02.</summary>
        public const float NonIncidenceBias = 1.02f;

        [System.Serializable]
        public struct Source
        {
            public Vector3 Position;
            public Vector3 Direction;
            public Color Color;
            public float Radius;
            public int LightEffect;
            public int LightCone;
            public bool Realtime;
        }

        public static Source FromMapLight(
            Vector3 positionUnity,
            Quaternion rotationUnity,
            Color steadyColor,
            float radiusMeters,
            int lightEffect,
            int lightCone,
            bool realtime)
        {
            return new Source
            {
                Position = positionUnity,
                Direction = rotationUnity * Vector3.forward,
                Color = steadyColor,
                Radius = Mathf.Max(0f, radiusMeters),
                LightEffect = lightEffect,
                LightCone = lightCone,
                Realtime = realtime,
            };
        }

        /// <summary>
        /// <c>Color * SampleIntensity</c> — UT2 <c>FDynamicLight::SampleLight</c> (unclamped float).
        /// </summary>
        public static Color SampleLight(in Source light, Vector3 samplePos, Vector3 sampleNormal)
        {
            float i = SampleIntensity(in light, samplePos, sampleNormal);
            if (i <= 0f) return Color.black;
            return new Color(light.Color.r * i, light.Color.g * i, light.Color.b * i, 1f);
        }

        /// <summary>
        /// <c>FColor(FPlane)</c> clamps each channel to 0–1
        /// (<c>UnRenderResource.h</c>), then saturating byte add in the baker.
        /// </summary>
        public static Color SampleLightFColor(in Source light, Vector3 samplePos, Vector3 sampleNormal)
        {
            Color c = SampleLight(in light, samplePos, sampleNormal);
            return new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), 1f);
        }

        public static float SampleIntensity(in Source light, Vector3 samplePos, Vector3 sampleNormal)
        {
            int fx = light.LightEffect;
            if (fx == L2Ue2LightColor.LeSunlight)
            {
                float d = Vector3.Dot(light.Direction, sampleNormal);
                return d < 0f ? d * -2f : 0f;
            }

            Vector3 lightVector = light.Position - samplePos;
            float distSq = lightVector.sqrMagnitude;
            float dist = Mathf.Sqrt(distSq);
            float radius = light.Radius;

            if (fx == LeCylinder)
            {
                if (dist >= radius) return 0f;
                float horizSq = lightVector.x * lightVector.x + lightVector.z * lightVector.z;
                return Mathf.Max(0f, 1f - horizSq / (radius * radius)) * 2f;
            }

            if (fx == LeNonIncidence)
            {
                if (Vector3.Dot(lightVector, sampleNormal) <= 0f || dist >= radius) return 0f;
                return Mathf.Sqrt(Mathf.Max(0f, NonIncidenceBias - dist / radius)) * 2f;
            }

            if (fx == LeQuadraticNonIncidence)
            {
                float r2 = radius * radius;
                if (Vector3.Dot(lightVector, sampleNormal) <= 0f || distSq >= r2) return 0f;
                return (NonIncidenceBias - distSq / r2) * 2f;
            }

            float baseAtten = UnrealAttenuation(dist, radius, lightVector, sampleNormal);
            if (fx != L2Ue2LightColor.LeSpotlight && fx != L2Ue2LightColor.LeStaticSpot)
                return baseAtten;

            if (baseAtten <= 0f) return 0f;
            return SpotFalloff(in light, lightVector, dist, distSq) * baseAtten;
        }

        /// <summary>
        /// <c>FUN_10670550</c> / UT2 <c>UnrealAttenuation</c>.
        /// <c>2 * |L·N|/R * (2A³−3A²+1) / A</c> → <c>2 * NdotL * cubic(A)</c> for unnormalized L.
        /// </summary>
        public static float UnrealAttenuation(
            float distance, float radius, Vector3 lightVector, Vector3 normal)
        {
            if (radius <= 1e-8f || distance > radius) return 0f;
            if (Vector3.Dot(lightVector, normal) <= 0f) return 0f;

            if (distance < 1e-4f)
                return 2f * Mathf.Max(0f, Vector3.Dot(normal, lightVector.normalized));

            float a = distance / radius;
            float b = 2f * a * a * a - 3f * a * a + 1f;
            float c = Mathf.Abs(Vector3.Dot(lightVector, normal) / radius);
            return 2f * (b / a) * c;
        }

        /// <summary>Distance-only factor <c>2 * cubic(A)</c> for URP (NdotL applied by the shader).</summary>
        public static float UnrealDistanceFactor(float distance, float radius)
        {
            if (radius <= 1e-8f || distance >= radius) return 0f;
            float a = distance / radius;
            float b = 2f * a * a * a - 3f * a * a + 1f;
            return 2f * b;
        }

        static float SpotFalloff(in Source light, Vector3 lightVector, float distance, float distSq)
        {
            float sine = 1f - light.LightCone / 256f;
            float denom = 1f - sine;
            if (denom < 1e-5f) return 0f;
            float rSine = 1f / denom;
            float sineRSine = sine * rSine;
            float vDotV = Vector3.Dot(-lightVector, light.Direction);
            if (vDotV <= 0f || vDotV * vDotV <= sine * sine * distSq) return 0f;
            float t = vDotV * rSine / Mathf.Max(distance, 1e-5f) - sineRSine;
            return t * t;
        }
    }
}
