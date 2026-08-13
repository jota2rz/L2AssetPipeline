using System.Numerics;

namespace L2.Convert.Animation;

// ---- UKX Package Types ----

/// <summary>
/// Raw data read from a UKX package: mesh + animations.
/// </summary>
public sealed class SkeletalMeshPackage
{
    public string PackageName { get; set; } = "";
    /// <summary>All SkeletalMesh exports in the package (preferred for batch convert).</summary>
    public List<SkeletalMeshData> Meshes { get; set; } = new();
    /// <summary>Largest / primary mesh; kept for FbxWriter compatibility.</summary>
    public SkeletalMeshData Mesh { get; set; } = new();
    public AnimationSetData Animation { get; set; } = new();
}

public sealed class SkeletalMeshData
{
    public string Name { get; set; } = "";
    public List<SkelBone> RefSkeleton { get; set; } = new();
    public int SkeletalDepth { get; set; }
    public List<SkelLodModel> LODModels { get; set; } = new();
    public List<string> TextureUris { get; set; } = new(); // Resolved PNG URIs for materials
}

public sealed class SkelBone
{
    public string Name { get; set; } = "";
    public int ParentIndex { get; set; } = -1; // -1 for root
    public int NumChildren { get; set; }
    public Quaternion Orientation { get; set; } = Quaternion.Identity; // local, relative to parent
    public Vector3 Position { get; set; } = Vector3.Zero;               // local, relative to parent
}

public sealed class SkelLodModel
{
    public List<SkelVertex> Vertices { get; set; } = new();
    public List<ushort> Indices { get; set; } = new();
    public List<SkelSection> Sections { get; set; } = new();
}

public sealed class SkelVertex
{
    public Vector3 Position { get; set; }
    public Vector3 Normal { get; set; }
    public Vector2 UV { get; set; }
    public float[] Weights { get; set; } = new float[4]; // up to 4 bone weights
    public int[] BoneIndices { get; set; } = new int[4]; // bone indices (-1 = unused)
}

public sealed class SkelSection
{
    public int MaterialIndex { get; set; }
    public int FirstIndex { get; set; }
    public int NumFaces { get; set; }
    public int MaxInfluences { get; set; }
    public List<int> BoneMap { get; set; } = new(); // LineageBoneMap: local→global bone indices
}

// ---- Animation Types ----

public sealed class AnimationSetData
{
    public List<AnimBoneRef> RefBones { get; set; } = new();
    public List<AnimSequence> Sequences { get; set; } = new();
}

public sealed class AnimBoneRef
{
    public string Name { get; set; } = "";
    public int ParentIndex { get; set; } = -1;
}

public sealed class AnimSequence
{
    public string Name { get; set; } = "";
    public int NumFrames { get; set; }
    public float Rate { get; set; } = 30f; // fps
    public List<AnimTrack> Tracks { get; set; } = new(); // one per bone
    public Vector3 RootSpeed3D { get; set; }
    public float TrackTime { get; set; }
}

public sealed class AnimTrack
{
    /// <summary>Bone index in the mesh's RefSkeleton (-1 = no track).</summary>
    public int BoneIndex { get; set; } = -1;
    public List<Quaternion> KeyQuat { get; set; } = new();   // rotation keys
    public List<Vector3> KeyPos { get; set; } = new();       // position keys
    public List<float> KeyTime { get; set; } = new();        // time values (N-1 for N keys)
}

// ---- Conversion Result ----

public sealed class AnimationConversionResult
{
    public string PackageName { get; set; } = "";
    public int MeshCount { get; set; }
    public int AnimCount { get; set; }
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public List<string> Errors { get; set; } = new();
}