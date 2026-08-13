using System;
using System.Collections.Generic;

namespace L2.UnrealPackageReader;

/// <summary>
/// The package file summary (header).
/// </summary>
public sealed class PackageFileSummary
{
    /// <summary>Package signature tag (0x9E2A83C1 LE, 0xC1832A9E BE).</summary>
    public uint Tag { get; set; }

    /// <summary>Package version (lower 16 bits).</summary>
    public uint Version { get; set; }

    /// <summary>Licensee version (upper 16 bits).</summary>
    public ushort LicenseeVersion { get; set; }

    /// <summary>Total header size (UE3+).</summary>
    public int HeaderSize { get; set; }

    /// <summary>Content category folder name.</summary>
    public string FolderName { get; set; } = "None";

    /// <summary>Package flags.</summary>
    public PackageFlags PackageFlags { get; set; }

    public int NameCount { get; set; }
    public int NameOffset { get; set; }
    public int ExportCount { get; set; }
    public int ExportOffset { get; set; }
    public int ImportCount { get; set; }
    public int ImportOffset { get; set; }

    public int HeritageCount { get; set; }
    public int HeritageOffset { get; set; }

    /// <summary>Depends table offset (version >= 68).</summary>
    public int DependsOffset { get; set; }

    /// <summary>Package GUID (16 bytes).</summary>
    public byte[] Guid { get; set; } = new byte[16];

    /// <summary>Generation table entries.</summary>
    public List<GenerationTableEntry> Generations { get; set; } = new();

    /// <summary>Engine version.</summary>
    public int EngineVersion { get; set; }

    /// <summary>Cooker version.</summary>
    public int CookerVersion { get; set; }

    /// <summary>Compression flags.</summary>
    public uint CompressionFlags { get; set; }

    /// <summary>Compressed chunks.</summary>
    public List<CompressedChunk> CompressedChunks { get; set; } = new();

    /// <summary>Package source.</summary>
    public uint PackageSource { get; set; }

    /// <summary>Additional packages to cook.</summary>
    public List<string> AdditionalPackagesToCook { get; set; } = new();

    /// <summary>Import/export GUIDs table offset.</summary>
    public int ImportExportGuidsOffset { get; set; }
    public int ImportGuidsCount { get; set; }
    public int ExportGuidsCount { get; set; }

    /// <summary>Thumbnail table offset.</summary>
    public int ThumbnailTableOffset { get; set; }

    public override string ToString() =>
        $"Tag=0x{Tag:X8}, Version={Version}/{LicenseeVersion}, Names={NameCount}, Exports={ExportCount}, Imports={ImportCount}";
}