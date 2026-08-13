using System;
using System.Collections.Generic;
using System.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// Represents a loaded Unreal Engine 2 package file (.u, .utx, .usx, .ukx, .uax, .unr).
/// Provides access to the name table, import table, export table, and raw object data.
/// </summary>
public sealed class UnrealPackage : IDisposable
{
    /// <summary>Package file signature (little-endian).</summary>
    public const uint SignatureLE = 0x9E2A83C1;

    /// <summary>Package file signature (big-endian).</summary>
    public const uint SignatureBE = 0xC1832A9E;

    /// <summary>The full file path of this package.</summary>
    public string FilePath { get; }

    /// <summary>The package file summary (header).</summary>
    public PackageFileSummary Summary { get; set; } = new();

    /// <summary>The name table.</summary>
    public List<NameTableEntry> Names { get; } = new();

    /// <summary>The import table.</summary>
    public List<ImportTableEntry> Imports { get; } = new();

    /// <summary>The export table.</summary>
    public List<ExportTableEntry> Exports { get; } = new();

    /// <summary>Whether this package is big-endian encoded.</summary>
    public bool IsBigEndian { get; }

    /// <summary>Convenience: package name without extension.</summary>
    public string PackageName => Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>The underlying stream for reading object data (after header).</summary>
    private UnrealStream? _stream;

    public UnrealPackage(string filePath, UnrealStream stream, bool isBigEndian)
    {
        FilePath = filePath;
        _stream = stream;
        IsBigEndian = isBigEndian;
    }

    /// <summary>
    /// Gets the name string for a name table index.
    /// </summary>
    public string GetName(int index)
    {
        if (index >= 0 && index < Names.Count)
            return Names[index].Name;
        return $"<INVALID_NAME_{index}>";
    }

    /// <summary>
    /// Gets the name string for a name reference.
    /// </summary>
    public string GetName(NameReference nameRef)
    {
        return GetName(nameRef.Index);
    }

    /// <summary>
    /// Resolves an object index to a table entry string (for diagnostics).
    /// </summary>
    public string ResolveObjectIndex(ObjectIndex idx)
    {
        if (idx.IsNull) return "None";
        if (idx.IsImport)
        {
            int importIdx = idx.ImportIndex;
            if (importIdx >= 0 && importIdx < Imports.Count)
                return $"{GetName(Imports[importIdx].ObjectNameIndex)} (Import[{importIdx}])";
            return $"<BAD_IMPORT_{importIdx}>";
        }
        else
        {
            int exportIdx = idx.ExportIndex;
            if (exportIdx >= 0 && exportIdx < Exports.Count)
                return $"{GetName(Exports[exportIdx].ObjectNameIndex)} (Export[{exportIdx}])";
            return $"<BAD_EXPORT_{exportIdx}>";
        }
    }

    /// <summary>
    /// Reads raw object data for an export entry. Returns the serialized bytes.
    /// </summary>
    public byte[] ReadObjectData(ExportTableEntry export)
    {
        if (_stream == null)
            throw new InvalidOperationException("Package stream is closed.");

        if (export.SerialSize <= 0)
            return Array.Empty<byte>();

        _stream.Position = export.SerialOffset;
        return _stream.ReadBytes(export.SerialSize);
    }

    /// <summary>
    /// Reads raw object data at a given file offset and size.
    /// </summary>
    public byte[] ReadRawData(int offset, int size)
    {
        if (_stream == null)
            throw new InvalidOperationException("Package stream is closed.");

        _stream.Position = offset;
        return _stream.ReadBytes(size);
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }

    public override string ToString() =>
        $"UnrealPackage [{PackageName}] v{Summary.Version}/{Summary.LicenseeVersion}, Names={Names.Count}, Exports={Exports.Count}, Imports={Imports.Count}";
}