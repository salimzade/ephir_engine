using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// Merges the meshes of renderers marked Static that look the same (same material, tint and shadows) into a few big
/// meshes in world space, so a room of many small props is a handful of draw calls instead of hundreds. Big merged meshes
/// are cut into blocks (<see cref="MeshBlocks"/>), so what is out of view is still left out.
/// </summary>
/// <remarks>
/// Renderers offer their mesh every frame. While the offers change (something static is being moved in the editor), they
/// are drawn one by one; once they have stayed the same for a moment, the merged meshes are made again.
/// Meshes with blending, shaders of their own, bones or baked light aren't merged; neither are big ones, which are few
/// draw calls anyway, nor meshes seen only once (instancing already draws copies of one mesh together).
/// </remarks>
public sealed class StaticBatches : IDisposable
{
    readonly record struct Offer(Guid Entity, RenderMesh Mesh, Matrix4x4 World, Color Tint, Material? Material, Material?[]? Slots, bool Shadows, float LodBias);

    /// <summary>Frames the offers must stay the same before merging.</summary>
    internal const int SettleFrames = 20;
    /// <summary>Parts with more vertices stay as they are.</summary>
    internal const int BigPart = 20_000;
    /// <summary>Vertices in one merged mesh at most.</summary>
    const int MaxVertices = 250_000;

    readonly GraphicsDevice _device;
    readonly MaterialCache _materials;
    readonly List<Offer> _offers = [];
    readonly List<RenderMesh> _batches = [];
    /// <summary>Parts drawn one by one even when merged: transparent, custom shaders, big.</summary>
    readonly List<(RenderPart Part, Matrix4x4 World, Color Tint, RenderMaterial Look, bool Shadows, float LodBias)> _loose = [];
    ulong _built, _last;
    int _settled;

    internal StaticBatches(GraphicsDevice device, MaterialCache materials)
    {
        _device = device;
        _materials = materials;
    }

    /// <summary>Off: every static renderer draws itself, as before.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Merged meshes drawn now, and the renderers in them.</summary>
    public int BatchCount => _batches.Count;
    public int MergedRenderers { get; private set; }

    internal void Begin() => _offers.Clear();

    /// <summary>A static renderer hands its mesh over. True: it will be drawn (merged or not) by <see cref="Finish"/>.</summary>
    internal bool Take(Guid entity, RenderMesh mesh, in Matrix4x4 world, Color tint, Material? material, Material?[]? slots, bool shadows, float lodBias = 1f)
    {
        if (!Enabled) return false;
        _offers.Add(new Offer(entity, mesh, world, tint, material, slots is null ? null : (Material?[])slots.Clone(), shadows, lodBias));
        return true;
    }

    /// <summary>After all renderers: draws the merged meshes, or the offers one by one while they settle.</summary>
    internal void Finish(RenderContext ctx)
    {
        if (_offers.Count == 0)
        {
            if (_batches.Count > 0) Clear();
            _built = 0;
            return;
        }
        ulong signature = Signature();
        if (signature != _built)
        {
            _settled = signature == _last ? _settled + 1 : 0;
            _last = signature;
            if (_settled < SettleFrames)
            {
                foreach (var o in _offers) ctx.DrawMesh(o.Mesh, o.World, o.Tint, o.Material, o.Shadows, default, null, o.Slots, o.LodBias);
                return;
            }
            Build();
            _built = signature;
        }
        foreach (var batch in _batches)
        {
            var (tint, shadows) = _batchLooks[batch];
            ctx.DrawMesh(batch, Matrix4x4.Identity, tint, null, shadows);
        }
        foreach (var (part, world, tint, look, shadows, bias) in _loose) ctx.DrawPart(part, world, tint, look, shadows, bias);
    }

    readonly Dictionary<RenderMesh, (Color Tint, bool Shadows)> _batchLooks = [];

    /// <summary>A number for everything offered: where, what mesh, which materials.</summary>
    ulong Signature()
    {
        ulong h = 1469598103934665603UL;
        void Mix(long v) => h = (h ^ (ulong)v) * 1099511628211UL;
        foreach (var o in _offers)
        {
            Mix(o.Entity.GetHashCode());
            Mix(o.Mesh.GetHashCode());
            var w = o.World;
            Mix(BitConverter.DoubleToInt64Bits(w.M11 + w.M12 * 3.1 + w.M13 * 5.7 + w.M21 * 7.3 + w.M22 * 11.9 + w.M23 * 13.1));
            Mix(BitConverter.DoubleToInt64Bits(w.M31 * 17.3 + w.M32 * 19.7 + w.M33 * 23.1 + w.M41 * 29.3 + w.M42 * 31.7 + w.M43 * 37.1));
            Mix(o.Tint.GetHashCode());
            Mix(o.Shadows ? 1 : 2);
            foreach (var part in o.Mesh.Parts) Mix(Look(o, part).Id);
        }
        return h;
    }

    RenderMaterial Look(in Offer o, RenderPart part)
    {
        var chosen = o.Slots is { } slots && (uint)part.Slot < (uint)slots.Length ? slots[part.Slot] ?? o.Material : o.Material;
        return chosen is null ? part.Material : _materials.ForMesh(chosen, part.Material);
    }

    void Clear()
    {
        foreach (var b in _batches)
            foreach (var p in b.Parts) p.Dispose();
        _batches.Clear();
        _batchLooks.Clear();
        _loose.Clear();
        MergedRenderers = 0;
    }

    void Build()
    {
        Clear();
        // How often each mesh with each look shows up: one seen many times is better left to instancing.
        var uses = new Dictionary<(RenderPart, int), int>();
        foreach (var o in _offers)
            foreach (var part in o.Mesh.Parts)
            {
                var key = (part, Look(o, part).Id);
                uses[key] = uses.GetValueOrDefault(key) + 1;
            }

        var groups = new Dictionary<(Color Tint, bool Shadows, int Hash), List<(RenderMaterial Look, List<(MeshPart Part, Matrix4x4 World)> Parts)>>();
        var merged = new HashSet<Guid>();
        foreach (var o in _offers)
            foreach (var part in o.Mesh.Parts)
            {
                var look = Look(o, part);
                bool alone = part.Source.Vertices.Length > BigPart || !look.CanBatch || part.LightKind != 0
                             || uses[(part, look.Id)] > 1 && part.Source.Vertices.Length * uses[(part, look.Id)] > BigPart;
                if (alone)
                {
                    _loose.Add((part, o.World, o.Tint, look, o.Shadows, o.LodBias));
                    continue;
                }
                var key = (o.Tint, o.Shadows, look.LookHash);
                if (!groups.TryGetValue(key, out var looks)) groups[key] = looks = [];
                var same = looks.FindIndex(l => l.Look.SameLook(look));
                if (same < 0)
                {
                    looks.Add((look, []));
                    same = looks.Count - 1;
                }
                looks[same].Parts.Add((part.Source, o.World));
                merged.Add(o.Entity);
            }

        foreach (var ((tint, shadows, _), looks) in groups)
            foreach (var (look, parts) in looks)
                foreach (var chunk in Chunks(parts))
                {
                    var data = Merge(chunk);
                    var split = data.Indices.Length >= MeshBlocks.Smallest * 3 ? MeshBlocks.Split(data) : null;
                    var gpu = new RenderPart(_device, data, look, "static batch", split);
                    var mesh = new RenderMesh(new MeshData { Name = "static batch", Parts = [data] }, [gpu]);
                    _batches.Add(mesh);
                    _batchLooks[mesh] = (tint, shadows);
                }
        MergedRenderers = merged.Count;
    }

    static IEnumerable<List<(MeshPart Part, Matrix4x4 World)>> Chunks(List<(MeshPart Part, Matrix4x4 World)> parts)
    {
        var chunk = new List<(MeshPart, Matrix4x4)>();
        int vertices = 0;
        foreach (var p in parts)
        {
            if (vertices + p.Part.Vertices.Length > MaxVertices && chunk.Count > 0)
            {
                yield return chunk;
                chunk = [];
                vertices = 0;
            }
            chunk.Add(p);
            vertices += p.Part.Vertices.Length;
        }
        if (chunk.Count > 0) yield return chunk;
    }

    /// <summary>The parts as one, in world space.</summary>
    internal static MeshPart Merge(IReadOnlyList<(MeshPart Part, Matrix4x4 World)> parts)
    {
        var vertices = new MeshVertex[parts.Sum(p => p.Part.Vertices.Length)];
        var indices = new uint[parts.Sum(p => p.Part.Indices.Length)];
        int v = 0, i = 0;
        foreach (var (part, world) in parts)
        {
            Matrix4x4.Invert(world, out var inverse);
            var normals = Matrix4x4.Transpose(inverse);
            foreach (var src in part.Vertices)
            {
                var n = Vector3.TransformNormal(src.Normal, normals);
                var copy = src;
                copy.Position = Vector3.Transform(src.Position, world);
                copy.Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : src.Normal;
                vertices[v++] = copy;
            }
            int first = v - part.Vertices.Length;
            bool mirrored = world.GetDeterminant() < 0; // the faces turn around: keep them facing out
            for (int k = 0; k + 2 < part.Indices.Length; k += 3)
            {
                indices[i++] = (uint)(first + part.Indices[k]);
                indices[i++] = (uint)(first + part.Indices[mirrored ? k + 2 : k + 1]);
                indices[i++] = (uint)(first + part.Indices[mirrored ? k + 1 : k + 2]);
            }
        }
        return MeshPart.Create(vertices, indices[..i]);
    }

    public void Dispose() => Clear();
}
