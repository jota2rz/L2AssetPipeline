namespace L2.Core.Types;

public readonly struct AssetId : IEquatable<AssetId>
{
    public AssetId(string package, string objectName)
    {
        Package = package ?? throw new ArgumentNullException(nameof(package));
        ObjectName = objectName ?? throw new ArgumentNullException(nameof(objectName));
    }

    public string Package { get; }

    public string ObjectName { get; }

    public override string ToString() => $"{Package}.{ObjectName}";

    public bool Equals(AssetId other) =>
        string.Equals(Package, other.Package, StringComparison.Ordinal) &&
        string.Equals(ObjectName, other.ObjectName, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is AssetId other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Package, ObjectName);

    public static bool operator ==(AssetId left, AssetId right) => left.Equals(right);

    public static bool operator !=(AssetId left, AssetId right) => !left.Equals(right);

    public static AssetId Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Asset id cannot be null or empty.", nameof(value));
        }

        var separatorIndex = value.IndexOf('.');
        if (separatorIndex <= 0 || separatorIndex >= value.Length - 1)
        {
            throw new FormatException("Asset id must be in the form 'Package.ObjectName'.");
        }

        var package = value[..separatorIndex].Trim();
        var objectName = value[(separatorIndex + 1)..].Trim();

        if (package.Length == 0 || objectName.Length == 0)
        {
            throw new FormatException("Asset id must contain non-empty package and object name.");
        }

        return new AssetId(package, objectName);
    }
}