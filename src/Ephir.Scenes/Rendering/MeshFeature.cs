using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct MeshInstance
{
    public Matrix4x4 World;
    /// <summary>Rows of the normal matrix (inverse transpose of the world matrix); N0.W is −1 when the transform mirrors.</summary>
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

[StructLayout(LayoutKind.Sequential)]
struct MeshGlobals
{
    public Matrix4x4 ViewProjection;
    public Vector4 LightDirection;
    public Vector4 LightColor;
    public Vector4 Sky;
    public Vector4 Ground;
}

/// <summary>
/// Meshes (<see cref="Components.MeshRenderer"/>): copies of the same part with the same material are drawn
/// in one instanced call. Lit by one fixed sun and a sky/ground ambient until scenes have lights of their own.
/// </summary>
public abstract class MeshFeatureBase : RenderFeature
{
    const string Wgsl = """
        struct Globals {
            view_proj: mat4x4<f32>,
            light_dir: vec4<f32>,
            light_color: vec4<f32>,
            sky: vec4<f32>,
            ground: vec4<f32>,
        };
        @group(0) @binding(0) var<uniform> g: Globals;

        struct Material { base_color: vec4<f32>, emissive: vec4<f32>, params: vec4<f32>, uv_u: vec4<f32>, uv_v: vec4<f32> };
        @group(1) @binding(0) var<uniform> mat: Material;
        @group(1) @binding(1) var base_tex: texture_2d<f32>;
        @group(1) @binding(2) var base_smp: sampler;

        struct VsIn {
            @location(0) position: vec3<f32>,
            @location(1) normal: vec3<f32>,
            @location(2) uv: vec2<f32>,
            @location(3) color: vec4<f32>,
            @location(4) m0: vec4<f32>,
            @location(5) m1: vec4<f32>,
            @location(6) m2: vec4<f32>,
            @location(7) m3: vec4<f32>,
            @location(8) n0: vec4<f32>,
            @location(9) n1: vec4<f32>,
            @location(10) n2: vec4<f32>,
            @location(11) tint: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) normal: vec3<f32>,
            @location(1) uv: vec2<f32>,
            @location(2) color: vec4<f32>,
            @location(3) mirror: f32,
        };

        @vertex fn vs_main(v: VsIn) -> VsOut {
            let world = mat4x4<f32>(v.m0, v.m1, v.m2, v.m3) * vec4<f32>(v.position, 1.0);
            let normal_matrix = mat3x3<f32>(v.n0.xyz, v.n1.xyz, v.n2.xyz);
            var o: VsOut;
            o.position = g.view_proj * world;
            o.normal = normal_matrix * v.normal;
            o.uv = v.uv;
            o.color = v.color * v.tint;
            o.mirror = v.n0.w;
            return o;
        }

        @fragment fn fs_main(i: VsOut, @builtin(front_facing) front: bool) -> @location(0) vec4<f32> {
            let uv1 = vec3<f32>(i.uv, 1.0);
            let uv = vec2<f32>(dot(mat.uv_u.xyz, uv1), dot(mat.uv_v.xyz, uv1));
            let color = mat.base_color * textureSample(base_tex, base_smp, uv) * i.color;
            if (mat.params.y > 0.5 && color.a < mat.params.x) { discard; }
            if (mat.params.z > 0.5) { return vec4<f32>(color.rgb + mat.emissive.rgb, color.a); }
            var n = normalize(i.normal);
            // Double-sided: light the back of a face as if it were a front. Single-sided faces seen are always fronts.
            if (mat.params.w > 0.5) { n = n * select(-1.0, 1.0, front) * i.mirror; }
            let lit = max(dot(n, -g.light_dir.xyz), 0.0);
            let ambient = mix(g.ground.rgb, g.sky.rgb, n.y * 0.5 + 0.5);
            return vec4<f32>(color.rgb * (ambient + g.light_color.rgb * lit) + mat.emissive.rgb, color.a);
        }
        """;

    struct Item
    {
        public RenderPart Part;
        public int Pipeline;
        public MeshInstance Instance;
        public float Distance;
    }

    readonly List<Item> _items = [];
    MeshInstance[] _instances = [];
    GraphicsDevice _device = null!;
    Shader _shader = null!;
    // One per face culling: 0 back faces hidden, 1 front faces hidden (mirrored transforms), 2 none (double-sided).
    readonly RenderPipeline[] _pipelines = new RenderPipeline[3];
    readonly BindGroup[] _globalGroups = new BindGroup[3];
    UniformBuffer<MeshGlobals> _globals = null!;
    GpuBuffer? _instanceBuffer;
    Vector3 _cameraPosition;

    protected abstract bool Transparent { get; }

    protected internal override void Initialize(GraphicsDevice device)
    {
        _device = device;
        var name = Transparent ? "transparent meshes" : "meshes";
        _shader = Shader.FromWgsl(device, Wgsl, name) ?? throw new InvalidOperationException("Mesh shader failed to compile.");
        _globals = new UniformBuffer<MeshGlobals>(device);
        CullMode[] culls = [CullMode.Back, CullMode.Front, CullMode.None];
        for (int i = 0; i < 3; i++)
        {
            _pipelines[i] = RenderPipeline.Create(device, new RenderPipelineSettings
            {
                Shader = _shader,
                Label = $"{name} ({culls[i]})",
                Blend = Transparent ? BlendMode.Alpha : BlendMode.Opaque,
                Cull = culls[i],
                VertexBuffers = [MeshVertex.Layout, MeshInstance.Layout],
                DepthWrite = !Transparent,
            }) ?? throw new InvalidOperationException("Mesh pipeline failed to build.");
            _globalGroups[i] = BindGroup.ForUniform(device, _pipelines[i], _globals);
        }
    }

    protected internal override void Begin(RenderContext ctx)
    {
        _items.Clear();
        _cameraPosition = ctx.Camera.Position;
    }

    /// <summary>Adds one copy of a part. <see cref="RenderContext.DrawMesh"/> picks the right feature for each part.</summary>
    public void Add(RenderPart part, in Matrix4x4 world, Color tint)
    {
        float det = world.GetDeterminant();
        Matrix4x4.Invert(world, out var inverse);
        var normal = Matrix4x4.Transpose(inverse);
        float mirror = det < 0 ? -1 : 1;
        _items.Add(new Item
        {
            Part = part,
            Pipeline = part.Material.DoubleSided ? 2 : det < 0 ? 1 : 0,
            Instance = new MeshInstance
            {
                World = world,
                N0 = new Vector4(normal.M11, normal.M12, normal.M13, mirror),
                N1 = new Vector4(normal.M21, normal.M22, normal.M23, 0),
                N2 = new Vector4(normal.M31, normal.M32, normal.M33, 0),
                Tint = new Vector4(tint.R, tint.G, tint.B, tint.A),
            },
            Distance = Transparent ? Vector3.DistanceSquared(Vector3.Transform(part.Center, world), _cameraPosition) : 0,
        });
    }

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (_items.Count == 0) return;
        if (Transparent) _items.Sort((a, b) => b.Distance.CompareTo(a.Distance)); // far to near
        else
            _items.Sort((a, b) => a.Pipeline != b.Pipeline ? a.Pipeline.CompareTo(b.Pipeline)
                : a.Part.Material.Id != b.Part.Material.Id ? a.Part.Material.Id.CompareTo(b.Part.Material.Id)
                : a.Part.Id.CompareTo(b.Part.Id));

        int count = _items.Count;
        if (_instances.Length < count) _instances = new MeshInstance[Math.Max(count, _instances.Length * 2)];
        for (int i = 0; i < count; i++) _instances[i] = _items[i].Instance;
        ulong size = (ulong)(count * MeshInstance.Size);
        if (_instanceBuffer is null || _instanceBuffer.Size < size)
        {
            _instanceBuffer?.Dispose();
            _instanceBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(size * 2, 64 * MeshInstance.Size), "mesh instances");
        }
        _instanceBuffer.Write<MeshInstance>(_instances.AsSpan(0, count));

        // A fixed sun from above-front-left, warm, with a cool sky and a dark ground below.
        _globals.Write(new MeshGlobals
        {
            ViewProjection = ctx.Camera.ViewProjection(ctx.AspectRatio),
            LightDirection = new Vector4(Vector3.Normalize(new Vector3(-0.4f, -1f, -0.55f)), 0),
            LightColor = new Vector4(0.95f, 0.9f, 0.8f, 0),
            Sky = new Vector4(0.42f, 0.47f, 0.56f, 0),
            Ground = new Vector4(0.2f, 0.18f, 0.16f, 0),
        });

        int current = -1;
        pass.SetVertexBuffer(1, _instanceBuffer);
        for (int start = 0; start < count;)
        {
            var first = _items[start];
            int end = start + 1;
            while (end < count && _items[end].Part == first.Part && _items[end].Pipeline == first.Pipeline) end++;
            if (first.Pipeline != current)
            {
                current = first.Pipeline;
                pass.SetPipeline(_pipelines[current]);
                pass.SetBindGroup(0, _globalGroups[current]);
            }
            pass.SetBindGroup(1, first.Part.Material.For(_pipelines[current]));
            pass.SetVertexBuffer(0, first.Part.Vertices);
            pass.SetIndexBuffer(first.Part.Indices, IndexFormat.Uint32);
            pass.DrawIndexed(first.Part.IndexCount, (uint)(end - start), 0, 0, (uint)start);
            start = end;
        }
    }

    public override void Dispose()
    {
        _instanceBuffer?.Dispose();
        foreach (var g in _globalGroups) g?.Dispose();
        foreach (var p in _pipelines) p?.Dispose();
        _globals?.Dispose();
        _shader?.Dispose();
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
