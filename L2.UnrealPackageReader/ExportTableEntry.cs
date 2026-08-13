namespace L2.UnrealPackageReader;

/// <summary>
/// An exported resource descriptor.
/// </summary>
public sealed class ExportTableEntry : ObjectTableEntry
{
    /// <summary>The class object index.</summary>
    public ObjectIndex ClassIndex { get; set; }

    /// <summary>The super (parent class) object index.</summary>
    public ObjectIndex SuperIndex { get; set; }

    /// <summary>Object flags (determines loading rules).</summary>
    public ulong ObjectFlags { get; set; }

    /// <summary>Size in bytes of the serialized object data.</summary>
    public int SerialSize { get; set; }

    /// <summary>File offset of the serialized object data.</summary>
    public int SerialOffset { get; set; }

    /// <summary>UE3: export flags.</summary>
    public uint ExportFlags { get; set; }

    /// <summary>UE3: package GUID.</summary>
    public byte[] PackageGuid { get; set; } = System.Array.Empty<byte>();

    /// <summary>UE3: package flags.</summary>
    public uint PackageExportFlags { get; set; }

    public override string ToString() => $"Export[{Index}]: NameIdx={ObjectNameIndex}, Size={SerialSize}, Offset={SerialOffset}";
}