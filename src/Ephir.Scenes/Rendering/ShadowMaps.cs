using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>Something solid that may throw a shadow.</summary>
readonly record struct ShadowCaster(RenderPart Part, RenderMaterial Material, MeshInstance Instance, Bounds Bounds);

/// <summary>Draws the shadow maps of a frame (see <see cref="ShadowPlan"/>) before the scene itself.</summary>
sealed class ShadowMaps : IDisposable
{
    readonly GraphicsDevice _device;
    readonly JointBuffer _joints;
    readonly ReflectionMaps _reflections;
    readonly BakedMaps _baked;
    int _jointsVersion;
    /// <summary>Bound while there are no maps, and while the maps themselves are drawn.</summary>
    readonly DepthTextureArray _none;
    DepthTextureArray? _sun, _local;
    /// <summary>The same maps with only the things that stand still, made when something moves in front of many of them.</summary>
    DepthTextureArray? _sunStill, _localStill;
    readonly DepthCopy _copy;
    readonly ShadowCache _cache = new();
    (ulong Signature, bool Still)[] _states = [];
    readonly List<(uint First, uint Count)> _pieces = [];
    readonly List<(UniformBuffer<MeshGlobals> Globals, BindGroupCache Groups)> _views = [];
    readonly List<(RenderPipeline Pipeline, int First, int Count, int Caster)> _draws = [];
    readonly List<(int View, PassKind Kind, int FirstDraw, int Draws)> _passes = [];
    Bounds[] _bounds = [];
    MeshInstance[] _instances = [];
    GpuBuffer? _instanceBuffer;

    /// <summary>What a pass draws, and where.</summary>
    enum PassKind { All, Still, Moving }

    public ShadowMaps(GraphicsDevice device, JointBuffer joints, ReflectionMaps reflections, BakedMaps baked)
    {
        _baked = baked;
        _reflections = reflections;
        _device = device;
        _joints = joints;
        _copy = new DepthCopy(device);
        _none = new DepthTextureArray(device, 1, 1);
    }

    public ShadowPlan Plan { get; } = new();

    /// <summary>How many passes the last frame needed.</summary>
    internal int Passes => _passes.Count;

    /// <summary>Goes up when the textures or the joint buffer are replaced: bind groups with them must be made again.</summary>
    public int Version => _texturesVersion + _joints.Version + _reflections.Version + _baked.Version;

    int _texturesVersion;

    /// <summary><c>@group(0)</c> of the mesh shaders.</summary>
    public BindGroup Bind(RenderPipeline pipeline, UniformBuffer<MeshGlobals> globals) => Bind(pipeline, globals, _sun ?? _none, _local ?? _none);

    BindGroup Bind(RenderPipeline pipeline, UniformBuffer<MeshGlobals> globals, DepthTextureArray sun, DepthTextureArray local) =>
        BindGroup.Create(_device, pipeline, 0, BindingEntry.Uniform(0, globals), BindingEntry.DepthArray(1, sun),
            BindingEntry.DepthArray(2, local), BindingEntry.ComparisonSampler(3, _none), BindingEntry.Buffer(4, _joints.Buffer),
            BindingEntry.CubeArray(5, _reflections.Maps), BindingEntry.Sampler(6, _reflections.Maps),
            BindingEntry.Buffer(7, _baked.Around), BindingEntry.TextureArray(8, _baked.Maps));

    /// <param name="objects">Everything solid, sorted so that equal parts and materials are next to each other.</param>
    /// <param name="casts">Which of them throw shadows.</param>
    public void Render(RenderContext ctx, ReadOnlySpan<ShadowCaster> objects, ReadOnlySpan<bool> casts)
    {
        _passes.Clear();
        if (!ctx.Lights.AnyShadows)
        {
            Plan.Build(ctx.Lights, ctx.Camera, ctx.AspectRatio, []);
            return;
        }
        if (_bounds.Length < objects.Length) _bounds = new Bounds[Math.Max(objects.Length, _bounds.Length * 2)];
        for (int i = 0; i < objects.Length; i++) _bounds[i] = objects[i].Bounds;
        Plan.Build(ctx.Lights, ctx.Camera, ctx.AspectRatio, _bounds.AsSpan(0, objects.Length));
        if (Plan.Cascades + Plan.Local == 0) return;
        Grow(ref _sun, ref _sunStill, ShadowPlan.SunSize, Plan.Cascades, 0, ShadowPlan.MaxCascades);
        Grow(ref _local, ref _localStill, ShadowPlan.LocalSize, Plan.Local, ShadowPlan.MaxCascades, ShadowPlan.MaxLocal);

        if (_states.Length < objects.Length) _states = new (ulong, bool)[_bounds.Length];
        _cache.Begin();
        for (int i = 0; i < objects.Length; i++)
        {
            if (!casts[i] || objects[i].Material.DepthPipeline is not { } pipeline) continue;
            ulong signature = objects[i].Material.ShadowSignature(objects[i].Part, objects[i].Instance, pipeline);
            _states[i] = (signature, _cache.IsStill(signature));
        }

        // Each view draws what it sees: the instances of all views go into one buffer, one after the other.
        _draws.Clear();
        int count = 0;
        for (int v = 0; v < ShadowPlan.MaxViews; v++)
        {
            if (!Plan.Uses(v)) continue;
            var frustum = new Frustum(Plan.Views[v].ViewProjection);
            var content = new ShadowContent();
            for (int i = 0; i < objects.Length; i++)
            {
                if (!casts[i] || !frustum.Intersects(_bounds[i]) || objects[i].Material.DepthPipeline is null) continue;
                var (signature, still) = _states[i];
                if (still)
                {
                    content.Still += signature;
                    content.StillCount++;
                    content.StillTriangles += objects[i].Part.IndexCount / 3;
                }
                else
                {
                    content.Moving += signature;
                    content.MovingCount++;
                    content.Restless |= signature == 0;
                }
            }
            bool isSun = v < ShadowPlan.MaxCascades;
            int size = isSun ? ShadowPlan.SunSize : ShadowPlan.LocalSize;
            var work = _cache.Update(v, Plan.Views[v].ViewProjection, content, _copy.Works ? size * size / 16 : long.MaxValue);
            if (work == ShadowWork.Keep) continue;
            if (work == ShadowWork.StillAndMoving)
            {
                if (isSun) _sunStill ??= new DepthTextureArray(_device, size, _sun!.Layers);
                else _localStill ??= new DepthTextureArray(_device, size, _local!.Layers);
                Add(v, PassKind.Still, frustum, objects, casts);
            }
            Add(v, work == ShadowWork.All ? PassKind.All : PassKind.Moving, frustum, objects, casts);
        }
        if (_passes.Count == 0) return;
        void Add(int v, PassKind kind, in Frustum frustum, ReadOnlySpan<ShadowCaster> objects, ReadOnlySpan<bool> casts)
        {
            int firstDraw = _draws.Count;
            for (int i = 0; i < objects.Length; i++)
            {
                if (!casts[i] || !frustum.Intersects(_bounds[i]) || objects[i].Material.DepthPipeline is not { } pipeline) continue;
                if (kind != PassKind.All && _states[i].Still != (kind == PassKind.Still)) continue;
                if (count == _instances.Length) Array.Resize(ref _instances, Math.Max(256, count * 2));
                _instances[count] = objects[i].Instance;
                if (_draws.Count > firstDraw && _draws[^1] is var last && last.Pipeline == pipeline &&
                    objects[last.Caster].Part == objects[i].Part && objects[last.Caster].Material == objects[i].Material)
                    _draws[^1] = last with { Count = last.Count + 1 };
                else _draws.Add((pipeline, count, 1, i));
                count++;
            }
            _passes.Add((v, kind, firstDraw, _draws.Count - firstDraw));
        }
        ulong bytes = (ulong)(Math.Max(count, 1) * MeshInstance.Size);
        if (_instanceBuffer is null || _instanceBuffer.Size < bytes)
        {
            _instanceBuffer?.Dispose();
            _instanceBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(bytes * 2, 64 * MeshInstance.Size), "shadow instances");
        }
        if (count > 0) _instanceBuffer.Write<MeshInstance>(_instances.AsSpan(0, count));

        if (_jointsVersion != Version)
        {
            _jointsVersion = Version;
            foreach (var view in _views) view.Groups.Clear();
        }
        var globals = MeshGlobals.For(ctx);
        globals.Counts.X = 0; // no light is worked out here
        for (int p = 0; p < _passes.Count; p++)
        {
            var (v, kind, firstDraw, draws) = _passes[p];
            while (_views.Count <= p) _views.Add((new UniformBuffer<MeshGlobals>(_device), new BindGroupCache()));
            var (uniform, groups) = _views[p];
            globals.ViewProjection = Plan.Views[v].ViewProjection;
            uniform.Write(globals);
            bool isSun = v < ShadowPlan.MaxCascades;
            int layer = isSun ? v : v - ShadowPlan.MaxCascades;
            var (map, still) = isSun ? (_sun!, _sunStill) : (_local!, _localStill);
            var frustum = new Frustum(globals.ViewProjection);
            using var pass = ctx.Frame.BeginDepthPass(kind == PassKind.Still ? still! : map, layer);
            if (kind == PassKind.Moving) _copy.Draw(pass, still!, layer);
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
                part.Bind(pass);
                part.Draw(pass, objects[caster].Material, _instances.AsSpan(first, n), (uint)first, frustum, _pieces);
            }
        }
    }

    /// <summary>Makes room for more layers. It starts small: a full set for lamps takes 100 MB.</summary>
    void Grow(ref DepthTextureArray? array, ref DepthTextureArray? still, int size, int layers, int firstView, int max)
    {
        if (layers == 0 || array is not null && array.Layers >= layers) return;
        array?.Dispose();
        if (still is not null)
        {
            _copy.Forget(still);
            still.Dispose();
        }
        still = null;
        _cache.Forget(firstView, max);
        int room = 1;
        while (room < layers) room *= 2;
        array = new DepthTextureArray(_device, size, Math.Min(room, max));
        _texturesVersion++;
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
        _copy.Dispose();
        _sunStill?.Dispose();
        _localStill?.Dispose();
        _none.Dispose();
    }
}
