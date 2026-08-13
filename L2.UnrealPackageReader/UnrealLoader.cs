using System;
using System.IO;
using L2.Core.IO;

namespace L2.UnrealPackageReader;

/// <summary>
/// Provides static methods for loading Unreal Engine 2 packages,
/// including automatic detection and decryption of L2-encrypted files.
/// </summary>
public static class UnrealLoader
{
    /// <summary>
    /// Loads an Unreal package from the specified file path.
    /// Automatically detects and handles L2 encryption (protocol 121, etc.).
    /// </summary>
    public static UnrealPackage LoadPackage(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Package file not found: {filePath}");

        int protocol = L2Crypto.DetectProtocol(filePath);
        Stream fileStream = File.OpenRead(filePath);
        UnrealStream? stream = null;

        try
        {
            if (protocol != 0)
                fileStream = L2Crypto.OpenDecrypted(filePath, protocol);

            // Detect endianness: read signature, then version, and determine byte order
            ByteOrder byteOrder = ByteOrder.LittleEndian;
            bool isBigEndian = false;

            // Read raw first 8 bytes
            fileStream.Seek(0, SeekOrigin.Begin);
            byte[] header8 = new byte[8];
            fileStream.Read(header8, 0, 8);
            fileStream.Seek(0, SeekOrigin.Begin);

            uint sigLE = BitConverter.ToUInt32(header8, 0);
            uint sigBE = (uint)(header8[0] << 24 | header8[1] << 16 | header8[2] << 8 | header8[3]);

            bool validSigLE = sigLE == PackageFileSummaryReader.SignatureLE;
            bool validSigBE = sigBE == PackageFileSummaryReader.SignatureBE || sigBE == PackageFileSummaryReader.SignatureLE; // SignatureLE stored as BE is also valid

            if (!validSigLE && !validSigBE)
                throw new InvalidDataException($"Invalid package signature: LE=0x{sigLE:X8}, BE=0x{sigBE:X8}.");

            // Read version as both LE and BE to determine correct endianness
            uint verLE = BitConverter.ToUInt32(header8, 4);
            uint verBE = (uint)(header8[4] << 24 | header8[5] << 16 | header8[6] << 8 | header8[7]);
            uint vLE = verLE & 0xFFFF;
            uint lLE = verLE >> 16;
            uint vBE = verBE & 0xFFFF;
            uint lBE = verBE >> 16;

            // Pick the endianness that gives a reasonable version (60-1000) and licensee (0-200)
            bool leReasonable = vLE >= 60 && vLE <= 1000 && lLE <= 200;
            bool beReasonable = vBE >= 60 && vBE <= 1000 && lBE <= 200;

            if (beReasonable && !leReasonable)
            {
                byteOrder = ByteOrder.BigEndian;
                isBigEndian = true;
            }
            else if (leReasonable && !beReasonable)
            {
                byteOrder = ByteOrder.LittleEndian;
            }
            else if (beReasonable && leReasonable)
            {
                // Both reasonable — prefer the one matching the signature
                isBigEndian = validSigBE && !validSigLE;
                byteOrder = isBigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
            }
            else
            {
                // Neither reasonable — use LE as fallback
                byteOrder = ByteOrder.LittleEndian;
            }

            Console.WriteLine(isBigEndian
                ? $"  Detected Big-Endian (v{((isBigEndian ? vBE : vLE))}/{((isBigEndian ? lBE : lLE))})"
                : $"  Detected Little-Endian (v{((isBigEndian ? vBE : vLE))}/{((isBigEndian ? lBE : lLE))})");

            stream = new UnrealStream(fileStream, byteOrder);
            var summary = PackageFileSummaryReader.Read(stream);

            var package = new UnrealPackage(filePath, stream, isBigEndian)
            {
                Summary = summary
            };

            uint v = summary.Version;

            // Name table
            if (summary.NameCount > 0 && summary.NameOffset > 0)
            {
                stream.Seek(summary.NameOffset, SeekOrigin.Begin);
                for (int i = 0; i < summary.NameCount; i++)
                {
                    var entry = new NameTableEntry { Index = i };
                    if (v < (uint)PackageObjectLegacyVersion.Release64)
                        entry.Name = stream.ReadAnsiNullTerminatedString();
                    else
                        entry.Name = stream.ReadString(v);

                    if (v >= (uint)PackageObjectLegacyVersion.ObjectFlagsSizeExpandedTo64Bits)
                        entry.Flags = (uint)stream.ReadUInt64();
                    else
                        entry.Flags = stream.ReadUInt32();

                    package.Names.Add(entry);
                }
                Console.WriteLine($"  Read {package.Names.Count} name table entries");
            }

            // Import table
            if (summary.ImportCount > 0 && summary.ImportOffset > 0)
            {
                stream.Seek(summary.ImportOffset, SeekOrigin.Begin);
                for (int i = 0; i < summary.ImportCount; i++)
                {
                    var entry = new ImportTableEntry { Index = i };
                    entry.ClassPackageNameIndex = stream.ReadNameReference(v).Index;
                    entry.ClassNameIndex = stream.ReadNameReference(v).Index;
                    entry.OuterIndex = new ObjectIndex(stream.ReadObjectIndexAsInt32());
                    entry.ObjectNameIndex = stream.ReadNameReference(v).Index;
                    package.Imports.Add(entry);
                }
                Console.WriteLine($"  Read {package.Imports.Count} import table entries");
            }

            // Export table — with resilience for L2's slightly non-standard format
            if (summary.ExportCount > 0 && summary.ExportOffset > 0)
            {
                stream.Seek(summary.ExportOffset, SeekOrigin.Begin);
                int successfullyRead = 0;
                for (int i = 0; i < summary.ExportCount; i++)
                {
                    try
                    {
                        var exp = new ExportTableEntry { Index = i };
                        exp.ClassIndex = stream.ReadObjectIndex(v);
                        exp.SuperIndex = stream.ReadObjectIndex(v);
                        exp.OuterIndex = new ObjectIndex(stream.ReadObjectIndexAsInt32());
                        exp.ObjectNameIndex = stream.ReadNameReference(v).Index;

                        if (v >= (uint)PackageObjectLegacyVersion.ArchetypeAddedToExports)
                            stream.ReadInt32();

                        if (v >= (uint)PackageObjectLegacyVersion.ObjectFlagsSizeExpandedTo64Bits)
                        {
                            exp.ObjectFlags = stream.ReadUInt64();
                            exp.ObjectFlags = (exp.ObjectFlags >> 32) | (exp.ObjectFlags << 32);
                        }
                        else
                            exp.ObjectFlags = stream.ReadUInt32();

                        exp.SerialSize = stream.ReadIndex(v);
                        if (exp.SerialSize > 0 || v >= (uint)PackageObjectLegacyVersion.SerialSizeConditionRemoved)
                            exp.SerialOffset = stream.ReadIndex(v);

                        if (v >= (uint)PackageObjectLegacyVersion.AddedComponentMapToExports &&
                            v < (uint)PackageObjectLegacyVersion.ComponentMapDeprecated)
                        {
                            int cc = stream.ReadInt32();
                            for (int c = 0; c < cc; c++) { stream.ReadNameReference(v); stream.ReadInt32(); }
                        }

                        if (v >= (uint)PackageObjectLegacyVersion.ExportFlagsAddedToExports)
                            exp.ExportFlags = stream.ReadUInt32();

                        if (v >= (uint)PackageObjectLegacyVersion.NetObjectCountAdded)
                        {
                            for (int g = 0; g < summary.Generations.Count; g++)
                                stream.ReadInt32();
                            exp.PackageGuid = stream.ReadGuid();
                            if (v >= (uint)PackageObjectLegacyVersion.PackageFlagsAddedToExports)
                                exp.PackageExportFlags = stream.ReadUInt32();
                        }

                        package.Exports.Add(exp);
                        successfullyRead = i + 1;
                    }
                    catch (EndOfStreamException)
                    {
                        // L2 v123/30 packages have an export count that is sometimes 1-2 higher
                        // than what fits in the data. Silently truncate.
                        break;
                    }
                }
                if (successfullyRead < summary.ExportCount)
                    Console.WriteLine($"  Export table: read {successfullyRead} of {summary.ExportCount} exports (last {summary.ExportCount - successfullyRead} truncated — L2 format quirk)");
                else
                    Console.WriteLine($"  Read {package.Exports.Count} export table entries");
            }

            return package;
        }
        catch
        {
            stream?.Dispose();
            throw;
        }
    }
}