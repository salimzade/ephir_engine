using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct MeshInstance
{
    public Matrix4x4 World;
    /// <summary>Rows of the normal matrix (inverse transpose of the world matrix); N0.W is −1 when the transform mirrors, N1.W is where
    /// the joints start (see <see cref="JointBuffer.Add"/>), N2.W its baked light: a place in <see cref="BakedMaps.Around"/>, a
    /// <see cref="RenderPart.LightKind"/>, or 0 for none.</summary>
    public Vector4 N0, N1, N2;
    public Vector4 Tint;

    public const int Size = 128;

    public static VertexLayout Layout { get; } = new(Size,
    [
        new(4, VertexFormat.Float32x4, 0),
        new(5, VertexFormat.Float32x4, 16),
        new(6, VertexFormat.Float32x4, 32),
        new(7, VertexFormat.Float32x4, 48),
        new(8, VertexFormat.Float32x4, 64),
        new(9, VertexFormat.Float32x4, 80),
        new(10, VertexFormat.Float32x4, 96),
        new(11, VertexFormat.Float32x4, 112),
    ], VertexStepMode.Instance);
}

/// <summary>How the bones of a skinned mesh stand in this frame.</summary>
/// <param name="FirstJoint">From <see cref="JointBuffer.Add"/>; 0 for a mesh without bones.</param>
/// <param name="Mirrored">The bones turn the mesh inside out.</param>
/// <param name="Bounds">In the world.</param>
readonly record struct SkinnedPose(int FirstJoint, bool Mirrored, Bounds Bounds);

[StructLayout(LayoutKind.Sequential)]
struct MeshGlobals
{
    public Matrix4x4 ViewProjection;
    /// <summary>w: brightness of its reflection, 0 = none.</summary>
    public Vector4 Sky;
    /// <summary>w: brightness of baked light.</summary>
    public Vector4 Ground;
    /// <summary>xyz: camera position, w: time.</summary>
    public Vector4 Camera;
    /// <summary>x: how many of the lights are used, y: 1 = the camera is orthographic, z: how many of the probes.</summary>
    public Vector4 Counts;
    /// <summary>xyz: the way to an orthographic camera.</summary>
    public Vector4 View;
    /// <summary>See <see cref="Render2D.FogSettings"/>.</summary>
    public Vector4 FogColor, Fog;
    public GpuLights Lights;
    public GpuShadowViews Shadows;
    public GpuProbes Probes;

    /// <summary>What the context's camera, lights and surroundings give.</summary>
    public static MeshGlobals For(RenderContext ctx) => new()
    {
        ViewProjection = ctx.Camera.ViewProjection(ctx.AspectRatio),
        Sky = new Vector4(ctx.Environment.AmbientSky, ctx.Reflections.Sky),
        Ground = new Vector4(ctx.Environment.AmbientGround, ctx.Baked.Intensity),
        Camera = new Vector4(ctx.Camera.Position, ctx.Time),
        Counts = new Vector4(ctx.Lights.Count, ctx.Camera.Projection == CameraProjection.Orthographic ? 1 : 0, ctx.Reflections.Count, 0),
        View = new Vector4(-ctx.Camera.Forward, 0),
        FogColor = ctx.Environment.Fog.Color,
        Fog = ctx.Environment.Fog.Params,
        Lights = ctx.Lights.Lights,
        Shadows = ctx.Shadows.Plan.Views,
        Probes = ctx.Reflections.Probes,
    };
}

/// <summary>
/// Meshes (<see cref="Components.MeshRenderer"/>): copies of the same part with the same material are drawn
/// in one instanced call. Lit by the scene's <see cref="Components.Light"/>s and the soft light of its <see cref="Components.SceneEnvironment"/>.
/// </summary>
public abstract class MeshFeatureBase : RenderFeature
{
    struct Item
    {
        public RenderPart Part;
        public RenderMaterial Material;
        public RenderPipeline Pipeline;
        public bool Mirrored, Skinned;
        public MeshInstance Instance;
        public float Distance;
        public bool CastShadows;
        public Bounds Bounds;
    }

    readonly List<Item> _items = [];
    MeshInstance[] _instances = [];
    int[] _inSight = [];
    readonly List<(uint First, uint Count)> _pieces = [];
    GraphicsDevice _device = null!;
    readonly BindGroupCache _globalGroups = new();
    UniformBuffer<MeshGlobals> _globals = null!;
    GpuBuffer? _instanceBuffer;
    Vector3 _cameraPosition;
    TextureFormat _format;
    bool _sorted;
    int _shadowVersion;

    protected abstract bool Transparent { get; }

    protected internal override void Initialize(GraphicsDevice device)
    {
        _device = device;
        _globals = new UniformBuffer<MeshGlobals>(device);
    }

    protected internal override void Begin(RenderContext ctx)
    {
        _items.Clear();
        _sorted = false;
        _cameraPosition = ctx.Camera.Position;
        _format = ctx.Frame.ColorFormat;
    }

    /// <summary>Adds one copy of a part. <see cref="RenderContext.DrawMesh"/> picks the right feature for each part.</summary>
    /// <param name="material">Drawn with this instead of the part's own material.</param>
    public void Add(RenderPart part, in Matrix4x4 world, Color tint, RenderMaterial? material = null, bool castShadows = true) =>
        Add(part, world, tint, material, castShadows, default);

    internal void Add(RenderPart part, in Matrix4x4 world, Color tint, RenderMaterial? material, bool castShadows, in SkinnedPose pose, int light = 0)
    {
        material ??= part.Material;
        bool skinned = pose.FirstJoint > 0 && part.Joints is not null;
        var bounds = skinned ? pose.Bounds : part.WorldBounds(world);
        float det = world.GetDeterminant();
        if (skinned && pose.Mirrored) det = -det;
        Matrix4x4.Invert(world, out var inverse);
        var normal = Matrix4x4.Transpose(inverse);
        float mirror = det < 0 ? -1 : 1;
        _items.Add(new Item
        {
            Part = part,
            Material = material,
            Mirrored = det < 0,
            Skinned = skinned,
            Pipeline = material.Pipeline(mirrored: det < 0, _format),
            Instance = new MeshInstance
            {
                World = world,
                N0 = new Vector4(normal.M11, normal.M12, normal.M13, mirror),
                N1 = new Vector4(normal.M21, normal.M22, normal.M23, skinned ? pose.FirstJoint : 0),
                N2 = new Vector4(normal.M31, normal.M32, normal.M33, part.LightKind != 0 ? part.LightKind : light),
                Tint = new Vector4(tint.R, tint.G, tint.B, tint.A),
            },
            CastShadows = castShadows,
            Bounds = bounds,
            Distance = Transparent ? Vector3.DistanceSquared((bounds.Min + bounds.Max) * 0.5f, _cameraPosition) : 0,
        });
    }

    ShadowCaster[] _casters = [];
    bool[] _casts = [];

    /// <summary>Draws the frame's shadow maps with everything that was added.</summary>
    internal void DrawShadows(RenderContext ctx)
    {
        Sort();
        int count = _items.Count;
        if (ctx.Lights.AnyShadows)
        {
            if (_casters.Length < count) (_casters, _casts) = (new ShadowCaster[count * 2], new bool[count * 2]);
            for (int i = 0; i < count; i++)
            {
                var item = _items[i];
                (_casters[i], _casts[i]) = (new ShadowCaster(item.Part, item.Material, item.Instance, item.Bounds), item.CastShadows && !(ctx.IsReflection && item.Skinned));
            }
        }
        else count = 0;
        ctx.Shadows.Render(ctx, _casters.AsSpan(0, count), _casts.AsSpan(0, count));
        if (_casters.Length > count) Array.Clear(_casters, count, _casters.Length - count); // don't keep what is gone alive
    }

    void Sort()
    {
        if (_sorted) return;
        _sorted = true;
        if (Transparent) _items.Sort((a, b) => b.Distance.CompareTo(a.Distance)); // far to near
        else
            _items.Sort((a, b) => a.Pipeline != b.Pipeline ? a.Pipeline.Id.CompareTo(b.Pipeline.Id)
                : a.Material != b.Material ? a.Material.Id.CompareTo(b.Material.Id)
                : a.Part.Id.CompareTo(b.Part.Id));
    }

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (_items.Count == 0) return;
        Sort();

        var frustum = new Frustum(ctx.Camera.ViewProjection(ctx.AspectRatio));
        if (_instances.Length < _items.Count)
        {
            int room = Math.Max(_items.Count, _instances.Length * 2);
            (_instances, _inSight) = (new MeshInstance[room], new int[room]);
        }
        int count = 0;
        var items = CollectionsMarshal.AsSpan(_items);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            if (ctx.IsReflection && item.Skinned) continue; // it won't stay where it is
            if (!item.Material.MovesVertices && !frustum.Intersects(item.Bounds)) continue;
            _instances[count] = item.Instance;
            _inSight[count++] = i;
        }
        if (count == 0) return;
        ulong size = (ulong)(count * MeshInstance.Size);
        if (_instanceBuffer is null || _instanceBuffer.Size < size)
        {
            _instanceBuffer?.Dispose();
            _instanceBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(size * 2, 64 * MeshInstance.Size), "mesh instances");
        }
        _instanceBuffer.Write<MeshInstance>(_instances.AsSpan(0, count));

        if (_shadowVersion != ctx.Shadows.Version)
        {
            _shadowVersion = ctx.Shadows.Version;
            _globalGroups.Clear();
        }
        _globals.Write(MeshGlobals.For(ctx));

        RenderPipeline? current = null;
        pass.SetVertexBuffer(1, _instanceBuffer);
        for (int start = 0; start < count;)
        {
            ref readonly var first = ref items[_inSight[start]];
            int end = start + 1;
            for (; end < count; end++)
            {
                ref readonly var next = ref items[_inSight[end]];
                if (next.Part != first.Part || next.Material != first.Material || next.Pipeline != first.Pipeline) break;
            }
            // Reflections are drawn in another format than the frame.
            var pipeline = pass.ColorFormat == _format ? first.Pipeline : first.Material.Pipeline(first.Mirrored, pass.ColorFormat);
            if (pipeline != current)
            {
                current = pipeline;
                pass.SetPipeline(current);
                pass.SetBindGroup(0, _globalGroups.For(current, p => ctx.Shadows.Bind(p, _globals)));
            }
            first.Material.Bind(pass, current);
            first.Part.Bind(pass);
            first.Part.Draw(pass, first.Material, _instances.AsSpan(start, end - start), (uint)start, frustum, _pieces);
            start = end;
        }
    }

    public override void Dispose()
    {
        _instanceBuffer?.Dispose();
        _globalGroups.Dispose();
        _globals?.Dispose();
    }
}

/// <summary>Solid and cut-out meshes, drawn first so that everything else is hidden behind them.</summary>
public sealed class MeshFeature : MeshFeatureBase
{
    public override int Order => 10;
    protected override bool Transparent => false;
}

/// <summary>Blended meshes (glass, water), drawn far to near after solid things, without writing depth.</summary>
public sealed class TransparentMeshFeature : MeshFeatureBase
{
    public override int Order => 195;
    protected override bool Transparent => true;
}
