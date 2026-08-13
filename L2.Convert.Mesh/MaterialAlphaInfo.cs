namespace L2.Convert.Mesh;

/// <summary>
/// glTF alpha / cull hints derived from UE2 Shader / FinalBlend flags
/// (<c>AlphaTest</c>, <c>OutputBlending</c>, <c>TwoSided</c>, etc.).
/// </summary>
public sealed class MaterialAlphaInfo
{
    /// <summary>null = OPAQUE (omit alphaMode in glTF).</summary>
    public string? AlphaMode { get; init; }

    public float? AlphaCutoff { get; init; }

    public bool DoubleSided { get; init; }

    /// <summary>UE <c>OB_Brighten</c> / Add — black RGB should not occlude (luminance→alpha).</summary>
    public bool IsAdditive { get; init; }

    public static MaterialAlphaInfo Opaque { get; } = new();

    public bool IsOpaque =>
        string.IsNullOrEmpty(AlphaMode)
        || AlphaMode.Equals("OPAQUE", StringComparison.OrdinalIgnoreCase);
}
