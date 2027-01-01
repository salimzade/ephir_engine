using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>Something solid that may throw a shadow.</summary>
readonly record struct ShadowCaster(RenderPart Part, RenderMaterial Material, MeshInstance Instance);

/// <summary>Draws the shadow maps of a frame (see <see cref="ShadowPlan"/>) before the scene itself.</summary>
sealed class ShadowMaps : IDisposable
{
    readonly GraphicsDevice _device;
    /// <summary>Bound while there are no maps, and while the maps themselves are drawn.</summary>
    readonly DepthTextureArray _none;
    DepthTextureArray? _sun, _local;
    readonly List<(UniformBuffer<MeshGlobals> Globals, BindGroupCache Groups)> _views = [];
    readonly List<(RenderPipeline Pipeline, int First, int Count, int Caster)> _draws = [];
    readonly List<(int View, int FirstDraw, int Draws)> _passes = [];
    Bounds[] _bounds = [];
    MeshInstance[] _instances = [];
    GpuBuffer? _instanceBuffer;

    public ShadowMaps(GraphicsDevice device)
    {
        _device = device;
        _none = new DepthTextureArray(device, 1, 1);
    }

    public ShadowPlan Plan { get; } = new();

    /// <summary>Goes up when the textures are replaced: bind groups with them must be made again.</summary>
    public int Version { get; private set; }

    /// <summary><c>@group(0)</c> of the mesh shaders.</summary>
    public BindGroup Bind(RenderPipeline pipeline, UniformBuffer<MeshGlobals> globals) => Bind(pipeline, globals, _sun ?? _none, _local ?? _none);

    BindGroup Bind(RenderPipeline pipeline, UniformBuffer<MeshGlobals> globals, DepthTextureArray sun, DepthTextureArray local) =>
        BindGroup.Create(_device, pipeline, 0, BindingEntry.Uniform(0, globals), BindingEntry.DepthArray(1, sun),
            BindingEntry.DepthArray(2, local), BindingEntry.ComparisonSampler(3, _none));

    /// <param name="objects">Everything solid, sorted so that equal parts and materials are next to each other.</param>
    /// <param name="casts">Which of them throw shadows.</param>
    public void Render(RenderContext ctx, ReadOnlySpan<ShadowCaster> objects, ReadOnlySpan<bool> casts)
    {
        if (!ctx.Lights.AnyShadows)
        {
            Plan.Build(ctx.Lights, ctx.Camera, ctx.AspectRatio, []);
            return;
        }
        if (_bounds.Length < objects.Length) _bounds = new Bounds[Math.Max(objects.Length, _bounds.Length * 2)];
        for (int i = 0; i < objects.Length; i++) _bounds[i] = WorldBounds(objects[i].Part, objects[i].Instance.World);
        Plan.Build(ctx.Lights, ctx.Camera, ctx.AspectRatio, _bounds.AsSpan(0, objects.Length));
        if (Plan.Cascades + Plan.Local == 0) return;
        Grow(ref _sun, ShadowPlan.SunSize, Plan.Cascades, ShadowPlan.MaxCascades);
        Grow(ref _local, ShadowPlan.LocalSize, Plan.Local, ShadowPlan.MaxLocal);

        // Each view draws what it sees: the instances of all views go into one buffer, one after the other.
        _draws.Clear();
        _passes.Clear();
        int count = 0;
        for (int v = 0; v < ShadowPlan.MaxViews; v++)
        {
            if (v < ShadowPlan.MaxCascades ? v >= Plan.Cascades : v - ShadowPlan.MaxCascades >= Plan.Local) continue;
            var frustum = new Frustum(Plan.Views[v].ViewProjection);
            int firstDraw = _draws.Count;
            for (int i = 0; i < objects.Length; i++)
            {
                if (!casts[i] || !frustum.Intersects(_bounds[i]) || objects[i].Material.DepthPipeline is not { } pipeline) continue;
                if (count == _instances.Length) Array.Resize(ref _instances, Math.Max(256, count * 2));
                _instances[count] = objects[i].Instance;
                if (_draws.Count > firstDraw && _draws[^1] is var last && last.Pipeline == pipeline &&
                    objects[last.Caster].Part == objects[i].Part && objects[last.Caster].Material == objects[i].Material)
                    _draws[^1] = last with { Count = last.Count + 1 };
                else _draws.Add((pipeline, count, 1, i));
                count++;
            }
            _passes.Add((v, firstDraw, _draws.Count - firstDraw));
        }
        ulong size = (ulong)(Math.Max(count, 1) * MeshInstance.Size);
        if (_instanceBuffer is null || _instanceBuffer.Size < size)
        {
            _instanceBuffer?.Dispose();
            _instanceBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(size * 2, 64 * MeshInstance.Size), "shadow instances");
        }
        if (count > 0) _instanceBuffer.Write<MeshInstance>(_instances.AsSpan(0, count));

        var globals = MeshGlobals.For(ctx);
        globals.Counts.X = 0; // no light is worked out here
        for (int p = 0; p < _passes.Count; p++)
        {
            var (v, firstDraw, draws) = _passes[p];
            while (_views.Count <= p) _views.Add((new UniformBuffer<MeshGlobals>(_device), new BindGroupCache()));
            var (uniform, groups) = _views[p];
            globals.ViewProjection = Plan.Views[v].ViewProjection;
            uniform.Write(globals);
            bool isSun = v < ShadowPlan.MaxCascades;
            using var pass = ctx.Frame.BeginDepthPass(isSun ? _sun! : _local!, isSun ? v : v - ShadowPlan.MaxCascades);
            if (draws == 0) continue;
            pass.SetVertexBuffer(1, _instanceBuffer);
            RenderPipeline? current = null;
            foreach (var (pipeline, first, n, caster) in CollectionsMarshal.AsSpan(_draws).Slice(firstDraw, draws))
            {
                if (pipeline != current)
                {
                    current = pipeline;
                    pass.SetPipeline(pipeline);
                    pass.SetBindGroup(0, groups.For(pipeline, x => Bind(x, uniform, _none, _none)));
                }
                objects[caster].Material.Bind(pass, pipeline);
                var part = objects[caster].Part;
                pass.SetVertexBuffer(0, part.Vertices);
                pass.SetIndexBuffer(part.Indices, IndexFormat.Uint32);
                pass.DrawIndexed(part.IndexCount, (uint)n, 0, 0, (uint)first);
            }
        }
    }

    /// <summary>Makes room for more layers. It starts small: a full set for lamps takes 100 MB.</summary>
    void Grow(ref DepthTextureArray? array, int size, int layers, int max)
    {
        if (layers == 0 || array is not null && array.Layers >= layers) return;
        array?.Dispose();
        int room = 1;
        while (room < layers) room *= 2;
        array = new DepthTextureArray(_device, size, Math.Min(room, max));
        Version++;
    }

    static Bounds WorldBounds(RenderPart part, in Matrix4x4 world)
    {
        var half = part.HalfSize;
        var size = Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * half.X + Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * half.Y +
            Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * half.Z;
        var center = Vector3.Transform(part.Center, world);
        return new Bounds(center - size, center + size);
    }

    public void Dispose()
    {
        foreach (var (globals, groups) in _views)
        {
            groups.Dispose();
            globals.Dispose();
        }
        _views.Clear();
        _instanceBuffer?.Dispose();
        _sun?.Dispose();
        _local?.Dispose();
        _none.Dispose();
    }
}
