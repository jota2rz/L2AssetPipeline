namespace L2.UnrealPackageReader;

/// <summary>
/// An imported resource descriptor.
/// </summary>
public sealed class ImportTableEntry : ObjectTableEntry
{
    /// <summary>The name of the package containing the class (name table index).</summary>
    public int ClassPackageNameIndex { get; set; }

    /// <summary>The name of the class (name table index).</summary>
    public int ClassNameIndex { get; set; }

    public override string ToString() => $"Import[{Index}]: NameIdx={ObjectNameIndex}";
}