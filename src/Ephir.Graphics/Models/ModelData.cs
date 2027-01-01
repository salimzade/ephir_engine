using System.Numerics;
using System.Runtime.InteropServices;

namespace Ephir.Graphics;

/// <summary>A mesh vertex: position, normal, texture coordinate and color (linear, multiplies the material's color).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct MeshVertex : IVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 Uv;
    public Vector4 Color;

    public MeshVertex(Vector3 position, Vector3 normal, Vector2 uv)
    {
        Position = position;
        Normal = normal;
        Uv = uv;
        Color = Vector4.One;
    }

    public const int Size = 48;

    public static VertexLayout Layout { get; } = new(Size,
    [
        new(0, VertexFormat.Float32x3, 0),
        new(1, VertexFormat.Float32x3, 12),
        new(2, VertexFormat.Float32x2, 24),
        new(3, VertexFormat.Float32x4, 32),
    ]);
}

/// <summary>Triangles of a mesh that share one material.</summary>
public sealed class MeshPart
{
    public required MeshVertex[] Vertices { get; init; }
    /// <summary>Three per triangle, counter-clockwise when seen from the front.</summary>
    public required uint[] Indices { get; init; }
    /// <summary>The joints that move each vertex, or null for a mesh without bones.</summary>
    public SkinVertex[]? Skin { get; init; }
    /// <summary>Index into <see cref="ModelData.Materials"/>, or -1 for the default material.</summary>
    public int Material { get; init; } = -1;
    public Vector3 Min { get; init; }
    public Vector3 Max { get; init; }

    /// <summary>A part whose box is measured from its vertices.</summary>
    public static MeshPart Create(MeshVertex[] vertices, uint[] indices, int material = -1, SkinVertex[]? skin = null)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in vertices)
        {
            min = Vector3.Min(min, v.Position);
            max = Vector3.Max(max, v.Position);
        }
        if (vertices.Length == 0) min = max = Vector3.Zero;
        return new MeshPart { Vertices = vertices, Indices = indices, Material = material, Skin = skin, Min = min, Max = max };
    }
}

/// <summary>A named piece of geometry, made of one part per material.</summary>
public sealed class MeshData
{
    public string Name { get; init; } = "";
    public List<MeshPart> Parts { get; init; } = [];
    public Vector3 Min => Parts.Count == 0 ? Vector3.Zero : Parts.Select(p => p.Min).Aggregate(Vector3.Min);
    public Vector3 Max => Parts.Count == 0 ? Vector3.Zero : Parts.Select(p => p.Max).Aggregate(Vector3.Max);
}

public enum MaterialAlphaMode
{
    /// <summary>Alpha is ignored.</summary>
    Opaque,
    /// <summary>Pixels below the cutoff are cut out (leaves, fences); the rest is solid.</summary>
    Mask,
    /// <summary>Blended with what is behind, drawn after solid things.</summary>
    Blend,
}

/// <summary>How a model's surface looks, as exported (glTF metallic-roughness).</summary>
public sealed class ModelMaterial
{
    public string Name { get; init; } = "";
    /// <summary>Linear RGBA.</summary>
    public Vector4 BaseColor { get; init; } = Vector4.One;
    /// <summary>Index into <see cref="ModelData.Textures"/>, or -1.</summary>
    public int BaseColorTexture { get; init; } = -1;
    /// <summary>Applied to texture coordinates before sampling (KHR_texture_transform): tiling, offset and rotation.</summary>
    public Matrix3x2 UvTransform { get; init; } = Matrix3x2.Identity;
    /// <summary>Which of the file's texture coordinate sets the textures use; the loader puts it in <see cref="MeshVertex.Uv"/>.</summary>
    public int UvSet { get; init; }
    public Vector3 Emissive { get; init; }
    public float Metallic { get; init; } = 1f;
    public float Roughness { get; init; } = 1f;
    /// <summary>Index of a texture whose green multiplies <see cref="Roughness"/> and blue <see cref="Metallic"/>, or -1.</summary>
    public int MetallicRoughnessTexture { get; init; } = -1;
    /// <summary>Index of a texture with the surface's small bumps as directions (tangent space, +Y up), or -1.</summary>
    public int NormalTexture { get; init; } = -1;
    public float NormalScale { get; init; } = 1f;
    /// <summary>Index of a texture whose red is how much soft light reaches corners and cracks, or -1.</summary>
    public int OcclusionTexture { get; init; } = -1;
    /// <summary>0: <see cref="OcclusionTexture"/> has no effect. 1: all of it.</summary>
    public float OcclusionStrength { get; init; } = 1f;
    public MaterialAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    /// <summary>KHR_materials_unlit: the color as it is, without lighting.</summary>
    public bool Unlit { get; init; }
}

/// <summary>An image used by a model, still encoded (PNG or JPEG), with how it is sampled.</summary>
public sealed class ModelTexture
{
    public string Name { get; init; } = "";
    /// <summary>The encoded file, or null when the image could not be found.</summary>
    public byte[]? Encoded { get; init; }
    public bool Smooth { get; init; } = true;
    public bool Repeat { get; init; } = true;
}

/// <summary>A node of the model's tree: a transform relative to its parent, maybe with a mesh.</summary>
public sealed class ModelNode
{
    public string Name { get; init; } = "";
    public Vector3 Translation { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public Vector3 Scale { get; init; } = Vector3.One;
    /// <summary>Index into <see cref="ModelData.Meshes"/>, or -1.</summary>
    public int Mesh { get; init; } = -1;
    /// <summary>Index into <see cref="ModelData.Skins"/> of the bones that move the mesh, or -1.</summary>
    public int Skin { get; init; } = -1;
    public int[] Children { get; init; } = [];

    /// <summary>Where the node is when nothing animates it.</summary>
    public NodePose Rest => new(Translation, Rotation, Scale);
}

/// <summary>A model read from a glTF or GLB file: its node tree, meshes, materials, textures, bones and animations, on the CPU.</summary>
public sealed class ModelData
{
    public List<ModelNode> Nodes { get; init; } = [];
    /// <summary>The top nodes of the default scene.</summary>
    public int[] Roots { get; init; } = [];
    public List<MeshData> Meshes { get; init; } = [];
    public List<ModelMaterial> Materials { get; init; } = [];
    public List<ModelTexture> Textures { get; init; } = [];
    public List<ModelSkin> Skins { get; init; } = [];
    public List<ModelClip> Clips { get; init; } = [];

    /// <summary>
    /// The name a mesh is referred to by: its own name when no other mesh shares it, else <c>#index</c>.
    /// Names survive re-exporting a model with more objects, indices don't.
    /// </summary>
    public string MeshKey(int index) => Key(Meshes, m => m.Name, index);

    /// <summary>The mesh with this key (see <see cref="MeshKey"/>), or -1.</summary>
    public int FindMesh(string? key) => Find(Meshes, m => m.Name, key);

    /// <summary>The name a clip is played by, made like <see cref="MeshKey"/>.</summary>
    public string ClipKey(int index) => Key(Clips, c => c.Name, index);

    /// <summary>The clip with this key (see <see cref="ClipKey"/>), or -1.</summary>
    public int FindClip(string? key) => Find(Clips, c => c.Name, key);

    /// <summary>The bones that move a mesh, or null.</summary>
    public ModelSkin? SkinOf(int mesh)
    {
        foreach (var n in Nodes)
            if (n.Mesh == mesh && n.Skin >= 0 && n.Skin < Skins.Count) return Skins[n.Skin];
        return null;
    }

    static string Key<T>(List<T> items, Func<T, string> nameOf, int index)
    {
        var name = nameOf(items[index]);
        if (name.Length == 0 || name.StartsWith('#')) return $"#{index}";
        for (int i = 0; i < items.Count; i++)
            if (i != index && nameOf(items[i]) == name) return $"#{index}";
        return name;
    }

    static int Find<T>(List<T> items, Func<T, string> nameOf, string? key)
    {
        if (string.IsNullOrEmpty(key)) return -1;
        if (key[0] == '#') return int.TryParse(key.AsSpan(1), out int i) && i >= 0 && i < items.Count ? i : -1;
        return items.FindIndex(x => nameOf(x) == key);
    }
}
