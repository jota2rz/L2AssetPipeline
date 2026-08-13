using UnityEngine;

namespace L2.Gameplay.Maps
{
    /// <summary>
    /// Interlude <c>Env.int</c> + <c>timeenv*.int</c> JSON (P6.1-02).
    /// Colors sampled by hour; <c>UL2NEnvManager::GetEnvColor</c> lerps adjacent T keys.
    /// </summary>
    [System.Serializable]
    public sealed class L2EnvFile
    {
        public L2EnvSetupJson setup;
        public L2TimeEnvJson[] timeEnvs;

        public const string DefaultAssetPath = "Assets/_Project/Data/Env/env.json";

        public L2TimeEnvJson FindTimeEnv(int envType)
        {
            if (timeEnvs == null || timeEnvs.Length == 0)
                return null;
            for (int i = 0; i < timeEnvs.Length; i++)
            {
                if (timeEnvs[i] != null && timeEnvs[i].envType == envType)
                    return timeEnvs[i];
            }

            return timeEnvs[0];
        }

        public static Color SampleColor(L2EnvColorKeyJson[] keys, float hour)
        {
            if (keys == null || keys.Length == 0)
                return Color.white;
            if (keys.Length == 1)
                return keys[0].ToColor();

            hour = Repeat24(hour);
            int i0 = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i].t <= hour)
                    i0 = i;
            }

            int i1 = (i0 + 1) % keys.Length;
            float t0 = keys[i0].t;
            float t1 = keys[i1].t;
            if (i1 == 0)
                t1 += 24f;
            if (hour < t0)
                hour += 24f;

            float span = t1 - t0;
            float u = span > 1e-5f ? Mathf.Clamp01((hour - t0) / span) : 0f;
            return Color.Lerp(keys[i0].ToColor(), keys[i1].ToColor(), u);
        }

        public static float SampleScale(L2EnvScaleKeyJson[] keys, float hour)
        {
            if (keys == null || keys.Length == 0)
                return 1f;
            if (keys.Length == 1)
                return keys[0].s;

            hour = Repeat24(hour);
            int i0 = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i].t <= hour)
                    i0 = i;
            }

            int i1 = (i0 + 1) % keys.Length;
            float t0 = keys[i0].t;
            float t1 = keys[i1].t;
            if (i1 == 0)
                t1 += 24f;
            if (hour < t0)
                hour += 24f;

            float span = t1 - t0;
            float u = span > 1e-5f ? Mathf.Clamp01((hour - t0) / span) : 0f;
            return Mathf.Lerp(keys[i0].s, keys[i1].s, u);
        }

        static float Repeat24(float hour)
        {
            hour %= 24f;
            if (hour < 0f)
                hour += 24f;
            return hour;
        }
    }

    [System.Serializable]
    public sealed class L2EnvSetupJson
    {
        public bool isClock;
        public float startTime;
        public float timeRatio = 1f;
        public string skyBox;
        public string hazeRing;
        public int numCloudColor;
        public string[] clouds;
        public int timeEnvFileNum;
        public string[] timeEnvFiles;
        /// <summary>Env.int SlopeSunAngle — degrees; ANSun rotates around UE X.</summary>
        public float slopeSunAngle = 30f;
        public float shadowTick = 0.1f;
        public float staticLightingAdjust = 4f;
    }

    [System.Serializable]
    public sealed class L2TimeEnvJson
    {
        public int envType;
        public string sourceFile;
        public L2EnvColorKeyJson[] skyBoxColor;
        public L2EnvColorKeyJson[] hazeRingColor;
        public L2EnvColorKeyJson[] cloudColor1;
        public L2EnvColorKeyJson[] cloudColor2;
        public L2EnvColorKeyJson[] cloudColor3;
        public L2EnvColorKeyJson[] sunColor;
        public L2EnvScaleKeyJson[] sunScale;
        public L2EnvColorKeyJson[] moonColor;
        public L2EnvScaleKeyJson[] moonScale;

        public L2EnvColorKeyJson[] CloudKeys(int layer) => layer switch
        {
            1 => cloudColor2,
            2 => cloudColor3,
            _ => cloudColor1,
        };
    }

    [System.Serializable]
    public sealed class L2EnvColorKeyJson
    {
        public float t;
        public int r;
        public int g;
        public int b;

        public Color ToColor() => new Color(r / 255f, g / 255f, b / 255f, 1f);
    }

    [System.Serializable]
    public sealed class L2EnvScaleKeyJson
    {
        public float t;
        public float s;
    }
}
