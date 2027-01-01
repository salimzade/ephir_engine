using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct MaterialUniform
{
    public Vector4 BaseColor;
    public Vector4 Emissive;
    /// <summary>x: alpha cutoff, y: 1 = cut out below it, z: a <see cref="MaterialShading"/>, w: 1 = double-sided.</summary>
    public Vector4 Params;
    /// <summary>x: metallic, y: roughness, z: toon steps, w: strength of the normal map (0 = none).</summary>
    public Vector4 Surface;
    /// <summary>Texture coordinate transform: U and V are each (x, y, 1) · row.xyz. U.w: 1 = additive.</summary>
    public Vector4 UvU, UvV;
    /// <summary>x: how much the occlusion map counts.</summary>
    public Vector4 Extra;
}

/// <summary>The images of a material; null where it has none.</summary>
/// <param name="Surface">Green: roughness, blue: metallic.</param>
/// <param name="Occlusion">Red: how much soft light gets there.</param>
readonly record struct MaterialMaps(Texture2D? Color, Texture2D? Surface = null, Texture2D? Normal = null, Texture2D? Occlusion = null);

/// <summary>
/// A material on the GPU, ready to draw meshes with: a model's own, or a <see cref="Scenes.Material"/> in the place of one.
/// </summary>
public sealed class RenderMaterial : IDisposable
{
    static int _nextId;
    readonly GraphicsDevice _device;
    readonly UniformBuffer<MaterialUniform> _uniform;
    readonly RenderMaterial? _own;
    readonly Texture2D _texture, _white, _surfaceMap, _normalMap, _occlusionMap;
    /// <summary>Its sampler reads the maps: the material's own always repeat and are smooth, a model's are as the model says.</summary>
    readonly Texture2D _sampled;
    readonly bool _smooth;
    readonly BindGroupCache _groups = new();
    readonly ShaderProgram _program;
    readonly MaterialBindings? _bindings;
    readonly BlendMode _blend;
    bool _cutout;
    int _changes;
    readonly MaterialUniform _values;
    /// <summary>What the uniform holds now.</summary>
    MaterialUniform _current;

    /// <summary>A model's own material.</summary>
    internal RenderMaterial(GraphicsDevice device, ShaderProgram program, ModelMaterial material, Texture2D texture, Texture2D white,
        Texture2D? surfaceMap = null, Texture2D? normalMap = null, Texture2D? occlusionMap = null)
    {
        _device = device;
        _program = program;
        _texture = texture;
        _white = white;
        _surfaceMap = surfaceMap ?? white;
        _normalMap = normalMap ?? white;
        _occlusionMap = occlusionMap ?? white;
        _sampled = surfaceMap ?? normalMap ?? occlusionMap ?? texture;
        _blend = material.AlphaMode == MaterialAlphaMode.Blend ? BlendMode.Alpha : BlendMode.Opaque;
        Source = material;
        DoubleSided = material.DoubleSided;
        _cutout = material.AlphaMode == MaterialAlphaMode.Mask;
        var uv = material.UvTransform;
        _values = new MaterialUniform
        {
            BaseColor = material.BaseColor,
            Emissive = new Vector4(material.Emissive, 0),
            Params = new Vector4(material.AlphaCutoff, material.AlphaMode == MaterialAlphaMode.Mask ? 1 : 0,
                (float)(material.Unlit ? MaterialShading.Unlit : MaterialShading.Pbr), material.DoubleSided ? 1 : 0),
            Surface = new Vector4(material.Metallic, material.Roughness, 1, normalMap is null ? 0 : material.NormalScale),
            UvU = new Vector4(uv.M11, uv.M21, uv.M31, 0),
            UvV = new Vector4(uv.M12, uv.M22, uv.M32, 0),
            Extra = new Vector4(occlusionMap is null ? 0 : Math.Clamp(material.OcclusionStrength, 0, 1), 0, 0, 0),
        };
        _uniform = new UniformBuffer<MaterialUniform>(device);
        _uniform.Write(_values);
        _current = _values;
    }

    /// <summary>
    /// <paramref name="material"/> in the place of a model's <paramref name="own"/> one. Without a texture of its own it
    /// keeps the model's texture, color, glow and normal map.
    /// </summary>
    internal RenderMaterial(GraphicsDevice device, RenderMaterial own, Material material, ShaderProgram program, MaterialMaps maps,
        MaterialBindings? bindings, bool failed, Texture2D white)
    {
        _device = device;
        _own = own;
        _program = failed ? own._program : program;
        _white = white;
        (_texture, _surfaceMap, _normalMap, _occlusionMap) = Textures(own, maps, failed, white);
        _smooth = maps.Surface is not null || maps.Normal is not null || maps.Occlusion is not null;
        _sampled = _smooth ? maps.Surface ?? maps.Normal ?? maps.Occlusion! : own._sampled;
        _bindings = failed ? null : bindings;
        _blend = BlendOf(material, failed);
        Source = own.Source;
        DoubleSided = BothSides(material, own, maps.Color);
        _uniform = new UniformBuffer<MaterialUniform>(device);
        Write(material, maps, failed);
    }

    static (Texture2D Color, Texture2D Surface, Texture2D Normal, Texture2D Occlusion) Textures(RenderMaterial own, MaterialMaps maps, bool failed, Texture2D white)
    {
        if (failed) return (white, white, white, white);
        bool keep = maps.Color is null; // another image has other bumps
        // Metallic and roughness are the material's: the model's map would change them.
        return (maps.Color ?? own._texture, maps.Surface ?? white, maps.Normal ?? (keep ? own._normalMap : white), maps.Occlusion ?? (keep ? own._occlusionMap : white));
    }

    internal int Id { get; } = Interlocked.Increment(ref _nextId);
    public ModelMaterial Source { get; }

    /// <summary>Its meshes can be merged into one with others (see <see cref="StaticBatches"/>): solid, and no shader of its own that could use where the object is.</summary>
    internal bool CanBatch => !Transparent && !_program.Custom && !_program.MovesVertices && _bindings is null;

    /// <summary>Draws exactly as <paramref name="other"/> does: same shader, textures, blending and values.</summary>
    internal bool SameLook(RenderMaterial other) =>
        ReferenceEquals(this, other) ||
        _program == other._program && _blend == other._blend && DoubleSided == other.DoubleSided && _cutout == other._cutout &&
        _bindings is null && other._bindings is null && _smooth == other._smooth && _sampled == other._sampled &&
        _texture == other._texture && _surfaceMap == other._surfaceMap && _normalMap == other._normalMap && _occlusionMap == other._occlusionMap &&
        _current.BaseColor == other._current.BaseColor && _current.Emissive == other._current.Emissive && _current.Params == other._current.Params &&
        _current.Surface == other._current.Surface && _current.UvU == other._current.UvU && _current.UvV == other._current.UvV &&
        _current.Extra == other._current.Extra;

    /// <summary>Equal for materials with the <see cref="SameLook"/>.</summary>
    internal int LookHash => HashCode.Combine(_program, _texture, _current.BaseColor, _current.Surface, _current.Params, _current.Emissive);
    public bool Transparent => _blend != BlendMode.Opaque;
    public bool DoubleSided { get; }
    internal bool IsDisposed { get; private set; }

    static BlendMode BlendOf(Material material, bool failed) => failed ? BlendMode.Opaque : material.Blend switch
    {
        MaterialBlend.Transparent => BlendMode.Alpha,
        MaterialBlend.Additive => BlendMode.Additive,
        _ => BlendMode.Opaque,
    };

    static bool BothSides(Material material, RenderMaterial own, Texture2D? texture) => material.DoubleSided || texture is null && own.DoubleSided;

    /// <summary>Uploads a changed material. False when the change needs a new object (another shader, texture, blending…).</summary>
    internal bool Update(Material material, ShaderProgram program, MaterialMaps maps, MaterialBindings? bindings, bool failed)
    {
        if (_own is not { } own || _program != (failed ? own._program : program) || 
            (_texture, _surfaceMap, _normalMap, _occlusionMap) != Textures(own, maps, failed, _white) ||
            _bindings != (failed ? null : bindings) || _blend != BlendOf(material, failed) || DoubleSided != BothSides(material, own, maps.Color)) return false;
        Write(material, maps, failed);
        return true;
    }

    void Write(Material material, MaterialMaps maps, bool failed)
    {
        _changes++;
        _cutout = !failed && material.Blend == MaterialBlend.Cutout;
        if (failed)
        {
            _uniform.Write(_current = new MaterialUniform { BaseColor = new Vector4(1, 0, 1, 1), Params = new Vector4(0, 0, (float)MaterialShading.Unlit, DoubleSided ? 1 : 0) });
            return;
        }
        var look = maps.Color is null ? _own!._values : new MaterialUniform { BaseColor = Vector4.One, UvU = Vector4.UnitX, UvV = Vector4.UnitY };
        Color c = material.Color, e = material.Emissive;
        _uniform.Write(_current = new MaterialUniform
        {
            BaseColor = look.BaseColor * new Vector4(c.R, c.G, c.B, c.A),
            Emissive = look.Emissive + new Vector4(e.R, e.G, e.B, 0),
            Params = new Vector4(material.AlphaCutoff, material.Blend == MaterialBlend.Cutout ? 1 : 0, (float)material.Shading, DoubleSided ? 1 : 0),
            Surface = new Vector4(Math.Clamp(material.Metallic, 0, 1), Math.Clamp(material.Roughness, 0, 1), Math.Max(material.ToonSteps, 1),
                maps.Normal is null ? look.Surface.W * material.NormalStrength : material.NormalStrength),
            UvU = look.UvU * material.Tiling.X + new Vector4(0, 0, material.Offset.X, _blend == BlendMode.Additive ? 1 : 0),
            UvV = look.UvV * material.Tiling.Y + new Vector4(0, 0, material.Offset.Y, 0),
            Extra = new Vector4(Math.Clamp(material.OcclusionStrength, 0, 1) * (maps.Occlusion is null ? look.Extra.X : 1), 0, 0, 0),
        });
    }

    /// <summary>The pipeline to draw with; <paramref name="mirrored"/> when the transform turns the faces around.</summary>
    internal RenderPipeline Pipeline(bool mirrored, TextureFormat format) =>
        _program.Pipeline(_blend, DoubleSided ? CullMode.None : mirrored ? CullMode.Front : CullMode.Back, depthWrite: !Transparent, format: format)
        ?? throw new InvalidOperationException($"The pipeline of '{_program.Name}' failed to build.");

    /// <summary>The pipeline that draws only its depth, for shadows. Null when it throws none, or the GPU rejects it.</summary>
    internal RenderPipeline? DepthPipeline => Transparent ? null : _program.DepthPipeline(holes: _cutout || _program.Discards);

    /// <summary>The shader moves vertices out of the mesh's box.</summary>
    internal bool MovesVertices => _program.MovesVertices;

    /// <summary>
    /// A number for what one copy looks like in a shadow map: the same as long as its shadow is. 0 when there is no telling.
    /// </summary>
    internal ulong ShadowSignature(RenderPart part, in MeshInstance instance, RenderPipeline pipeline)
    {
        if (_program.Restless || instance.N1.W > 0) return 0; // or bones
        ulong hash = ShadowCache.Mix((ulong)(uint)part.Id << 32 | (uint)pipeline.Id, instance.World);
        if (_cutout || _program.Discards || _program.Custom)
        {
            hash = ShadowCache.Mix(hash, (ulong)(uint)Id << 32 | (uint)_changes);
            hash = ShadowCache.Mix(hash, (ulong)(uint)_texture.Version);
            if (_bindings is not null)
                foreach (var texture in _bindings.Textures.Values) hash = ShadowCache.Mix(hash, (ulong)(uint)texture.Version);
            var tint = instance.Tint;
            hash = ShadowCache.Mix(hash, (ulong)BitConverter.SingleToUInt32Bits(tint.X) << 32 | BitConverter.SingleToUInt32Bits(tint.Y));
            hash = ShadowCache.Mix(hash, (ulong)BitConverter.SingleToUInt32Bits(tint.Z) << 32 | BitConverter.SingleToUInt32Bits(tint.W));
        }
        return Math.Max(hash, 1);
    }

    /// <summary>Binds the material's groups for one of its pipelines.</summary>
    internal void Bind(RenderPass pass, RenderPipeline pipeline)
    {
        pass.SetBindGroup(1, _groups.For(pipeline, p => BindGroup.Create(_device, p, 1,
            BindingEntry.Uniform(0, _uniform), BindingEntry.Texture(1, _texture), BindingEntry.Sampler(2, _texture),
            BindingEntry.Texture(3, _surfaceMap), BindingEntry.Texture(4, _normalMap),
            BindingEntry.Texture(5, _occlusionMap), _smooth ? BindingEntry.SmoothSampler(6, _sampled) : BindingEntry.Sampler(6, _sampled))));
        if (_bindings is not null) pass.SetBindGroup(2, _bindings.For(pipeline));
    }

    public void Dispose()
    {
        IsDisposed = true;
        _groups.Dispose();
        _uniform.Dispose();
    }
}

/// <summary>Triangles with one material, in GPU buffers.</summary>
public sealed class RenderPart : IDisposable
{
    static int _nextId;

    internal RenderPart(GraphicsDevice device, MeshPart part, RenderMaterial material, string label, (uint[] Indices, MeshBlock[] Blocks)? split = null)
    {
        _device = device;
        Vertices = GpuBuffer.Create<MeshVertex>(device, BufferKind.Vertex, part.Vertices, label);
        Indices = GpuBuffer.Create<uint>(device, BufferKind.Index, split?.Indices ?? part.Indices, label);
        Blocks = split?.Blocks ?? [];
        if (part.Skin is { Length: > 0 }) Joints = GpuBuffer.Create<SkinVertex>(device, BufferKind.Vertex, part.Skin, label);
        IndexCount = (uint)part.Indices.Length;
        Material = material;
        Slot = part.Material;
        Source = part;
        Center = (part.Min + part.Max) * 0.5f;
        HalfSize = (part.Max - part.Min) * 0.5f;
    }

    /// <summary>The same part with baked light on its vertices.</summary>
    /// <param name="own">Keeps its buffers; this one only uses them.</param>
    internal RenderPart(RenderPart own, GpuBuffer light, int kind)
    {
        (Vertices, Indices, Blocks, Joints, IndexCount) = (own.Vertices, own.Indices, own.Blocks, own.Joints, own.IndexCount);
        (Material, Slot, Center, HalfSize, Light, LightKind, _borrows) = (own.Material, own.Slot, own.Center, own.HalfSize, light, kind, true);
        Source = own.Source;
    }

    /// <summary>A simpler version: the same vertices as <paramref name="own"/>, fewer triangles.</summary>
    RenderPart(RenderPart own, MeshPart simpler, (uint[] Indices, MeshBlock[] Blocks)? split)
    {
        _device = own._device;
        (Vertices, Joints, Material, Slot, Center, HalfSize, Source) = (own.Vertices, own.Joints, own.Material, own.Slot, own.Center, own.HalfSize, simpler);
        Indices = GpuBuffer.Create<uint>(_device!, BufferKind.Index, split?.Indices ?? simpler.Indices, "level of detail");
        IndexCount = (uint)simpler.Indices.Length;
        Blocks = split?.Blocks ?? [];
        _ownsIndices = true;
        _borrows = true;
    }

    readonly GraphicsDevice? _device;
    readonly bool _borrows, _ownsIndices;

    // ---------------------------------------------------------------- levels of detail

    /// <summary>Parts with fewer triangles don't get simpler versions.</summary>
    internal const int LodMinTriangles = 1500;
    /// <summary>For each level: what share of the triangles it aims for, and how far the surface may move (share of the part's size).</summary>
    static readonly (float Share, float Error)[] LodSteps = [(0.5f, 0.008f), (0.25f, 0.02f), (0.12f, 0.05f)];
    /// <summary>Screen sizes (the part's radius over half the view's height) below which each level is drawn.</summary>
    internal static readonly float[] LodScreenSizes = [0.3f, 0.14f, 0.06f];

    RenderPart[] _lods = [];
    Task<MeshPart[]>? _making;
    bool _taken, _disposed;

    /// <summary>It has simpler versions, or they are being made.</summary>
    internal bool HasLods => _making is not null;

    /// <summary>Simpler versions, coarser each, once they are made.</summary>
    internal IReadOnlyList<RenderPart> Lods => _lods;

    /// <summary>Starts making simpler versions in the background, for a big part.</summary>
    internal void MakeLods()
    {
        if (_making is not null || Source.Indices.Length / 3 < LodMinTriangles || LightKind != 0 || _device is null) return;
        var source = Source;
        float size = HalfSize.Length();
        _making = Task.Run(() => Simplified(source, size));
    }

    internal static MeshPart[] Simplified(MeshPart source, float size)
    {
        var positions = source.Vertices.Select(v => v.Position).ToArray();
        var levels = new List<MeshPart>();
        var indices = source.Indices;
        int full = source.Indices.Length / 3;
        foreach (var (share, error) in LodSteps)
        {
            var fewer = MeshSimplifier.Simplify(positions, indices, (int)(full * share), size * error, out _);
            if (fewer.Length > indices.Length * 0.8f) break; // hardly simpler: stop here
            levels.Add(new MeshPart { Vertices = source.Vertices, Indices = fewer, Skin = source.Skin, Material = source.Material, Min = source.Min, Max = source.Max });
            indices = fewer;
        }
        return levels.ToArray();
    }

    /// <summary>The level for a part this big on screen (see <see cref="LodScreenSizes"/>): this one, or a simpler version.</summary>
    internal RenderPart ForScreenSize(float size)
    {
        if (!_taken && _making is { IsCompleted: true } done)
        {
            _taken = true;
            if (done.IsFaulted) Log.Warn($"Simpler versions of a mesh could not be made: {done.Exception?.InnerException?.Message}");
            if (done.IsCompletedSuccessfully && !_disposed)
                _lods = done.Result.Select(m => new RenderPart(this, m, m.Indices.Length >= MeshBlocks.Smallest * 3 ? MeshBlocks.Split(m) : null)).ToArray();
        }
        int level = 0;
        while (level < _lods.Length && size < LodScreenSizes[level]) level++;
        return level == 0 ? this : _lods[level - 1];
    }

    /// <summary>A number for each vertex about its baked light, or null.</summary>
    internal GpuBuffer? Light { get; init; }
    /// <summary>What the numbers are: <see cref="BakedMaps.InMaps"/> or <see cref="BakedMaps.InVertices"/>; 0 without them.</summary>
    internal int LightKind { get; init; }

    internal int Id { get; } = Interlocked.Increment(ref _nextId);
    internal GpuBuffer Vertices { get; }
    internal GpuBuffer Indices { get; }
    /// <summary>A <see cref="SkinVertex"/> for each vertex, or null for a part without bones.</summary>
    internal GpuBuffer? Joints { get; }
    internal uint IndexCount { get; }
    /// <summary>Pieces that can be drawn without the rest (see <see cref="MeshBlocks"/>); none for a part that is always drawn whole.</summary>
    internal MeshBlock[] Blocks { get; }
    public RenderMaterial Material { get; }
    /// <summary>Its triangles on the CPU.</summary>
    internal MeshPart Source { get; }
    /// <summary>Which of the model's materials it has (see <see cref="ModelData.Materials"/>), or -1 for none.</summary>
    public int Slot { get; }
    /// <summary>The middle of the part's box, for sorting transparent parts by distance.</summary>
    public Vector3 Center { get; }
    internal Vector3 HalfSize { get; }

    public void Dispose()
    {
        _disposed = true;
        foreach (var lod in _lods) lod.Dispose();
        _lods = [];
        Light?.Dispose();
        if (_ownsIndices) Indices.Dispose();
        if (_borrows) return;
        Vertices.Dispose();
        Indices.Dispose();
        Joints?.Dispose();
    }

    /// <summary>Binds the vertices and indices; the instances are in slot 1.</summary>
    internal void Bind(RenderPass pass)
    {
        pass.SetVertexBuffer(0, Vertices);
        // Every mesh goes through one shader. It doesn't look at the joints of a part without bones, so any buffer that is long enough does.
        pass.SetVertexBuffer(2, Joints ?? Vertices);
        pass.SetVertexBuffer(3, Light ?? Vertices);
        pass.SetIndexBuffer(Indices, IndexFormat.Uint32);
    }

    /// <summary>The box around the part when it isn't bent by bones.</summary>
    internal Bounds WorldBounds(in Matrix4x4 world) => BoxAround(Center, HalfSize, world);

    internal static Bounds BoxAround(Vector3 middle, Vector3 half, in Matrix4x4 world)
    {
        var size = Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * half.X + Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * half.Y +
            Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * half.Z;
        var center = Vector3.Transform(middle, world);
        return new Bounds(center - size, center + size);
    }

    /// <summary>More copies than this are drawn whole, in one call.</summary>
    const int MaxInPieces = 8;

    /// <summary>Draws copies of the part, without the blocks that are out of sight.</summary>
    /// <param name="instances">Those in the buffer from <paramref name="first"/> on.</param>
    /// <param name="pieces">Room to work in.</param>
    internal void Draw(RenderPass pass, RenderMaterial material, ReadOnlySpan<MeshInstance> instances, uint first, in Frustum frustum,
        List<(uint First, uint Count)> pieces)
    {
        if (Blocks.Length == 0 || instances.Length > MaxInPieces || material.MovesVertices)
        {
            pass.DrawIndexed(IndexCount, (uint)instances.Length, 0, 0, first);
            return;
        }
        for (int i = 0; i < instances.Length; i++)
        {
            MeshBlocks.Visible(Blocks, instances[i].World, frustum, pieces);
            foreach (var (start, count) in pieces) pass.DrawIndexed(count, 1, start, 0, first + (uint)i);
        }
    }
}

/// <summary>A mesh on the GPU: one <see cref="RenderPart"/> per material.</summary>
public sealed class RenderMesh
{
    internal RenderMesh(MeshData source, List<RenderPart> parts)
    {
        Source = source;
        Parts = parts;
        Center = (source.Min + source.Max) * 0.5f;
    }

    public MeshData Source { get; }
    public IReadOnlyList<RenderPart> Parts { get; }
    /// <summary>The middle of its box.</summary>
    internal Vector3 Center { get; }
}

/// <summary>A whole model on the GPU: its meshes, materials and textures. Made by <see cref="ModelCache"/>.</summary>
public sealed class RenderModel : IDisposable
{
    readonly List<Texture2D> _textures = [];
    readonly List<RenderMaterial> _materials = [];
    readonly List<RenderPart> _parts = [];

    readonly SharedTextures? _shared;

    internal RenderModel(GraphicsDevice device, ShaderProgram program, ModelData data, Texture2D white, string name, string? asset = null,
        SharedTextures? shared = null)
    {
        Data = data;
        _shared = shared;
        var loaded = new Dictionary<ModelTextures.Use, Texture2D>();
        foreach (var (use, image) in ModelTextures.Import(data, ModelTextures.Used(data), asset, device.SupportsBlockCompression, device.MaxTextureSize))
        {
            var t = data.Textures[use.Index];
            var filter = t.Smooth ? TextureFilter.Linear : TextureFilter.Nearest;
            var texture = shared?.Get(device, image, filter, t.Repeat, use.Linear, $"{name} › {t.Name}")
                ?? Texture2D.FromImported(device, image, filter, t.Repeat, $"{name} › {t.Name}", use.Linear);
            loaded[use] = texture;
            _textures.Add(texture);
        }
        Texture2D? Texture(int index, bool linear = false) => loaded.GetValueOrDefault(new(index, linear));
        foreach (var m in data.Materials)
            _materials.Add(new RenderMaterial(device, program, m, Texture(m.BaseColorTexture) ?? white, white,
                Texture(m.MetallicRoughnessTexture, linear: true), Texture(m.NormalTexture, linear: true), Texture(m.OcclusionTexture, linear: true)));
        var fallback = new RenderMaterial(device, program, new ModelMaterial { Name = "Default", Metallic = 0, Roughness = Material.DefaultRoughness }, white, white);
        _materials.Add(fallback);

        // Blended triangles keep their order: it shows.
        var splits = new ConcurrentDictionary<MeshPart, (uint[], MeshBlock[])?>();
        Parallel.ForEach(data.Meshes.SelectMany(m => m.Parts).Where(p => p.Indices.Length >= MeshBlocks.Smallest * 3), part =>
        {
            if (part.Material < 0 || part.Material >= data.Materials.Count || data.Materials[part.Material].AlphaMode != MaterialAlphaMode.Blend)
                splits[part] = MeshBlocks.Split(part);
        });
        foreach (var mesh in data.Meshes)
        {
            var parts = new List<RenderPart>();
            foreach (var part in mesh.Parts)
            {
                if (part.Indices.Length == 0) continue;
                var material = part.Material >= 0 && part.Material < data.Materials.Count ? _materials[part.Material] : fallback;
                var gpu = new RenderPart(device, part, material, $"{name} › {mesh.Name}", splits.GetValueOrDefault(part));
                gpu.MakeLods();
                parts.Add(gpu);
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

    public void Dispose()
    {
        foreach (var p in _parts) p.Dispose();
        foreach (var m in _materials) m.Dispose();
        foreach (var t in _textures)
            if (_shared is not null) _shared.Release(t);
            else t.Dispose();
        _parts.Clear();
        _materials.Clear();
        _textures.Clear();
    }
}
