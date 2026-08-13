using System;
using System.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// Reads the package file summary from an UnrealStream.
/// </summary>
public static class PackageFileSummaryReader
{
    public const uint SignatureLE = 0x9E2A83C1;
    public const uint SignatureBE = 0xC1832A9E;

    /// <summary>
    /// Reads the package file summary from the beginning of the stream.
    /// Returns the parsed summary.
    /// </summary>
    public static PackageFileSummary Read(UnrealStream stream)
    {
        var summary = new PackageFileSummary();

        // Tag (already read to verify signature)
        stream.Position = 0;
        summary.Tag = stream.ReadUInt32();

        // Version: read as single int32, then split
        int legacyVersion = stream.ReadInt32();
        uint version = (uint)legacyVersion;

        // UE4 negative legacy version check (we don't support UE4)
        if (legacyVersion < 0 && legacyVersion >= -7)
        {
            throw new NotSupportedException("UE4/UE5 package files are not supported.");
        }

        summary.LicenseeVersion = (ushort)(version >> 16);
        summary.Version = version & 0xFFFFU;
        uint pkgVersion = summary.Version;

        Console.WriteLine($"Package Version: {summary.Version}/{summary.LicenseeVersion}");

        // HeaderSize (version >= 249)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedTotalHeaderSize)
        {
            summary.HeaderSize = stream.ReadInt32();
        }

        // FolderName (version >= 269)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedFolderName)
        {
            summary.FolderName = stream.ReadString(pkgVersion);
        }

        // PackageFlags (version >= 34)
        summary.PackageFlags = (PackageFlags)stream.ReadUInt32();

        // Name table
        summary.NameCount = stream.ReadInt32();
        summary.NameOffset = stream.ReadInt32();

        // Export table
        summary.ExportCount = stream.ReadInt32();
        summary.ExportOffset = stream.ReadInt32();

        // Import table
        summary.ImportCount = stream.ReadInt32();
        summary.ImportOffset = stream.ReadInt32();

        Console.WriteLine($"Names: {summary.NameCount}@{summary.NameOffset}, Exports: {summary.ExportCount}@{summary.ExportOffset}, Imports: {summary.ImportCount}@{summary.ImportOffset}");

        // Heritage table (pre-v68)
        if (pkgVersion < (uint)PackageObjectLegacyVersion.HeritageTableDeprecated)
        {
            summary.HeritageCount = stream.ReadInt32();
            summary.HeritageOffset = stream.ReadInt32();
            return summary; // Early return for very old packages
        }

        // DependsOffset (version >= 68)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedDependsTable)
        {
            summary.DependsOffset = stream.ReadInt32();
        }

        // Import/Export GUIDs table (version >= 475, UE3)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedImportExportGuidsTable)
        {
            summary.ImportExportGuidsOffset = stream.ReadInt32();
            summary.ImportGuidsCount = stream.ReadInt32();
            summary.ExportGuidsCount = stream.ReadInt32();
        }

        // Thumbnail table (version >= 623, UE3)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedThumbnailTable)
        {
            summary.ThumbnailTableOffset = stream.ReadInt32();
        }

        // GUID (16 bytes)
        summary.Guid = stream.ReadGuid();

        // Generations
        int generationCount = stream.ReadInt32();
        summary.Generations = new System.Collections.Generic.List<GenerationTableEntry>(generationCount);
        for (int i = 0; i < generationCount; i++)
        {
            var gen = new GenerationTableEntry
            {
                ExportCount = stream.ReadInt32(),
                NameCount = stream.ReadInt32()
            };

            // NetObjectCount if version >= 247
            if (pkgVersion >= (uint)PackageObjectLegacyVersion.NetObjectCountAdded)
            {
                gen.NetObjectCount = stream.ReadInt32();
            }

            summary.Generations.Add(gen);
        }

        // EngineVersion (version >= 245)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedEngineVersion)
        {
            summary.EngineVersion = stream.ReadInt32();
        }

        // CookerVersion (version >= 277)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedCookerVersion)
        {
            summary.CookerVersion = stream.ReadInt32();
        }

        // Compression info (version >= 269)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.CompressionAdded)
        {
            summary.CompressionFlags = stream.ReadUInt32();
            int chunkCount = stream.ReadInt32();
            summary.CompressedChunks = new System.Collections.Generic.List<CompressedChunk>(chunkCount);
            for (int i = 0; i < chunkCount; i++)
            {
                summary.CompressedChunks.Add(new CompressedChunk
                {
                    UncompressedOffset = stream.ReadInt32(),
                    CompressedOffset = stream.ReadInt32(),
                    UncompressedSize = stream.ReadInt32(),
                    CompressedSize = stream.ReadInt32()
                });
            }
        }
        else
        {
            summary.CompressionFlags = 0;
        }

        // PackageSource (version >= 305)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedPackageSource)
        {
            summary.PackageSource = stream.ReadUInt32();
        }

        // AdditionalPackagesToCook (version >= 335)
        if (pkgVersion >= (uint)PackageObjectLegacyVersion.AddedAdditionalPackagesToCook)
        {
            int count = stream.ReadInt32();
            summary.AdditionalPackagesToCook = new System.Collections.Generic.List<string>(count);
            for (int i = 0; i < count; i++)
            {
                summary.AdditionalPackagesToCook.Add(stream.ReadString(pkgVersion));
            }
        }

        // TextureAllocations (version >= 767, UE3)
        // Skip for now — not needed for L2 Interlude

        return summary;
    }
}