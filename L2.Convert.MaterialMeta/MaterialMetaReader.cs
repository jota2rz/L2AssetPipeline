using System;
using System.Collections.Generic;
using System.IO;
using L2.UnrealPackageReader;

namespace L2.Convert.MaterialMeta;

/// <summary>
/// Reads material metadata (Shader, Combiner, TexEnvMap, etc.) from UTX packages.
/// Uses tagged property parsing to extract texture references, blend modes, and parameters.
/// </summary>
public sealed class MaterialMetaReader
{
    private readonly UnrealPackage _pkg;
    /// <summary>
    /// Import Texture/Cubemap leaves as <c>FilePackage.ObjectName</c> (UModel loads these
    /// across packages). Used by MaterialTextureMap flatten.
    /// </summary>
    private readonly HashSet<string> _importTextureLeaves = new(StringComparer.OrdinalIgnoreCase);

    public MaterialMetaReader(UnrealPackage pkg)
    {
        _pkg = pkg;
    }

    /// <summary>
    /// Reads all material metadata from the package.
    /// Handles Shader, Combiner, TexEnvMap, ConstantColor, FinalBlend, and TexModifier exports.
    /// </summary>
    public PackageMaterialMeta ReadAll()
    {
        var meta = new PackageMaterialMeta
        {
            PackageName = Path.GetFileNameWithoutExtension(_pkg.FilePath ?? "unknown"),
            PackagePath = _pkg.FilePath ?? string.Empty,
        };

        for (int i = 0; i < _pkg.Exports.Count; i++)
        {
            var export = _pkg.Exports[i];
            string className = _pkg.ResolveObjectIndex(export.ClassIndex);
            string exportName = _pkg.GetName(export.ObjectNameIndex);

            if (className.Contains("Shader", StringComparison.OrdinalIgnoreCase) &&
                !className.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
            {
                var shader = ReadShader(export, exportName, i);
                if (shader != null) meta.Shaders.Add(shader);
            }
            else if (className.Contains("Texture", StringComparison.OrdinalIgnoreCase))
            {
                // Texture-class exports: name IS the PNG leaf. Surface flags
                // (bMasked / bAlphaTexture / bTwoSided) drive alpha like Interlude SetSimpleMaterial.
                meta.Shaders.Add(ReadTextureAsShader(export, exportName, i));
            }
            else if (className.Contains("Combiner", StringComparison.OrdinalIgnoreCase))
            {
                var combiner = ReadCombiner(export, exportName, i);
                if (combiner != null) meta.Combiners.Add(combiner);
            }
            else if (className.Contains("TexEnvMap", StringComparison.OrdinalIgnoreCase))
            {
                var envMap = ReadTexEnvMap(export, exportName, i);
                if (envMap != null) meta.TexEnvMaps.Add(envMap);
            }
            else if (className.Contains("Cubemap", StringComparison.OrdinalIgnoreCase))
            {
                var cube = ReadCubemap(export, exportName, i);
                if (cube != null) meta.Cubemaps.Add(cube);
            }
            else if (className.Contains("ConstantColor", StringComparison.OrdinalIgnoreCase))
            {
                var color = ReadConstantColor(export, exportName, i);
                if (color != null) meta.ConstantColors.Add(color);
            }
            else if (className.Contains("FinalBlend", StringComparison.OrdinalIgnoreCase))
            {
                var fb = ReadFinalBlend(export, exportName, i);
                if (fb != null) meta.FinalBlends.Add(fb);
            }
            // UModifier / UTexModifier chain — UModel UModifier::GetParams forwards Material.
            // L2 often wraps Textures in TexCoordSource (*_CS / *_coord); skipping them
            // leaves MaterialTextureMap stuck on non-Texture ghosts.
            else if (className.Contains("TexPanner", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("TexOscillator", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("TexRotator", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("TexScaler", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("TexCoordSource", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("TexMatrix", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("VariableTexPanner", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("ColorModifier", StringComparison.OrdinalIgnoreCase) ||
                     className.Contains("OpacityModifier", StringComparison.OrdinalIgnoreCase))
            {
                var modifier = ReadTexModifier(export, exportName, i, className);
                if (modifier != null) meta.TexModifiers.Add(modifier);
            }
        }

        // Build material→texture mapping and blend info
        BuildMaterialTextureMap(meta);

        return meta;
    }

    /// <summary>
    /// Synthetic Shader for a Texture export. Diffuse = self for PNG lookup;
    /// alpha from UTexture.bMasked / bAlphaTexture (Interlude SetSimpleMaterial).
    /// </summary>
    private ShaderInfo ReadTextureAsShader(ExportTableEntry export, string name, int exportIndex)
    {
        var shader = new ShaderInfo
        {
            Name = name,
            ExportIndex = exportIndex,
            Diffuse = name,
            TextureFiles = { name },
            OutputBlending = "OB_Normal",
            ZWrite = true,
        };

        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0)
            return shader;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props);

        bool bMasked = false;
        bool bAlphaTexture = false;
        bool bTwoSided = false;
        byte? format = null;

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            switch (kv.Key)
            {
                case "bMasked":
                    bMasked = IsBoolTrue(ptype, value);
                    break;
                case "bAlphaTexture":
                    bAlphaTexture = IsBoolTrue(ptype, value);
                    break;
                case "bTwoSided":
                case "TwoSided":
                    bTwoSided = IsBoolTrue(ptype, value);
                    break;
                case "Format" when ptype == TaggedPropertyReader.PropTypeByte:
                    if (value.Length > 0)
                        format = value[0];
                    break;
            }
        }

        shader.BMasked = bMasked;
        shader.BAlphaTexture = bAlphaTexture;
        shader.TwoSided = bTwoSided;
        shader.TextureFormat = format;

        // Interlude D3DDrv SetSimpleMaterial (FUN_1000cde0) / UT2 D3DMaterialState.cpp:
        //   bMasked → FB_Overwrite + AlphaTest + AlphaRef=127 + ZWrite=1
        //   bAlphaTexture → FB_AlphaBlend + AlphaTest + AlphaRef=0 + ZWrite=1
        // Do not use UModel viewer cutoffs (0.8/0.1 → 204/26) or DXT1→masked invent.
        if (bMasked)
        {
            shader.AlphaTest = true;
            shader.AlphaRef = 127;
            shader.OutputBlending = "OB_Masked";
            shader.ZWrite = true;
        }
        else if (bAlphaTexture)
        {
            shader.AlphaTest = true;
            shader.AlphaRef = 0;
            // Not OB_Translucent (that is ONE/ONE additive on UShader). Runtime uses FB_AlphaBlend.
            shader.OutputBlending = "OB_Normal";
            shader.ZWrite = true;
        }

        return shader;
    }

    // ---- Shader ----

    private ShaderInfo? ReadShader(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false if "None" sentinel not found; props are still populated

        if (props.Count == 0) return null;

        var shader = new ShaderInfo { Name = name, ExportIndex = exportIndex };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;

            switch (kv.Key)
            {
                case "Diffuse":
                    shader.Diffuse = ReadMaterialRef(value);
                    break;
                case "Opacity":
                    shader.Opacity = ReadMaterialRef(value);
                    break;
                case "Specular":
                    shader.Specular = ReadMaterialRef(value);
                    break;
                case "SpecularityMask":
                    shader.SpecularityMask = ReadMaterialRef(value);
                    break;
                case "SelfIllumination":
                    shader.SelfIllumination = ReadMaterialRef(value);
                    break;
                case "SelfIlluminationMask":
                    shader.SelfIlluminationMask = ReadMaterialRef(value);
                    break;
                case "Detail":
                    shader.Detail = ReadMaterialRef(value);
                    break;
                case "NormalMap":
                    shader.NormalMap = ReadMaterialRef(value);
                    break;
                case "DetailScale" when ptype == TaggedPropertyReader.PropTypeFloat: // Float
                    shader.DetailScale = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 8f;
                    break;
                case "BumpOffsetScaleFactor" when ptype == TaggedPropertyReader.PropTypeFloat:
                    shader.BumpOffsetScaleFactor = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                case "BumpOffsetBiasFactor" when ptype == TaggedPropertyReader.PropTypeFloat:
                    shader.BumpOffsetBiasFactor = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                case "OutputBlending" when ptype == TaggedPropertyReader.PropTypeByte: // Byte enum
                    byte ob = value.Length > 0 ? value[0] : (byte)0;
                    shader.OutputBlending = ob switch
                    {
                        0 => "OB_Normal", 1 => "OB_Masked", 2 => "OB_Modulate",
                        3 => "OB_Translucent", 4 => "OB_Invisible", 5 => "OB_Brighten",
                        6 => "OB_Darken",
                        _ => $"OB_{ob}",
                    };
                    break;
                case "TwoSided":
                case "TreatAsTwoSided":
                    shader.TwoSided = IsBoolTrue(ptype, value);
                    break;
                case "Wireframe":
                    shader.Wireframe = IsBoolTrue(ptype, value);
                    break;
                case "ModulateStaticLighting2X":
                    shader.ModulateStaticLighting2X = IsBoolTrue(ptype, value);
                    break;
                case "PerformLightingOnSpecularPass":
                    shader.PerformLightingOnSpecularPass = IsBoolTrue(ptype, value);
                    break;
                case "ZWrite":
                    shader.ZWrite = IsBoolTrue(ptype, value);
                    break;
                case "AlphaTest":
                    shader.AlphaTest = IsBoolTrue(ptype, value);
                    break;
                case "AlphaRef" when ptype == TaggedPropertyReader.PropTypeByte: // Byte
                    shader.AlphaRef = value.Length > 0 ? value[0] : (byte)0;
                    break;
            }
        }

        shader.TextureFiles = CollectTextureFiles(shader);
        return shader;
    }

    // ---- Combiner ----

    private CombinerInfo? ReadCombiner(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false; props still populated
        if (props.Count == 0) return null;

        var combiner = new CombinerInfo { Name = name, ExportIndex = exportIndex };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            switch (kv.Key)
            {
                case "Material1":
                    combiner.Material1 = ReadMaterialRef(value);
                    break;
                case "Material2":
                    combiner.Material2 = ReadMaterialRef(value);
                    break;
                case "Mask":
                    combiner.Mask = ReadMaterialRef(value);
                    break;
                case "CombineOperation" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte co = value.Length > 0 ? value[0] : (byte)0;
                    combiner.CombineOperation = co switch
                    {
                        0 => "CO_Use_Color_From_Material1", 1 => "CO_Use_Color_From_Material2",
                        2 => "CO_Multiply", 3 => "CO_Add", 4 => "CO_Subtract",
                        5 => "CO_AlphaBlend_With_Mask", 6 => "CO_Add_With_Mask_Modulation",
                        7 => "CO_Use_Color_From_Mask",
                        _ => $"CO_{co}",
                    };
                    break;
                case "AlphaOperation" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte ao = value.Length > 0 ? value[0] : (byte)0;
                    combiner.AlphaOperation = ao switch
                    {
                        0 => "AO_Use_Mask", 1 => "AO_Multiply", 2 => "AO_Add",
                        3 => "AO_Use_Alpha_From_Material1", 4 => "AO_Use_Alpha_From_Material2",
                        _ => $"AO_{ao}",
                    };
                    break;
                case "InvertMask":
                    combiner.InvertMask = IsBoolTrue(ptype, value);
                    break;
                case "Modulate2X":
                    combiner.Modulate2X = IsBoolTrue(ptype, value);
                    break;
                case "Modulate4X":
                    combiner.Modulate4X = IsBoolTrue(ptype, value);
                    break;
            }
        }

        return combiner;
    }

    // ---- TexEnvMap ----

    private TexEnvMapInfo? ReadTexEnvMap(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false; props still populated
        if (props.Count == 0) return null;

        var envMap = new TexEnvMapInfo { Name = name, ExportIndex = exportIndex };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            switch (kv.Key)
            {
                case "EnvMapType" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte et = value.Length > 0 ? value[0] : (byte)0;
                    envMap.EnvMapType = et switch
                    {
                        0 => "EM_WorldSpace", 1 => "EM_CameraSpace",
                        2 => "EM_SphereMap", 3 => "EM_SphereMapModulateOpacity",
                        _ => $"EM_{et}",
                    };
                    break;
                case "Material":
                    envMap.Material = ReadMaterialRef(value);
                    break;
                case "TexCoordSource" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte ts = value.Length > 0 ? value[0] : (byte)0;
                    envMap.TexCoordSource = ts switch
                    {
                        0 => "TCS_Stream0", 1 => "TCS_Stream1", 2 => "TCS_Stream2",
                        3 => "TCS_Stream3", 4 => "TCS_Stream4", 5 => "TCS_Stream5",
                        6 => "TCS_Stream6", 7 => "TCS_Stream7",
                        8 => "TCS_WorldCoords", 9 => "TCS_CameraCoords",
                        10 => "TCS_WorldEnvMapCoords", 11 => "TCS_CameraEnvMapCoords",
                        12 => "TCS_ProjectorCoords", 13 => "TCS_SphereMap",
                        14 => "TCS_SphereMapModulateOpacity", 15 => "TCS_NoChange",
                        _ => $"TCS_{ts}",
                    };
                    break;
                case "TexCoordCount" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte tc = value.Length > 0 ? value[0] : (byte)0;
                    envMap.TexCoordCount = tc switch
                    {
                        0 => "TCN_2DCoords", 1 => "TCN_3DCoords", 2 => "TCN_4DCoords",
                        _ => $"TCN_{tc}",
                    };
                    break;
            }
        }

        return envMap;
    }

    // ---- Cubemap ----

    private CubemapInfo? ReadCubemap(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new List<(string Name, int ArrayIndex, byte Type, byte[] Value)>();
        reader.ReadPropertiesIndexed(props);
        if (props.Count == 0) return null;

        var cube = new CubemapInfo { Name = name, ExportIndex = exportIndex };
        foreach (var (propName, arrayIndex, ptype, value) in props)
        {
            if (!propName.Equals("Faces", StringComparison.OrdinalIgnoreCase))
                continue;
            if (ptype != TaggedPropertyReader.PropTypeObject)
                continue;
            if (arrayIndex < 0 || arrayIndex > 5)
                continue;
            cube.Faces[arrayIndex] = ReadMaterialRef(value);
        }

        // At least one face required.
        bool any = false;
        for (int i = 0; i < 6; i++)
        {
            if (!string.IsNullOrWhiteSpace(cube.Faces[i]))
            {
                any = true;
                break;
            }
        }

        return any ? cube : null;
    }

    // ---- ConstantColor ----

    private ConstantColorInfo? ReadConstantColor(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false; props still populated
        if (props.Count == 0) return null;

        var color = new ConstantColorInfo { Name = name, ExportIndex = exportIndex };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            if (kv.Key == "Color" && value.Length >= 4)
            {
                // FColor is BGRA byte order
                color.B = value[0] / 255f;
                color.G = value[1] / 255f;
                color.R = value[2] / 255f;
                color.A = value[3] / 255f;
            }
        }

        return color;
    }

    // ---- FinalBlend ----

    private FinalBlendInfo? ReadFinalBlend(ExportTableEntry export, string name, int exportIndex)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false; props still populated
        if (props.Count == 0) return null;

        var fb = new FinalBlendInfo { Name = name, ExportIndex = exportIndex };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            switch (kv.Key)
            {
                case "FrameBufferBlending" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte fbb = value.Length > 0 ? value[0] : (byte)0;
                    fb.FrameBufferBlending = fbb switch
                    {
                        0 => "FB_Overwrite", 1 => "FB_Modulate", 2 => "FB_AlphaBlend",
                        3 => "FB_AlphaModulate_MightNotFogCorrectly", 4 => "FB_Translucent",
                        5 => "FB_Darken", 6 => "FB_Brighten", 7 => "FB_Invisible",
                        8 => "FB_Add",
                        _ => $"FB_{fbb}",
                    };
                    break;
                case "ZWrite":
                    fb.ZWrite = IsBoolTrue(ptype, value);
                    break;
                case "ZTest":
                    fb.ZTest = IsBoolTrue(ptype, value);
                    break;
                case "AlphaTest":
                    fb.AlphaTest = IsBoolTrue(ptype, value);
                    break;
                case "AlphaRef" when ptype == TaggedPropertyReader.PropTypeByte:
                    fb.AlphaRef = value.Length > 0 ? value[0] : (byte)0;
                    break;
                case "TwoSided":
                case "TreatAsTwoSided":
                    fb.TwoSided = IsBoolTrue(ptype, value);
                    break;
                case "Material":
                    fb.Material = ReadMaterialRef(value);
                    break;
            }
        }

        return fb;
    }

    // ---- TexModifier (TexPanner, TexOscillator, TexRotator, TexScaler) ----

    private TexModifierInfo? ReadTexModifier(ExportTableEntry export, string name, int exportIndex, string className)
    {
        byte[] data = _pkg.ReadObjectData(export);
        if (data.Length == 0) return null;

        var reader = new TaggedPropertyReader(data, _pkg);
        var props = new Dictionary<string, (byte Type, byte[] Value)>();
        reader.ReadProperties(props); // May return false; props still populated
        if (props.Count == 0) return null;

        var mod = new TexModifierInfo { Name = name, ExportIndex = exportIndex, ModifierType = className.Contains("(") ? className.Split('(')[0].Trim() : className };

        foreach (var kv in props)
        {
            var (ptype, value) = kv.Value;
            switch (kv.Key)
            {
                case "Material":
                    mod.Material = ReadMaterialRef(value);
                    break;
                case "TexCoordSource" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte ts = value.Length > 0 ? value[0] : (byte)0;
                    mod.TexCoordSource = ts switch
                    {
                        0 => "TCS_Stream0", 8 => "TCS_WorldCoords", 9 => "TCS_CameraCoords",
                        _ => $"TCS_{ts}",
                    };
                    break;
                // TexPanner
                case "PanRate" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.PanRate = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0.1f;
                    break;
                case "PanDirection" when ptype == TaggedPropertyReader.PropTypeStruct: // Rotator (3 ints: Pitch, Yaw, Roll)
                    if (value.Length >= 12)
                    {
                        mod.PanPitch = BitConverter.ToInt32(value, 0);
                        mod.PanYaw = BitConverter.ToInt32(value, 4);
                        mod.PanRoll = BitConverter.ToInt32(value, 8);
                    }
                    break;
                // TexOscillator
                case "UOscillationRate" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.UOscillationRate = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 1f;
                    break;
                case "VOscillationRate" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.VOscillationRate = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 1f;
                    break;
                case "UOscillationAmplitude" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.UOscillationAmplitude = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0.1f;
                    break;
                case "VOscillationAmplitude" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.VOscillationAmplitude = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0.1f;
                    break;
                case "UOscillationPhase" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.UOscillationPhase = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                case "VOscillationPhase" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.VOscillationPhase = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                case "UOscillationType" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte uot = value.Length > 0 ? value[0] : (byte)0;
                    mod.UOscillationType = uot switch { 0 => "OT_Pan", 1 => "OT_Stretch", 2 => "OT_StretchRepeat", 3 => "OT_Jitter", _ => $"OT_{uot}" };
                    break;
                case "VOscillationType" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte vot = value.Length > 0 ? value[0] : (byte)0;
                    mod.VOscillationType = vot switch { 0 => "OT_Pan", 1 => "OT_Stretch", 2 => "OT_StretchRepeat", 3 => "OT_Jitter", _ => $"OT_{vot}" };
                    break;
                // TexRotator
                case "TexRotationType" when ptype == TaggedPropertyReader.PropTypeByte:
                    byte trt = value.Length > 0 ? value[0] : (byte)0;
                    mod.TexRotationType = trt switch { 0 => "TR_FixedRotation", 1 => "TR_ConstantlyRotating", 2 => "TR_OscillatingRotation", _ => $"TR_{trt}" };
                    break;
                case "Rotation" when ptype == TaggedPropertyReader.PropTypeStruct && value.Length >= 12:
                    mod.RotationPitch = BitConverter.ToInt32(value, 0);
                    mod.RotationYaw = BitConverter.ToInt32(value, 4);
                    mod.RotationRoll = BitConverter.ToInt32(value, 8);
                    break;
                // TexScaler
                case "UScale" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.UScale = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 1f;
                    break;
                case "VScale" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.VScale = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 1f;
                    break;
                // Common offsets
                case "UOffset" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.UOffset = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                case "VOffset" when ptype == TaggedPropertyReader.PropTypeFloat:
                    mod.VOffset = value.Length >= 4 ? BitConverter.ToSingle(value, 0) : 0;
                    break;
                // ColorModifier
                case "Color" when value.Length >= 4:
                    // FColor is BGRA byte order (same as ConstantColor).
                    mod.ColorB = value[0] / 255f;
                    mod.ColorG = value[1] / 255f;
                    mod.ColorR = value[2] / 255f;
                    mod.ColorA = value[3] / 255f;
                    break;
                case "RenderTwoSided":
                    mod.RenderTwoSided = IsBoolTrue(ptype, value);
                    break;
                case "AlphaBlend":
                    mod.AlphaBlend = IsBoolTrue(ptype, value);
                    break;
            }
        }

        return mod;
    }

    // ---- Helpers ----

    private static int ReadCompactIndexFromBytes(byte[] data, int offset)
    {
        if (offset >= data.Length) return 0;
        int v = 0;
        byte b0 = data[offset++];
        if ((b0 & 0x40) != 0)
        {
            if (offset >= data.Length) return 0;
            byte b1 = data[offset++];
            if ((b1 & 0x80) != 0)
            {
                if (offset >= data.Length) return 0;
                byte b2 = data[offset++];
                if ((b2 & 0x80) != 0)
                {
                    if (offset >= data.Length) return 0;
                    byte b3 = data[offset++];
                    if ((b3 & 0x80) != 0)
                    {
                        if (offset >= data.Length) return 0;
                        byte b4 = data[offset];
                        v = b4;
                    }
                    v = (v << 7) | (b3 & 0x7F);
                }
                v = (v << 7) | (b2 & 0x7F);
            }
            v = (v << 7) | (b1 & 0x7F);
        }
        v = (v << 6) | (b0 & 0x3F);
        return (b0 & 0x80) != 0 ? -v : v;
    }

    private static bool IsBoolTrue(byte ptype, byte[] value)
    {
        // UE2 BOOL is 4 bytes. True = any non-zero byte.
        if (ptype == TaggedPropertyReader.PropTypeBool) // Bool
        {
            if (value.Length == 0) return false;
            return value[0] != 0 || (value.Length >= 4 && BitConverter.ToInt32(value, 0) != 0);
        }
        return value.Length > 0 && value[0] != 0;
    }

    private static List<string> CollectTextureFiles(ShaderInfo shader)
    {
        var files = new List<string>();
        AddIfNotNull(files, shader.Diffuse);
        AddIfNotNull(files, shader.Opacity);
        AddIfNotNull(files, shader.Specular);
        AddIfNotNull(files, shader.SpecularityMask);
        AddIfNotNull(files, shader.SelfIllumination);
        AddIfNotNull(files, shader.SelfIlluminationMask);
        AddIfNotNull(files, shader.Detail);
        AddIfNotNull(files, shader.NormalMap);
        return files;
    }

    private static void AddIfNotNull(List<string> list, string? value)
    {
        if (value != null) list.Add(value);
    }

    // ---- Build material→texture→blend mapping ----

    private void BuildMaterialTextureMap(PackageMaterialMeta meta)
    {
        // One-hop adjacency (UModel material graph edges)
        var edges = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var blends = meta.MaterialBlends;

        void AddEdge(string from, string? to)
        {
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return;
            string child = StripExportSuffix(to!);
            if (string.IsNullOrWhiteSpace(child) || child.Equals("None", StringComparison.OrdinalIgnoreCase))
                return;
            // Texture synthetic shaders set Diffuse=self — not a graph edge
            if (string.Equals(from, child, StringComparison.OrdinalIgnoreCase))
                return;
            if (!edges.TryGetValue(from, out var list))
            {
                list = new List<string>();
                edges[from] = list;
            }
            if (!list.Exists(x => string.Equals(x, child, StringComparison.OrdinalIgnoreCase)))
                list.Add(child);
        }

        foreach (var shader in meta.Shaders)
        {
            // UModel UShader::GetParams: only Diffuse feeds Params.Diffuse.
            // Opacity / Specular / etc. are separate channels — do not mix into MTM.
            AddEdge(shader.Name, shader.Diffuse);

            // Interlude D3DDrv SetSimpleMaterial / SetShaderMaterial:
            //   Texture bAlphaTexture → FB_AlphaBlend (SRCALPHA), not Shader OB_Translucent (ONE/ONE).
            //   OB_Normal+Opacity → SRCALPHA blend; AlphaTest alone (no Opacity) → Masked.
            //   OB_Masked → opaque + AlphaTest@127.
            bool hasOpacity = !string.IsNullOrWhiteSpace(shader.Opacity)
                && !shader.Opacity.Equals("None", StringComparison.OrdinalIgnoreCase);
            string blendMode;
            if (shader.BAlphaTexture && !shader.BMasked)
                blendMode = "Translucent";
            else
            {
                blendMode = shader.OutputBlending switch
                {
                    "OB_Masked" => "Masked",
                    "OB_Modulate" => "Modulate",
                    // UShader OB_Translucent is ONE/ONE additive (not SRCALPHA).
                    "OB_Translucent" => "Add",
                    "OB_Brighten" => "Add",
                    "OB_Normal" => hasOpacity ? "Translucent"
                        : shader.AlphaTest ? "Masked"
                        : "Opaque",
                    _ => hasOpacity ? "Translucent"
                        : shader.AlphaTest ? "Masked"
                        : "Opaque",
                };
            }
            blends[shader.Name] = new MaterialBlendInfo
            {
                BlendMode = blendMode,
                TwoSided = shader.TwoSided,
                AlphaTest = shader.AlphaTest,
                AlphaRef = shader.AlphaRef,
                ZWrite = shader.ZWrite,
            };
        }

        foreach (var combiner in meta.Combiners)
        {
            // UModel UCombiner::GetParams Diffuse: for multiply/add/alpha-blend prefers
            // Material2 then Material1; Mask is alpha, not Diffuse. Edge order matches that
            // so CollectLeafTextures / first-leaf PickLeaf follow engine Diffuse.
            switch (combiner.CombineOperation)
            {
                case "CO_Use_Color_From_Material1":
                    AddEdge(combiner.Name, combiner.Material1);
                    break;
                case "CO_Use_Color_From_Material2":
                    AddEdge(combiner.Name, combiner.Material2);
                    break;
                case "CO_Use_Color_From_Mask":
                    AddEdge(combiner.Name, combiner.Mask);
                    break;
                default:
                    AddEdge(combiner.Name, combiner.Material2);
                    AddEdge(combiner.Name, combiner.Material1);
                    break;
            }
            // Interlude `UCombiner::RequiresSorting` @ `1034cc30` = xor eax,eax; ret (always 0).
            // CombineOperation is a texture-stage op, not framebuffer blending — do not map
            // CO_Multiply/Add/AlphaBlend → Modulate/Add/Alpha surface (that invented FB blends).
            blends[combiner.Name] = new MaterialBlendInfo { BlendMode = "Opaque" };
        }

        foreach (var envMap in meta.TexEnvMaps)
            AddEdge(envMap.Name, envMap.Material);

        // UCubemap::GetParams sets Params.Cube only (no Diffuse). Wire Faces so
        // TexEnvMap→Cubemap chains resolve to face Texture leaves for PNG load.
        foreach (var cube in meta.Cubemaps)
        {
            for (int i = 0; i < cube.Faces.Length; i++)
                AddEdge(cube.Name, cube.Faces[i]);
        }

        foreach (var mod in meta.TexModifiers)
            AddEdge(mod.Name, mod.Material);

        foreach (var fb in meta.FinalBlends)
        {
            AddEdge(fb.Name, fb.Material);
            blends[fb.Name] = new MaterialBlendInfo
            {
                BlendMode = fb.AlphaTest && string.Equals(fb.FrameBufferBlending, "FB_Overwrite",
                        StringComparison.OrdinalIgnoreCase)
                    ? "Masked"
                    : fb.FrameBufferBlending switch
                {
                    "FB_Modulate" => "Modulate",
                    "FB_AlphaBlend" => "Translucent",
                    "FB_AlphaModulate_MightNotFogCorrectly" => "Translucent",
                    // ApplyFinalBlend: FB_Translucent = ONE/INVSRCCOLOR (additive-style).
                    "FB_Translucent" => "Add",
                    "FB_Brighten" => "Add",
                    "FB_Add" => "Add",
                    "FB_Darken" => "Darken",
                    "FB_Invisible" => "Invisible",
                    _ => fb.AlphaTest ? "Masked" : "Opaque",
                },
                FrameBufferBlend = fb.FrameBufferBlending,
                TwoSided = fb.TwoSided,
                AlphaTest = fb.AlphaTest,
                AlphaRef = fb.AlphaRef,
                ZWrite = fb.ZWrite,
                ZTest = fb.ZTest,
            };
        }

        // Flatten to leaves (nodes with no outgoing edges) — UModel GetParams Diffuse walk.
        var map = meta.MaterialTextureMap;
        var textureLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string importLeaf in _importTextureLeaves)
            textureLeaves.Add(importLeaf);

        foreach (var shader in meta.Shaders)
        {
            // Synthetic Texture→Shader entries: the name itself is the leaf PNG basename
            if (shader.Diffuse != null
                && string.Equals(StripExportSuffix(shader.Diffuse), shader.Name, StringComparison.OrdinalIgnoreCase)
                && !edges.ContainsKey(shader.Name))
            {
                textureLeaves.Add(shader.Name);
                map[shader.Name] = new List<string> { shader.Name };
            }
        }

        foreach (string root in edges.Keys)
            map[root] = CollectLeafTextures(root, edges, textureLeaves);

        // Ensure every shader/combiner/modifier has an entry
        foreach (var shader in meta.Shaders)
        {
            if (!map.ContainsKey(shader.Name))
                map[shader.Name] = textureLeaves.Contains(shader.Name)
                    ? new List<string> { shader.Name }
                    : new List<string>();
        }

        foreach (var combiner in meta.Combiners)
        {
            if (!map.ContainsKey(combiner.Name))
                map[combiner.Name] = CollectLeafTextures(combiner.Name, edges, textureLeaves);
        }

        foreach (var mod in meta.TexModifiers)
        {
            if (!map.ContainsKey(mod.Name))
                map[mod.Name] = CollectLeafTextures(mod.Name, edges, textureLeaves);
        }
    }

    private static List<string> CollectLeafTextures(
        string root,
        Dictionary<string, List<string>> edges,
        HashSet<string> textureLeaves)
    {
        var leaves = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            string cur = stack.Pop();
            if (!seen.Add(cur)) continue;

            if (textureLeaves.Contains(cur))
            {
                if (!leaves.Exists(x => string.Equals(x, cur, StringComparison.OrdinalIgnoreCase)))
                    leaves.Add(cur);
                continue;
            }

            // Non-Texture dead ends (VertexColor, unresolved Modifier, etc.) are not Diffuse leaves.
            if (!edges.TryGetValue(cur, out var children) || children.Count == 0)
                continue;

            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }

        return leaves;
    }

    private static string StripExportSuffix(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;
        // Keep Package.Object (and Package.Group.Object) — only strip " (Export|Import[N])".
        int paren = name.IndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? name.Substring(0, paren).Trim() : name.Trim();
    }

    /// <summary>
    /// Reads a material reference from a property value byte slice.
    /// The value is an ObjectIndex CompactIndex (often 1 byte).
    /// Import Texture/Cubemap refs are qualified as FilePackage.ObjectName so
    /// MaterialTextureMap leaves match UModel cross-package Diffuse.
    /// </summary>
    private string? ReadMaterialRef(byte[] value)
    {
        if (value.Length < 1) return null;
        int raw = ReadCompactIndexFromBytes(value, 0);
        if (raw == 0) return null;
        var oi = new ObjectIndex(raw);
        if (oi.IsNull) return null;

        if (oi.IsImport)
        {
            int importIdx = oi.ImportIndex;
            if (importIdx < 0 || importIdx >= _pkg.Imports.Count)
                return $"<BAD_IMPORT_{importIdx}>";

            var imp = _pkg.Imports[importIdx];
            string objectName = _pkg.GetName(imp.ObjectNameIndex);
            string className = _pkg.GetName(imp.ClassNameIndex);

            if (IsTextureLikeClass(className))
            {
                string? filePkg = GetImportFilePackageName(imp);
                string leaf = string.IsNullOrWhiteSpace(filePkg)
                    ? objectName
                    : $"{filePkg}.{objectName}";
                _importTextureLeaves.Add(leaf);
                return $"{leaf} (Import[{importIdx}])";
            }

            return $"{objectName} (Import[{importIdx}])";
        }

        return _pkg.ResolveObjectIndex(oi);
    }

    private static bool IsTextureLikeClass(string className) =>
        className.Contains("Texture", StringComparison.OrdinalIgnoreCase)
        || className.Contains("Cubemap", StringComparison.OrdinalIgnoreCase)
        || className.Contains("TexEnvMap", StringComparison.OrdinalIgnoreCase)
        || className.Contains("Shader", StringComparison.OrdinalIgnoreCase)
        || className.Contains("Combiner", StringComparison.OrdinalIgnoreCase)
        || className.Contains("FinalBlend", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Walk import Outer chain; outermost <c>Package</c> name is the .utx file package
    /// (groups are also class Package — e.g. FX_E_T.WaterSurfaceSet.Water02).
    /// </summary>
    private string? GetImportFilePackageName(ImportTableEntry imp)
    {
        string? lastPackage = null;
        ObjectIndex outer = imp.OuterIndex;
        for (int guard = 0; !outer.IsNull && guard < 32; guard++)
        {
            if (!outer.IsImport)
                break;
            int idx = outer.ImportIndex;
            if (idx < 0 || idx >= _pkg.Imports.Count)
                break;
            var o = _pkg.Imports[idx];
            string cls = _pkg.GetName(o.ClassNameIndex);
            string name = _pkg.GetName(o.ObjectNameIndex);
            if (cls.Equals("Package", StringComparison.OrdinalIgnoreCase))
                lastPackage = name;
            outer = o.OuterIndex;
        }

        return lastPackage;
    }
}