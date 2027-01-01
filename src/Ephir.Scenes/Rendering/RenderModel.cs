using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct MaterialUniform
{
    public Vector4 BaseColor;
    public Vector4 Emissive;
    /// <summary>x: alpha cutoff, y: 1 = cut out below it, z: 1 = unlit, w: 1 = double-sided.</summary>
    public Vector4 Params;
    /// <summary>Texture coordinate transform: U and V are each (x, y, 1) · row.xyz.</summary>
    public Vector4 UvU, UvV;
}

/// <summary>A material on the GPU: its colors in a uniform buffer and its base color texture.</summary>
public sealed class RenderMaterial : IDisposable
{
    static int _nextId;
    readonly GraphicsDevice _device;
    readonly UniformBuffer<MaterialUniform> _uniform;
    readonly Texture2D _texture;
    // Pipelines infer their bind group layouts from the shader, so each pipeline needs a group of its own.
    readonly Dictionary<RenderPipeline, BindGroup> _groups = [];

    internal RenderMaterial(GraphicsDevice device, ModelMaterial material, Texture2D texture)
    {
        _device = device;
        _texture = texture;
        Source = material;
        _uniform = new UniformBuffer<MaterialUniform>(device);
        var uv = material.UvTransform;
        _uniform.Write(new MaterialUniform
        {
            BaseColor = material.BaseColor,
            Emissive = new Vector4(material.Emissive, 0),
            Params = new Vector4(material.AlphaCutoff, material.AlphaMode == MaterialAlphaMode.Mask ? 1 : 0,
                material.Unlit ? 1 : 0, material.DoubleSided ? 1 : 0),
            UvU = new Vector4(uv.M11, uv.M21, uv.M31, 0),
            UvV = new Vector4(uv.M12, uv.M22, uv.M32, 0),
        });
    }

    internal int Id { get; } = Interlocked.Increment(ref _nextId);
    public ModelMaterial Source { get; }
    public bool Transparent => Source.AlphaMode == MaterialAlphaMode.Blend;
    public bool DoubleSided => Source.DoubleSided;

    internal BindGroup For(RenderPipeline pipeline)
    {
        if (!_groups.TryGetValue(pipeline, out var group))
            _groups[pipeline] = group = BindGroup.Create(_device, pipeline, 1,
                BindingEntry.Uniform(0, _uniform), BindingEntry.Texture(1, _texture), BindingEntry.Sampler(2, _texture));
        return group;
    }

    public void Dispose()
    {
        foreach (var g in _groups.Values) g.Dispose();
        _groups.Clear();
        _uniform.Dispose();
    }
}

/// <summary>Triangles with one material, in GPU buffers.</summary>
public sealed class RenderPart : IDisposable
{
    static int _nextId;

    internal RenderPart(GraphicsDevice device, MeshPart part, RenderMaterial material, string label)
    {
        Vertices = GpuBuffer.Create<MeshVertex>(device, BufferKind.Vertex, part.Vertices, label);
        Indices = GpuBuffer.Create<uint>(device, BufferKind.Index, part.Indices, label);
        IndexCount = (uint)part.Indices.Length;
        Material = material;
        Center = (part.Min + part.Max) * 0.5f;
    }

    internal int Id { get; } = Interlocked.Increment(ref _nextId);
    internal GpuBuffer Vertices { get; }
    internal GpuBuffer Indices { get; }
    internal uint IndexCount { get; }
    public RenderMaterial Material { get; }
    /// <summary>The middle of the part's box, for sorting transparent parts by distance.</summary>
    public Vector3 Center { get; }

    public void Dispose()
    {
        Vertices.Dispose();
        Indices.Dispose();
    }
}

/// <summary>A mesh on the GPU: one <see cref="RenderPart"/> per material.</summary>
public sealed class RenderMesh
{
    internal RenderMesh(MeshData source, List<RenderPart> parts)
    {
        Source = source;
        Parts = parts;
    }

    public MeshData Source { get; }
    public IReadOnlyList<RenderPart> Parts { get; }
}

/// <summary>A whole model on the GPU: its meshes, materials and textures. Made by <see cref="ModelCache"/>.</summary>
public sealed class RenderModel : IDisposable
{
    readonly List<Texture2D> _textures = [];
    readonly List<RenderMaterial> _materials = [];
    readonly List<RenderPart> _parts = [];

    internal RenderModel(GraphicsDevice device, ModelData data, Texture2D white, string name)
    {
        Data = data;
        var textures = data.Textures.Select(t => LoadTexture(device, t, name)).ToList();
        _textures.AddRange(textures.OfType<Texture2D>());
        foreach (var m in data.Materials)
        {
            var texture = m.BaseColorTexture >= 0 && m.BaseColorTexture < textures.Count ? textures[m.BaseColorTexture] ?? white : white;
            _materials.Add(new RenderMaterial(device, m, texture));
        }
        var fallback = new RenderMaterial(device, new ModelMaterial { Name = "Default", Metallic = 0, Roughness = 0.8f }, white);
        _materials.Add(fallback);

        foreach (var mesh in data.Meshes)
        {
            var parts = new List<RenderPart>();
            foreach (var part in mesh.Parts)
            {
                if (part.Indices.Length == 0) continue;
                var material = part.Material >= 0 && part.Material < data.Materials.Count ? _materials[part.Material] : fallback;
                parts.Add(new RenderPart(device, part, material, $"{name} › {mesh.Name}"));
            }
            _parts.AddRange(parts);
            Meshes.Add(new RenderMesh(mesh, parts));
        }
    }

    public ModelData Data { get; }
    public List<RenderMesh> Meshes { get; } = [];

    /// <summary>The mesh with this key (see <see cref="ModelData.MeshKey"/>), else the first one; null for a model without meshes.</summary>
    public RenderMesh? Mesh(string? key)
    {
        int i = Data.FindMesh(key);
        return i >= 0 ? Meshes[i] : Meshes.Count > 0 ? Meshes[0] : null;
    }

    static Texture2D? LoadTexture(GraphicsDevice device, ModelTexture t, string model)
    {
        if (t.Encoded is null) return null;
        try
        {
            var settings = new TextureImportSettings { Smooth = t.Smooth, Mipmaps = t.Smooth, Repeat = t.Repeat };
            var imported = TextureImporter.Import(t.Encoded, settings, canCompress: false);
            return Texture2D.FromImported(device, imported, t.Smooth ? TextureFilter.Linear : TextureFilter.Nearest, t.Repeat, $"{model} › {t.Name}");
        }
        catch (Exception e)
        {
            Log.Warn($"{model}: texture '{t.Name}' could not be decoded: {e.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var p in _parts) p.Dispose();
        foreach (var m in _materials) m.Dispose();
        foreach (var t in _textures) t.Dispose();
        _parts.Clear();
        _materials.Clear();
        _textures.Clear();
    }
}
