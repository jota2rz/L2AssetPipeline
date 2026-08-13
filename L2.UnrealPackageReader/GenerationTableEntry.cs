namespace L2.UnrealPackageReader;

/// <summary>
/// A generation table item.
/// </summary>
public sealed class GenerationTableEntry
{
    /// <summary>Number of exports in this generation.</summary>
    public int ExportCount { get; set; }

    /// <summary>Number of names in this generation.</summary>
    public int NameCount { get; set; }

    /// <summary>Number of net objects (UE3+).</summary>
    public int NetObjectCount { get; set; }

    public override string ToString() => $"Exports={ExportCount}, Names={NameCount}, NetObjects={NetObjectCount}";
}