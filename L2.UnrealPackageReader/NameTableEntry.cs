namespace L2.UnrealPackageReader;

/// <summary>
/// A unique name entry in the package's name table.
/// </summary>
public sealed class NameTableEntry
{
    /// <summary>The name string (excluding null terminator).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Object flags for this name (determines loading rules).</summary>
    public uint Flags { get; set; }

    /// <summary>Index within the name table.</summary>
    public int Index { get; internal set; }

    public override string ToString() => $"{Name}({Index})";
}