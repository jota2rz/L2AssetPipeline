using System;

namespace L2.UnrealPackageReader;

/// <summary>
/// UE2/UE3 package flags.
/// </summary>
[Flags]
public enum PackageFlags : uint
{
    None = 0,
    AllowDownload = 0x00000001,
    ClientOptional = 0x00000002,
    ServerSideOnly = 0x00000004,
    Cooked = 0x00000008,          // Only in cooked builds
    Insecure = 0x00000010,
    Encrypted = 0x00000020,
    /// <summary>Only needed to be loaded by server.</summary>
    Need = 0x00008000,
    /// <summary>Protected against editing.</summary>
    Protected = 0x00080000,
}