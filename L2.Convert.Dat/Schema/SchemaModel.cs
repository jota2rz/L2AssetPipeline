namespace L2.Convert.Dat.Schema;

public enum ParamType
{
    UChar,
    Cntr,
    UByte,
    UShort,
    Short,
    UInt,
    Int,
    Unicode,
    Ascf,
    Double,
    Float,
    Long,
    Rgba,
    Rgb,
    Hex,
    MapInt,
}

public enum ParamNodeKind
{
    Variable,
    For,
    Wrapper,
    Constant,
    If,
    Else,
    Mask,
}

public sealed class ParamNode
{
    public required string Name { get; init; }
    public required ParamNodeKind Kind { get; init; }
    public ParamType? Type { get; init; }
    public bool Hidden { get; set; }
    public bool IsIterator { get; set; }
    public int FixedSize { get; set; } = -1;
    public string CycleName { get; set; } = "";
    public string ParamIf { get; set; } = "";
    public string ValIf { get; set; } = "";
    public string ParamMask { get; set; } = "";
    public int ValMask { get; set; }
    public List<ParamNode> Children { get; } = new();
}

public sealed class Descriptor
{
    public required string FileKey { get; init; }
    public required string Version { get; init; }
    public bool IsSafePackage { get; init; }
    public bool IsRawData { get; init; }
    public List<ParamNode> Nodes { get; } = new();
}

public sealed class DescriptorLink
{
    public required string Pattern { get; init; }
    public required string FileKey { get; init; }
    public required string Version { get; init; }
}
