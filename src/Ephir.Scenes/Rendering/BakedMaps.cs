using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Scenes.Baking;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>The light of the scene's <see cref="BakedLight"/> on the GPU: lightmaps, and what the probes say about the things in a frame.</summary>
sealed class BakedMaps(GraphicsDevice device) : IDisposable
{
    /// <summary><see cref="RenderPart.Light"/> holds places in the lightmaps.</summary>
    public const int InMaps = -1;
    /// <summary><see cref="RenderPart.Light"/> holds the light itself.</summary>
    public const int InVertices = -2;

    readonly LightTextureArray _none = new(device, 1, [0u]);
    LightTextureArray? _pages;
    GpuBuffer _buffer = Make(device, 3 * 16);
    readonly List<Vector4> _around = [];

    BakedLightData? _data;
    string _path = "";
    DateTime _stamp;
    double _looked;
    readonly Dictionary<Guid, BakedObject> _objects = [];
    readonly Dictionary<Guid, (RenderMesh Mesh, RenderPart?[] Parts)> _parts = [];

    /// <summary>There is baked light, and the lamps that are baked into it shine no more themselves.</summary>
    public bool IsActive { get; private set; }
    public float Intensity { get; private set; }

    public LightTextureArray Maps => _pages ?? _none;
    /// <summary>Three vectors for each thing that takes its light from the probes.</summary>
    public GpuBuffer Around => _buffer;
    /// <summary>Goes up when a texture or buffer is replaced: bind groups with them must be made again.</summary>
    public int Version { get; private set; }
    /// <summary>Goes up when other light was read.</summary>
    public int Changes { get; private set; }

    /// <param name="time">In seconds, for looking now and then whether the file has changed.</param>
    public void Begin(Scene scene, double time)
    {
        _around.Clear();
        BakedLight? found = null;
        foreach (var b in scene.ComponentsOf<BakedLight>())
            if (b.IsActive && !b.IsRemoved && b.Data.Length > 0) { found = b; break; }
        var path = found?.Data ?? "";
        if (path != _path || path.Length > 0 && !Assets.IsPacked && Math.Abs(time - _looked) > 0.75)
        {
            _looked = time;
            var stamp = path.Length == 0 || Assets.IsPacked ? default : Assets.Stamp(path);
            if (path != _path || stamp != _stamp)
            {
                (_path, _stamp) = (path, stamp);
                Load();
            }
        }
        IsActive = _data is not null;
        Intensity = MathF.Max(found?.Intensity ?? 0, 0);
    }

    void Load()
    {
        Forget();
        if (_path.Length == 0) return;
        try
        {
            _data = BakedLightData.Read(Assets.ReadBytes(_path));
            if (_data.PageSize > device.MaxTextureSize) throw new InvalidDataException($"its lightmaps are bigger than this GPU takes ({device.MaxTextureSize} pixels)");
            if (_data.Pages.Length > 0) _pages = new LightTextureArray(device, _data.PageSize, _data.Pages);
            foreach (var o in _data.Objects) _objects[o.Entity] = o;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warn($"{_path}: the baked light could not be read: {e.Message}");
            _data = null;
        }
    }

    void Forget()
    {
        foreach (var (_, parts) in _parts.Values)
            foreach (var p in parts) p?.Dispose();
        _parts.Clear();
        _objects.Clear();
        _pages?.Dispose();
        (_pages, _data) = (null, null);
        Version++;
        Changes++;
    }

    /// <summary>
    /// The parts of a mesh with the light that was baked onto them, in the place of its own ones; null for those without.
    /// Null for a renderer that wasn't there, or stood elsewhere.
    /// </summary>
    public RenderPart?[]? PartsOf(Guid entity, RenderMesh mesh, in Matrix4x4 world)
    {
        if (!IsActive || !_objects.TryGetValue(entity, out var o) || !StandsAt(o.World, world)) return null;
        if (_parts.TryGetValue(entity, out var made))
        {
            if (made.Mesh == mesh) return made.Parts;
            foreach (var p in made.Parts) p?.Dispose();
        }
        var parts = new RenderPart?[mesh.Parts.Count];
        var all = mesh.Source.Parts;
        if (o.Parts.Length == all.Count)
        {
            int next = 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Indices.Length == 0) continue;
                if (o.Parts[i] is { } baked) parts[next] = MakePart(mesh.Parts[next], all[i], baked);
                next++;
            }
        }
        _parts[entity] = (mesh, parts);
        return parts;
    }

    static bool StandsAt(in Matrix4x4 a, in Matrix4x4 b)
    {
        var d = a - b;
        float most = 0;
        for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++) most = MathF.Max(most, MathF.Abs(d[r, c]));
        return most < 0.001f;
    }

    RenderPart? MakePart(RenderPart own, MeshPart part, BakedPart baked)
    {
        if (baked.Sources is null)
            return baked.Values.Length != part.Vertices.Length ? null
                : new RenderPart(own, GpuBuffer.Create<uint>(device, BufferKind.Vertex, baked.Values, "baked light"), InVertices);
        if (baked.Values.Length != baked.Sources.Length || baked.Indices!.Length != part.Indices.Length) return null;
        var vertices = new MeshVertex[baked.Sources.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            if ((uint)baked.Sources[i] >= (uint)part.Vertices.Length) return null; // the model was exported again
            vertices[i] = part.Vertices[baked.Sources[i]];
        }
        foreach (uint i in baked.Indices)
            if (i >= vertices.Length) return null;
        var pieces = new MeshPart { Vertices = vertices, Indices = baked.Indices, Material = part.Material, Min = part.Min, Max = part.Max };
        return new RenderPart(device, pieces, own.Material, "baked mesh",
            baked.Indices.Length >= MeshBlocks.Smallest * 3 && !own.Material.Transparent ? MeshBlocks.Split(pieces) : null)
        {
            Light = GpuBuffer.Create<uint>(device, BufferKind.Vertex, baked.Values, "lightmap places"), LightKind = InMaps,
        };
    }

    /// <summary>Takes down the light around a point, for a thing in this frame.</summary>
    /// <returns>Its place in <see cref="Around"/>, counted from 1; 0 without baked light.</returns>
    public int Add(Vector3 point)
    {
        if (!IsActive || _data!.Probes is not { } probes) return 0;
        var (r, g, b) = probes.At(point);
        _around.Add(r);
        _around.Add(g);
        _around.Add(b);
        return _around.Count / 3;
    }

    public void Upload()
    {
        if (_around.Count == 0) return;
        if (_buffer.Size < (ulong)_around.Count * 16)
        {
            _buffer.Dispose();
            _buffer = Make(device, _around.Count * 2);
            Version++;
        }
        _buffer.Write<Vector4>(CollectionsMarshal.AsSpan(_around));
    }

    static GpuBuffer Make(GraphicsDevice device, int vectors) => new(device, BufferKind.Storage, (ulong)vectors * 16, "light around");

    public void Dispose()
    {
        Forget();
        _none.Dispose();
        _buffer.Dispose();
    }
}
