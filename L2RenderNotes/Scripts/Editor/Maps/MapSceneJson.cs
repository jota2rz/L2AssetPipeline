using System;
using UnityEngine;

namespace L2.Editor.Maps
{
    /// <summary>
    /// DTOs for P1.8 <c>*.scene.json</c> (camelCase fields for <see cref="JsonUtility"/>).
    /// </summary>
    [Serializable]
    public sealed class MapSceneJson
    {
        public string mapName;
        public string packageVersion;
        public MapVec3Json originUe;
        public MapVec3Json originUnityMeters;
        public MapStaticMeshJson[] staticMeshes;
        public MapBrushJson[] brushes;
        public string[] polysMeshes;
        public string bspMesh;
        /// <summary>UE Level <c>UModel</c> object name (usually <c>Model</c>).</summary>
        public string bspModelName;
        /// <summary>FakeBackdrop / <c>L2_Skies.*</c> mesh for SkyZone backdrop (not in world bsp).</summary>
        public string skyMesh;
        public MapZoneJson[] zones;
        /// <summary>UNR lights including <c>NSun</c> / <c>NMoon</c> (DT_Sun celestials).</summary>
        public MapLightJson[] lights;
        public int skinOverrideCount;
        public MapTerrainJson terrain;
    }

    [Serializable]
    public sealed class MapLightJson
    {
        public string name;
        public string actorClass;
        public MapVec3Json locationUe;
        public MapVec3Json locationUnity;
        /// <summary>NSun/NMoon Radius (UE cm). Default 32768 when omitted.</summary>
        public float radius;
        public float latitude;
        public float longitude;
        public float limitMaxRadius;
        /// <summary>NSun SunScale or NMoon MoonScale.</summary>
        public float celestialScale;

        // P6.2-01 ALight props (optional on older exports).
        public int lightType;
        public int lightEffect;
        public float lightBrightness;
        public float lightRadius;
        public int lightHue;
        public int lightSaturation;
        public int lightCone;
        public int lightPeriod;
        public int lightPhase;
        public int pitch;
        public int yaw;
        public int roll;
        public bool sunlightColor;
        public bool timeLight;
        public bool specialLit;
        public bool dynamicLight;
    }

    [Serializable]
    public sealed class MapZoneJson
    {
        public string name;
        public string actorClass;
        public MapVec3Json locationUe;
        public MapVec3Json locationUnity;
        /// <summary>UE <c>ZoneInfo.KillZ</c> (cm). Default −10000 when ZoneInfo*.</summary>
        public float killZ;
        /// <summary>UE <c>ZoneInfo.bSoftKillZ</c>.</summary>
        public bool softKillZ;
        /// <summary>UE <c>ZoneInfo.bDistanceFog</c>.</summary>
        public bool distanceFog;
        /// <summary>UE <c>ZoneInfo.bClearToFogColor</c>.</summary>
        public bool clearToFogColor;
        public float distanceFogColorR = 128f / 255f;
        public float distanceFogColorG = 128f / 255f;
        public float distanceFogColorB = 128f / 255f;
        /// <summary>UE cm.</summary>
        public float distanceFogStart = 3000f;
        /// <summary>UE cm.</summary>
        public float distanceFogEnd = 8000f;
        /// <summary>UE <c>AmbientBrightness</c> 0–255. Omitted = 0.</summary>
        public int ambientBrightness;
        public int ambientHue;
        /// <summary>UE default 255 (ZoneInfo.uc).</summary>
        public int ambientSaturation = 255;
        /// <summary>L2 <c>bSunAffect</c>. ZoneInfo default true; maze zones author false.</summary>
        public bool sunAffect = true;
    }

    [Serializable]
    public sealed class MapTerrainJson
    {
        public string name;
        public string terrainMap;
        public MapVec3Json terrainScaleUe;
        public MapVec3Json locationUe;
        public MapVec3Json locationUnity;
        public int mapX;
        public int mapY;
        public int generatedSectorCounter = 256;
        public int heightmapResolution;
        public string heightmapR16;
        public MapVec3Json sizeUnityMeters;
        public MapVec3Json positionUnityMeters;
        public MapTerrainLayerJson[] layers;
        public MapTerrainDecoLayerJson[] decoLayers;
        /// <summary>Relative path to UE2 QuadVisibilityBitmap LE int32 DWORDs.</summary>
        public string quadVisibilityI32;
        public int invisibleQuadCount;
    }

    [Serializable]
    public sealed class MapTerrainLayerJson
    {
        public string texture;
        public string alphaMap;
        public string diffusePng;
        public string alphaPng;
        public float uScale = 1f;
        public float vScale = 1f;
    }

    [Serializable]
    public sealed class MapTerrainDecoLayerJson
    {
        public string staticMesh;
        public string densityMap;
        public string densityPng;
        public string meshGlb;
        public bool showOnTerrain = true;
        public float densityMultiplier = 1f;
        public float densityMin = 1f;
        public float densityMax = 1f;
        public int maxPerQuad;
        public int seed;
        public float fadeoutRadius;
        public bool randomYaw = true;
        public bool alignToTerrain = true;
        public float scaleMinX = 1f;
        public float scaleMaxX = 1f;
        public float scaleMinY = 1f;
        public float scaleMaxY = 1f;
    }

    [Serializable]
    public sealed class MapVec3Json
    {
        public float x;
        public float y;
        public float z;

        public Vector3 ToVector3() => new Vector3(x, y, z);
    }

    [Serializable]
    public sealed class MapStaticMeshJson
    {
        public string name;
        public string staticMesh;
        public string actorClass;
        public MapVec3Json locationUe;
        public MapVec3Json locationUnity;
        public int pitch;
        public int yaw;
        public int roll;
        public MapVec3Json rotationUnityEuler;
        public float drawScale = 1f;
        public MapVec3Json drawScale3D;
        public MapSkinJson[] skins;
        public string meshGlb;
        /// <summary>UE <c>bHidden</c> — place but start with renderers disabled.</summary>
        public bool hidden;
        /// <summary>L2 TextureModifyinfo when non-default.</summary>
        public MapTexModifyJson texModifyInfo;
    }

    [Serializable]
    public sealed class MapTexModifyJson
    {
        public bool useModify;
        public bool twoSide;
        public bool alphaBlend;
        public byte colorR = 255;
        public byte colorG = 255;
        public byte colorB = 255;
        public byte colorA = 255;
        public int alphaOp;
        public int colorOp;
    }

    [Serializable]
    public sealed class MapSkinJson
    {
        public int slot;
        public string material;
    }

    [Serializable]
    public sealed class MapBrushJson
    {
        public string name;
        public string model;
        public string polys;
        public string csgOper;
        public uint polyFlags;
        public MapVec3Json locationUe;
        public MapVec3Json locationUnity;
        public MapVec3Json prePivotUe;
        public string geometryGlb;
    }
}
