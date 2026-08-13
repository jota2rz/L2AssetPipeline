using System;

namespace L2.UnrealPackageReader;

/// <summary>
/// Represents a reference to a name in the name table.
/// </summary>
public readonly struct NameReference : IEquatable<NameReference>
{
    /// <summary>Index into the name table.</summary>
    public readonly int Index;

    /// <summary>Instance number (-1 for none, as in UName).</summary>
    public readonly int Number;

    public NameReference(int index, int number = -1)
    {
        Index = index;
        Number = number;
    }

    public bool Equals(NameReference other) => Index == other.Index && Number == other.Number;
    public override bool Equals(object? obj) => obj is NameReference other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Index, Number);
    public override string ToString() => Number < 0 ? $"Name[{Index}]" : $"Name[{Index}]_{Number}";
}