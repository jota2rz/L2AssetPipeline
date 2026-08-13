using System;

namespace L2.UnrealPackageReader;

/// <summary>
/// Represents a package-level object index.
/// Positive = export index + 1, Negative = -(import index + 1), Zero = null.
/// </summary>
public readonly struct ObjectIndex : IEquatable<ObjectIndex>
{
    public readonly int Value;

    public ObjectIndex(int value)
    {
        Value = value;
    }

    /// <summary>True if this index is null (zero).</summary>
    public bool IsNull => Value == 0;

    /// <summary>True if this references an import.</summary>
    public bool IsImport => Value < 0;

    /// <summary>True if this references an export.</summary>
    public bool IsExport => Value > 0;

    /// <summary>Gets the 0-based import index (only valid if IsImport).</summary>
    public int ImportIndex => -(Value + 1);

    /// <summary>Gets the 0-based export index (only valid if IsExport).</summary>
    public int ExportIndex => Value - 1;

    public static readonly ObjectIndex Null = new(0);

    public static implicit operator int(ObjectIndex idx) => idx.Value;
    public static implicit operator ObjectIndex(int value) => new(value);

    public bool Equals(ObjectIndex other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is ObjectIndex other && Equals(other);
    public override int GetHashCode() => Value;
    public override string ToString() => Value == 0 ? "None" : Value < 0 ? $"Import[{-Value - 1}]" : $"Export[{Value - 1}]";
}