using System.Collections.Generic;

namespace L2.Convert.MaterialMeta;

/// <summary>
/// Complete material metadata extracted from a UTX package.
/// Contains all Shader, Combiner, TexEnvMap, ConstantColor, and modifier exports
/// with their texture references, blend modes, and parameters.
/// </summary>
public sealed class PackageMaterialMeta
{
    public string PackageName { get; set; } = string.Empty;
    public string PackagePath { get; set; } = string.Empty;
    public List<ShaderInfo> Shaders { get; set; } = new();
    public List<CombinerInfo> Combiners { get; set; } = new();
    public List<TexEnvMapInfo> TexEnvMaps { get; set; } = new();
    public List<CubemapInfo> Cubemaps { get; set; } = new();
    public List<ConstantColorInfo> ConstantColors { get; set; } = new();
    public List<FinalBlendInfo> FinalBlends { get; set; } = new();
    public List<TexModifierInfo> TexModifiers { get; set; } = new();

    /// <summary>
    /// Lookup: material export name → list of texture file references (TGA filenames).
    /// Built after parsing all exports by following the material graph.
    /// </summary>
    public Dictionary<string, List<string>> MaterialTextureMap { get; set; } = new();

    /// <summary>
    /// Lookup: material export name → blend mode for that material layer.
    /// </summary>
    public Dictionary<string, MaterialBlendInfo> MaterialBlends { get; set; } = new();
}

/// <summary>
/// Blend information for a material.
/// </summary>
public sealed class MaterialBlendInfo
{
    public string BlendMode { get; set; } = "Modulate"; // Modulate, Add, Alpha, Translucent, etc.
    public string? FrameBufferBlend { get; set; }
    public bool TwoSided { get; set; }
    public bool AlphaTest { get; set; }
    public byte AlphaRef { get; set; }
    public bool ZWrite { get; set; } = true;
    public bool ZTest { get; set; } = true;
}

/// <summary>
/// A Shader export. Contains texture slots for diffuse, opacity, specular, detail, normal, etc.
/// </summary>
public sealed class ShaderInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    // Texture references (resolved names like "package.texture_name")
    public string? Diffuse { get; set; }
    public string? Opacity { get; set; }
    public string? Specular { get; set; }
    public string? SpecularityMask { get; set; }
    public string? SelfIllumination { get; set; }
    public string? SelfIlluminationMask { get; set; }
    public string? Detail { get; set; }
    public string? NormalMap { get; set; }

    // Parameters
    public float DetailScale { get; set; } = 8.0f;
    public float BumpOffsetScaleFactor { get; set; }
    public float BumpOffsetBiasFactor { get; set; }

    // Blend / Render state
    public string OutputBlending { get; set; } = "OB_Normal"; // OB_Normal, OB_Masked, OB_Modulate, OB_Translucent, etc.
    public bool TwoSided { get; set; }
    public bool Wireframe { get; set; }
    public bool ModulateStaticLighting2X { get; set; }
    public bool PerformLightingOnSpecularPass { get; set; }
    // L2 Shader.uc / UObject default is false (defaultproperties only sets DetailScale).
    public bool ZWrite { get; set; }
    public bool AlphaTest { get; set; }
    public byte AlphaRef { get; set; }

    // UTexture surface flags (Texture.uc / UnTex.h) — set on synthetic Texture→Shader entries
    public bool BMasked { get; set; }
    public bool BAlphaTexture { get; set; }
    /// <summary>UE2 ETextureFormat when known (3 = TEXF_DXT1).</summary>
    public byte? TextureFormat { get; set; }

    // Computed: which TGA files this shader references
    public List<string> TextureFiles { get; set; } = new();
}

/// <summary>
/// A Combiner export. Combines multiple materials with blend operations.
/// </summary>
public sealed class CombinerInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    // Material references
    public string? Material1 { get; set; }
    public string? Material2 { get; set; }
    public string? Mask { get; set; }

    // Operations
    public string CombineOperation { get; set; } = "CO_Multiply";
    public string AlphaOperation { get; set; } = "AO_Use_Mask";

    // Flags
    public bool InvertMask { get; set; }
    public bool Modulate2X { get; set; }
    public bool Modulate4X { get; set; }
}

/// <summary>
/// A TexEnvMap export. Environment cube map reflections.
/// </summary>
public sealed class TexEnvMapInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    public string EnvMapType { get; set; } = "EM_WorldSpace";
    public string? Material { get; set; }
    public string TexCoordSource { get; set; } = "TCS_Stream0";
    public string TexCoordCount { get; set; } = "TCN_2DCoords";
}

/// <summary>
/// A UCubemap export — six face Texture refs (UE2 <c>UCubemap.Faces[6]</c>).
/// </summary>
public sealed class CubemapInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    /// <summary>Face textures in UE order: +X −X +Y −Y +Z −Z (indices 0..5).</summary>
    public string?[] Faces { get; set; } = new string?[6];
}

/// <summary>
/// A ConstantColor export. Simple RGBA color values.
/// </summary>
public sealed class ConstantColorInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    public float R { get; set; }
    public float G { get; set; }
    public float B { get; set; }
    public float A { get; set; } = 1.0f;
}

/// <summary>
/// A FinalBlend export. Controls framebuffer blending for the material chain.
/// </summary>
public sealed class FinalBlendInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }

    public string FrameBufferBlending { get; set; } = "FB_Overwrite";
    public bool ZWrite { get; set; } = true;
    public bool ZTest { get; set; } = true;
    public bool AlphaTest { get; set; }
    public byte AlphaRef { get; set; }
    public bool TwoSided { get; set; }
    public string? Material { get; set; }
}

/// <summary>
/// A TexModifier export (TexPanner, TexOscillator, TexRotator, TexScaler).
/// </summary>
public sealed class TexModifierInfo
{
    public string Name { get; set; } = string.Empty;
    public int ExportIndex { get; set; }
    public string ModifierType { get; set; } = string.Empty;  // TexPanner, TexOscillator, TexRotator, TexScaler
    public string? Material { get; set; }
    public string TexCoordSource { get; set; } = "TCS_Stream0";

    // TexPanner
    public float PanRate { get; set; }
    public int PanYaw { get; set; }
    public int PanPitch { get; set; }
    public int PanRoll { get; set; }

    // TexOscillator
    public float UOscillationRate { get; set; }
    public float VOscillationRate { get; set; }
    public float UOscillationAmplitude { get; set; }
    public float VOscillationAmplitude { get; set; }
    public float UOscillationPhase { get; set; }
    public float VOscillationPhase { get; set; }
    public string UOscillationType { get; set; } = "OT_Pan";
    public string VOscillationType { get; set; } = "OT_Pan";

    // TexRotator
    public string TexRotationType { get; set; } = "TR_FixedRotation";
    public int RotationYaw { get; set; }
    public int RotationPitch { get; set; }
    public int RotationRoll { get; set; }

    // Common
    public float UOffset { get; set; }
    public float VOffset { get; set; }
    public float UScale { get; set; } = 1.0f;
    public float VScale { get; set; } = 1.0f;

    /// <summary>ColorModifier <c>Color</c> (BGRA → RGBA 0–1). Null when not authored / not ColorModifier.</summary>
    public float? ColorR { get; set; }
    public float? ColorG { get; set; }
    public float? ColorB { get; set; }
    public float? ColorA { get; set; }
    /// <summary>ColorModifier <c>RenderTwoSided</c> (default true in UT2).</summary>
    public bool? RenderTwoSided { get; set; }
    /// <summary>ColorModifier <c>AlphaBlend</c> (default true in UT2).</summary>
    public bool? AlphaBlend { get; set; }
}