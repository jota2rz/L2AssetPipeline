using L2.Core.Coords;
using L2.UnrealPackageReader;

namespace L2.Convert.Map;

public sealed class Vec3Dto
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public sealed class SkinSlotDto
{
    public int Slot { get; set; }
    public string? Material { get; set; }
}

/// <summary>L2 <c>TextureModifyinfo</c> (Actor.uc / UnL2Support.h) — only when non-default.</summary>
public sealed class TexModifyInfoDto
{
    public bool UseModify { get; set; }
    public bool TwoSide { get; set; }
    public bool AlphaBlend { get; set; }
    public byte ColorR { get; set; } = 255;
    public byte ColorG { get; set; } = 255;
    public byte ColorB { get; set; } = 255;
    public byte ColorA { get; set; } = 255;
    public int AlphaOp { get; set; }
    public int ColorOp { get; set; }
}

public sealed class StaticMeshActorDto
{
    public string Name { get; set; } = "";
    public string StaticMesh { get; set; } = "";
    public string ActorClass { get; set; } = "Engine.StaticMeshActor";
    public Vec3Dto LocationUe { get; set; } = new();
    public Vec3Dto LocationUnity { get; set; } = new();
    public int Pitch { get; set; }
    public int Yaw { get; set; }
    public int Roll { get; set; }
    public Vec3Dto RotationUnityEuler { get; set; } = new();
    public float DrawScale { get; set; } = 1f;
    public Vec3Dto? DrawScale3D { get; set; }
    public List<SkinSlotDto> Skins { get; set; } = new();
    public string? MeshGlb { get; set; }
    /// <summary>UE <c>bHidden</c> — place in Unity but start with renderers off (can unhide at runtime).</summary>
    public bool? Hidden { get; set; }
    public TexModifyInfoDto? TexModifyInfo { get; set; }
}

public sealed class BrushActorDto
{
    public string Name { get; set; } = "";
    public string? Model { get; set; }
    public string? Polys { get; set; }
    public string? CsgOper { get; set; }
    public uint PolyFlags { get; set; }
    public Vec3Dto? LocationUe { get; set; }
    public Vec3Dto? LocationUnity { get; set; }
    public Vec3Dto? PrePivotUe { get; set; }
    public string? GeometryGlb { get; set; }
}

public sealed class ZoneActorDto
{
    public string Name { get; set; } = "";
    public string ActorClass { get; set; } = "";
    public Vec3Dto? LocationUe { get; set; }
    public Vec3Dto? LocationUnity { get; set; }
    /// <summary>UE <c>ZoneInfo.KillZ</c> — pawn fell-out plane (default −10000). Not a BSP cull.</summary>
    public float? KillZ { get; set; }
    /// <summary>UE <c>ZoneInfo.bSoftKillZ</c>.</summary>
    public bool? SoftKillZ { get; set; }
    /// <summary>UE <c>ZoneInfo.bDistanceFog</c>.</summary>
    public bool? DistanceFog { get; set; }
    /// <summary>UE <c>ZoneInfo.bClearToFogColor</c>.</summary>
    public bool? ClearToFogColor { get; set; }
    /// <summary>UE <c>DistanceFogColor</c> RGB 0–1 (FColor).</summary>
    public float? DistanceFogColorR { get; set; }
    public float? DistanceFogColorG { get; set; }
    public float? DistanceFogColorB { get; set; }
    /// <summary>UE <c>DistanceFogStart</c> (Unreal units / cm).</summary>
    public float? DistanceFogStart { get; set; }
    /// <summary>UE <c>DistanceFogEnd</c> (Unreal units / cm).</summary>
    public float? DistanceFogEnd { get; set; }
    /// <summary>UE <c>ZoneInfo.AmbientBrightness</c> (byte). Omitted = 0.</summary>
    public byte? AmbientBrightness { get; set; }
    /// <summary>UE <c>ZoneInfo.AmbientHue</c>.</summary>
    public byte? AmbientHue { get; set; }
    /// <summary>UE <c>ZoneInfo.AmbientSaturation</c>. Omitted = 255.</summary>
    public byte? AmbientSaturation { get; set; }
    /// <summary>
    /// L2 <c>Actor.bSunAffect</c>. ZoneInfo.uc default true; maze zones author false.
    /// Null = class default (true for ZoneInfo).
    /// </summary>
    public bool? SunAffect { get; set; }
}

public sealed class LightActorDto
{
    public string Name { get; set; } = "";
    public string ActorClass { get; set; } = "";
    public Vec3Dto? LocationUe { get; set; }
    public Vec3Dto? LocationUnity { get; set; }

    /// <summary>NSun/NMoon <c>Radius</c> (UE cm). Default 32768.</summary>
    public float? Radius { get; set; }
    /// <summary>Authored seed; live lat/long overwritten by <c>GetSun/MoonModifierInfo</c>.</summary>
    public float? Latitude { get; set; }
    public float? Longitude { get; set; }
    public float? LimitMaxRadius { get; set; }
    /// <summary>NSun <c>SunScale</c> or NMoon <c>MoonScale</c> (actor Display scale).</summary>
    public float? CelestialScale { get; set; }

    // ALight / Engine.Light (P6.2-01) — raw UE props; RGB conversion in Unity P6.2-02.
    public int? LightType { get; set; }
    public int? LightEffect { get; set; }
    public float? LightBrightness { get; set; }
    public float? LightRadius { get; set; }
    public int? LightHue { get; set; }
    public int? LightSaturation { get; set; }
    public int? LightCone { get; set; }
    public int? LightPeriod { get; set; }
    public int? LightPhase { get; set; }
    public int? Pitch { get; set; }
    public int? Yaw { get; set; }
    public int? Roll { get; set; }
    public Vec3Dto? RotationUnityEuler { get; set; }
    public bool? SunlightColor { get; set; }
    public bool? TimeLight { get; set; }
    public float? LightOnTime { get; set; }
    public float? LightOffTime { get; set; }
    public bool? SpecialLit { get; set; }
    public bool? DynamicLight { get; set; }
}

public sealed class TerrainDecoLayerDto
{
    public string? StaticMesh { get; set; }
    public string? DensityMap { get; set; }
    public string? DensityPng { get; set; }
    public string? ScaleMap { get; set; }
    public string? ColorMap { get; set; }
    public float ScaleMultiplier { get; set; } = 1f;
    public float DensityMultiplier { get; set; } = 1f;
    public float DensityMin { get; set; } = 1f;
    public float DensityMax { get; set; } = 1f;
    public int MaxPerQuad { get; set; }
    public int Seed { get; set; }
    public float FadeoutRadius { get; set; }
    public bool RandomYaw { get; set; } = true;
    public bool AlignToTerrain { get; set; } = true;
    public bool ShowOnTerrain { get; set; } = true;
    public string? MeshGlb { get; set; }
    public float ScaleMinX { get; set; } = 1f;
    public float ScaleMaxX { get; set; } = 1f;
    public float ScaleMinY { get; set; } = 1f;
    public float ScaleMaxY { get; set; } = 1f;
}

public sealed class TerrainLayerDto
{
    public string? Texture { get; set; }
    public string? AlphaMap { get; set; }
    public string? DiffusePng { get; set; }
    public string? AlphaPng { get; set; }
    public float UScale { get; set; } = 1f;
    public float VScale { get; set; } = 1f;
}

public sealed class TerrainInfoDto
{
    public string Name { get; set; } = "TerrainInfo0";
    public string? TerrainMap { get; set; }
    public Vec3Dto TerrainScaleUe { get; set; } = new();
    public Vec3Dto LocationUe { get; set; } = new();
    public Vec3Dto LocationUnity { get; set; } = new();
    public int MapX { get; set; }
    public int MapY { get; set; }
    public int GeneratedSectorCounter { get; set; } = 256;
    public int HeightmapResolution { get; set; }
    /// <summary>Raw little-endian ushort heights, UE top-down row-major (y=0 first).</summary>
    public string? HeightmapR16 { get; set; }
    public Vec3Dto SizeUnityMeters { get; set; } = new();
    public Vec3Dto PositionUnityMeters { get; set; } = new();
    public List<TerrainLayerDto> Layers { get; set; } = new();
    /// <summary>UE2 <c>DecoLayers[]</c> — procedural ground grass/foliage (P6.5-01).</summary>
    public List<TerrainDecoLayerDto> DecoLayers { get; set; } = new();

    /// <summary>
    /// UE2 <c>QuadVisibilityBitmap</c> as little-endian int32 DWORDs
    /// (<c>BitmapSize = HeightmapX*HeightmapY/32</c>). Bit set = quad visible;
    /// bit index = <c>x + y * HeightmapX</c>.
    /// </summary>
    public string? QuadVisibilityI32 { get; set; }

    /// <summary>Number of quads with visibility bit cleared (holes / apertures).</summary>
    public int InvisibleQuadCount { get; set; }
}

public sealed class MapSceneDto
{
    public string MapName { get; set; } = "";
    public string PackageVersion { get; set; } = "";
    public Vec3Dto? OriginUe { get; set; }
    public Vec3Dto? OriginUnityMeters { get; set; }
    public List<StaticMeshActorDto> StaticMeshes { get; set; } = new();
    public List<BrushActorDto> Brushes { get; set; } = new();
    public List<ZoneActorDto> Zones { get; set; } = new();
    public List<LightActorDto> Lights { get; set; } = new();
    public List<string> PolysMeshes { get; set; } = new();
    public string? BspMesh { get; set; }
    /// <summary>UE Level <c>UModel</c> object name (usually <c>Model</c>).</summary>
    public string? BspModelName { get; set; }
    /// <summary>FakeBackdrop / <c>L2_Skies.*</c> faces for SkyZone backdrop (not in world bsp).</summary>
    public string? SkyMesh { get; set; }
    public int SkinOverrideCount { get; set; }
    public TerrainInfoDto? Terrain { get; set; }
}

/// <summary>UE Rotator helpers — 65536 units = 360°. Delegates to <see cref="UeCoords"/>.</summary>
public static class UeRotator
{
    public const float UnitsPerDegree = 65536f / 360f;

    /// <summary>
    /// UE Pitch/Yaw/Roll → Unity Euler degrees for our (X,Z,Y)*0.01 basis (not gawric 52.5).
    /// Prefer applying quaternion from Pitch/Yaw/Roll ints in Unity.
    /// </summary>
    public static void ToUnityEuler(int pitch, int yaw, int roll, out float ux, out float uy, out float uz)
    {
        UeCoords.RotatorToUnityEulerDegrees(pitch, yaw, roll, out ux, out uy, out uz);
    }

    public static Vec3Dto ToUnityEulerDto(int pitch, int yaw, int roll)
    {
        ToUnityEuler(pitch, yaw, roll, out float x, out float y, out float z);
        return new Vec3Dto { X = x, Y = y, Z = z };
    }
}

public static class UeVec
{
    public static Vec3Dto ToUnityMeters(float x, float y, float z)
    {
        UeCoords.PositionToUnityMeters(x, y, z, out float ux, out float uy, out float uz);
        return new Vec3Dto { X = ux, Y = uy, Z = uz };
    }

    public static Vec3Dto Ue(float x, float y, float z) => new() { X = x, Y = y, Z = z };
}
