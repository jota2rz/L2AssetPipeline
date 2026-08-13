using System.Collections.Generic;
using System.Numerics;

namespace L2.Convert.Mesh;

/// <summary>
/// Represents a single static mesh LOD extracted from a USX package.
/// </summary>
public sealed class StaticMeshLod
{
    /// <summary>Per-vertex positions in glTF file space (Y-up meters; glTFast −X → Unity mirrored X).</summary>
    public List<Vector3> Positions { get; set; } = new();

    /// <summary>Per-vertex normals (packed bytes unpacked to floats, range [-1,1]).</summary>
    public List<Vector3> Normals { get; set; } = new();

    /// <summary>Per-vertex UV0 coordinates.</summary>
    public List<Vector2> UV0 { get; set; } = new();

    /// <summary>Optional extra UV channels (TEXCOORD_1+).</summary>
    public List<List<Vector2>> ExtraUVs { get; set; } = new();

    /// <summary>
    /// Per-vertex RGBA (0–1) from UE2 <c>ColorStream</c> (<c>FColor</c> BGRA).
    /// Empty when all-white / unused (FIX-P1.3-07 only exports non-white).
    /// </summary>
    public List<Vector4> Colors { get; set; } = new();

    /// <summary>Triangle indices (flattened, 3 per face).</summary>
    public List<ushort> Indices { get; set; } = new();

    /// <summary>Mesh sections (material groups) within this LOD.</summary>
    public List<MeshSection> Sections { get; set; } = new();
}

/// <summary>
/// A material group (section) within a mesh LOD.
/// </summary>
public sealed class MeshSection
{
    /// <summary>UE2 <c>FStaticMeshSection.IsStrip</c> (Interlude in-memory +4; disk INT before FirstIndex).</summary>
    public bool IsStrip { get; set; }

    /// <summary>Index into Indices where this section starts.</summary>
    public int FirstIndex { get; set; }

    /// <summary>Number of triangles (faces) in this section.</summary>
    public int NumFaces { get; set; }

    /// <summary>Material name referenced by this section (from the package's materials list).</summary>
    public string MaterialName { get; set; } = string.Empty;
}

/// <summary>
/// Complete static mesh data extracted from a UStaticMesh export.
/// </summary>
public sealed class StaticMeshData
{
    /// <summary>Mesh name (from the export table).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Bounding box.</summary>
    public BoundingBox Bounds { get; set; } = new();

    /// <summary>LOD levels.</summary>
    public List<StaticMeshLod> Lods { get; set; } = new();

    /// <summary>Slot UMaterial names (Package.ObjectName from Materials(Index).Material).</summary>
    public List<string> Materials { get; set; } = new();

    /// <summary>Raw ColorStream length before skip (AUDIT-GH-MESH / vertex color gap).</summary>
    public int ColorStreamCount { get; set; }

    /// <summary>Raw AlphaStream length before skip.</summary>
    public int AlphaStreamCount { get; set; }

    /// <summary>True if ColorStream has any non-white (≠ 0xFFFFFFFF) entry.</summary>
    public bool HasNonWhiteVertexColors { get; set; }
}

/// <summary>
/// Axis-aligned bounding box.
/// </summary>
public sealed class BoundingBox
{
    public Vector3 Min { get; set; }
    public Vector3 Max { get; set; }

    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;
}