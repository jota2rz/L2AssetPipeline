using System;
using System.Collections.Generic;
using System.Numerics;

namespace L2.Convert.Mesh.Converter;

/// <summary>
/// Represents a parsed UStaticMesh from a USX package.
/// </summary>
public sealed class StaticMeshData
{
    public string Name { get; set; } = "";

    /// <summary>Per-section mesh data (one section = one material slot).</summary>
    public List<MeshSection> Sections { get; set; } = new();

    /// <summary>All unique vertices for this mesh.</summary>
    public List<StaticMeshVertex> Vertices { get; set; } = new();

    /// <summary>Primary index buffer (uint16 triangle indices).</summary>
    public List<ushort> Indices { get; set; } = new();

    /// <summary>Extra UV channels beyond UV0.</summary>
    public List<UvChannel> ExtraUvChannels { get; set; } = new();

    /// <summary>Vertex colors (RGBA per vertex).</summary>
    public List<VertexColor> VertexColors { get; set; } = new();

    /// <summary>Material names (texture package references).</summary>
    public List<string> Materials { get; set; } = new();

    /// <summary>Bounding box min.</summary>
    public Vector3 BoundingBoxMin { get; set; }

    /// <summary>Bounding box max.</summary>
    public Vector3 BoundingBoxMax { get; set; }

    /// <summary>Bounding sphere center.</summary>
    public Vector3 BoundingSphereCenter { get; set; }

    /// <summary>Bounding sphere radius.</summary>
    public float BoundingSphereRadius { get; set; }

    /// <summary>Whether vertex data was loaded (not a placeholder).</summary>
    public bool HasGeometry => Vertices.Count > 0 && Indices.Count > 0 && Sections.Count > 0;
}

public sealed class MeshSection
{
    public int MaterialIndex { get; set; }
    public int FirstIndex { get; set; }
    public int FirstVertex { get; set; }
    public int LastVertex { get; set; }
    public int NumFaces { get; set; }
    public int Field4 { get; set; }
    public int FieldE { get; set; }
}

public sealed class StaticMeshVertex
{
    public Vector3 Position { get; set; }
    public Vector3 Normal { get; set; }
    public Vector2 UV { get; set; }
}

public sealed class UvChannel
{
    public List<Vector2> Data { get; set; } = new();
}

public sealed class VertexColor
{
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }
    public byte A { get; set; }
}