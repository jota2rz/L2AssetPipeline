namespace L2.UnrealPackageReader;

/// <summary>
/// Base class for table items (imports and exports).
/// </summary>
public abstract class ObjectTableEntry
{
    /// <summary>Index within the table.</summary>
    public int Index { get; internal set; }

    /// <summary>The object name (index into name table).</summary>
    public int ObjectNameIndex { get; set; }

    /// <summary>The outer (parent) object index.</summary>
    public ObjectIndex OuterIndex { get; set; }
}