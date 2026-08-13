namespace L2.UnrealPackageReader;

/// <summary>
/// Package object legacy version constants. These define the version thresholds
/// at which various features were added to the unreal package format.
/// </summary>
public enum PackageObjectLegacyVersion : uint
{
    /// <summary>Name prefix size was deprecated (strings became NTL + null)</summary>
    Release64 = 64,

    /// <summary>Heritage table deprecated in favor of generations table</summary>
    HeritageTableDeprecated = 68,

    /// <summary>Depends table added</summary>
    AddedDependsTable = 68,

    /// <summary>Size prefix for strings replaced with compact index + optional Unicode</summary>
    CompactIndexDeprecated = 178,

    /// <summary>Number added to name references (e.g., Name_5)</summary>
    NumberAddedToName = 178,

    /// <summary>ObjectFlags expanded from 32-bit to 64-bit</summary>
    ObjectFlagsSizeExpandedTo64Bits = 195,

    /// <summary>Archetype index added to exports</summary>
    ArchetypeAddedToExports = 220,

    /// <summary>Total header size field added</summary>
    AddedTotalHeaderSize = 249,

    /// <summary>Serial size condition removed (always read offset even if size=0)</summary>
    SerialSizeConditionRemoved = 249,

    /// <summary>Engine version field added</summary>
    AddedEngineVersion = 245,

    /// <summary>Export flags added to exports</summary>
    ExportFlagsAddedToExports = 247,

    /// <summary>Cooker version added</summary>
    AddedCookerVersion = 277,

    /// <summary>Folder name added to summary</summary>
    AddedFolderName = 269,

    /// <summary>Compression info added (flags + chunks)</summary>
    CompressionAdded = 269,

    /// <summary>Package source added</summary>
    AddedPackageSource = 305,

    /// <summary>Additional packages to cook added</summary>
    AddedAdditionalPackagesToCook = 335,

    /// <summary>Import/export GUIDs table added</summary>
    AddedImportExportGuidsTable = 475,

    /// <summary>Thumbnail table added</summary>
    AddedThumbnailTable = 623,

    /// <summary>Texture allocations added</summary>
    AddedTextureAllocations = 767,

    /// <summary>Component map added to exports (UE3)</summary>
    AddedComponentMapToExports = 178,

    /// <summary>Component map deprecated</summary>
    ComponentMapDeprecated = 247,

    /// <summary>Net object count added to generations</summary>
    NetObjectCountAdded = 247,

    /// <summary>Package flags added to exports</summary>
    PackageFlagsAddedToExports = 475,

    /// <summary>UE3 threshold</summary>
    UE3 = 490,

    /// <summary>Primitive cast token (UE2 threshold)</summary>
    PrimitiveCastTokenAdded = 118,
}