using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>Per-particle GPU data. The quad's corners are made in the vertex shader, so there's no vertex buffer.</summary>
[StructLayout(LayoutKind.Sequential)]
struct ParticleInstance : IVertex
{
    public Vector4 PositionRotation; // xyz world position, w rotation (radians)
    public Vector4 SizeFacing;       // xy size, z facing (SpriteFacing as a number, +4 when additive), w softness
    public Vector4 Color;
    public Vector4 Uv;               // min u, min v, max u, max v

    public static VertexLayout Layout { get; } = new VertexLayout(64,
    [
        new(0, VertexFormat.Float32x4, 0),
        new(1, VertexFormat.Float32x4, 16),
        new(2, VertexFormat.Float32x4, 32),
        new(3, VertexFormat.Float32x4, 48),
    ]).PerInstance();
}

[StructLayout(LayoutKind.Sequential)]
struct ParticleGlobals
{
    public Matrix4x4 ViewProjection;
    public Vector4 CameraRight;
    public Vector4 CameraUp;
    public Vector4 UprightRight;
    public Vector4 Depth; // near, far, 1 = orthographic
    public Vector4 CameraPosition;
    public Vector4 FogColor, Fog;
}

/// <summary>
/// Draws every <see cref="ParticleSystem"/>'s particles as instanced quads. Alpha-blended particles from all systems are
/// sorted back to front together; additive ones are drawn after them, grouped by texture. Both test depth (so walls
/// hide them) without writing it. Soft ones also read it, to fade out where they meet solid things.
/// </summary>
public sealed class ParticleFeature : RenderFeature
{
    const string Wgsl = FogSettings.Wgsl + """
        struct Globals {
            view_proj: mat4x4<f32>,
            cam_right: vec4<f32>,
            cam_up: vec4<f32>,
            upright_right: vec4<f32>,
            depth: vec4<f32>,
            camera: vec4<f32>,
            fog_color: vec4<f32>,
            fog: vec4<f32>,
        };
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(1) @binding(0) var tex: texture_2d<f32>;
        @group(1) @binding(1) var samp: sampler;

        struct Inst {
            @location(0) pos_rot: vec4<f32>,
            @location(1) size_facing: vec4<f32>,
            @location(2) color: vec4<f32>,
            @location(3) uv: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) @interpolate(flat) softness: f32,
            @location(3) distance: f32,
            @location(4) @interpolate(flat) added: f32,
        };

        @vertex
        fn vs_main(@builtin(vertex_index) vi: u32, i: Inst) -> VsOut {
            var corners = array<vec2<f32>, 6>(
                vec2<f32>(-0.5, 0.5), vec2<f32>(0.5, -0.5), vec2<f32>(0.5, 0.5),
                vec2<f32>(-0.5, 0.5), vec2<f32>(-0.5, -0.5), vec2<f32>(0.5, -0.5));
            let c = corners[vi];

            // Same orientations as SpriteBatch: 0 flat, 1 ground, 2 billboard, 3 upright billboard.
            let kind = i32(i.size_facing.z + 0.5);
            let facing = kind & 3;
            var right = vec3<f32>(1.0, 0.0, 0.0);
            var up = vec3<f32>(0.0, 1.0, 0.0);
            if (facing == 1) { up = vec3<f32>(0.0, 0.0, -1.0); }
            else if (facing == 2) { right = g.cam_right.xyz; up = g.cam_up.xyz; }
            else if (facing == 3) { right = g.upright_right.xyz; }

            let cs = cos(i.pos_rot.w);
            let sn = sin(i.pos_rot.w);
            let r = right * cs + up * sn;
            let u = up * cs - right * sn;
            let world = i.pos_rot.xyz + r * (c.x * i.size_facing.x) + u * (c.y * i.size_facing.y);

            var o: VsOut;
            o.position = g.view_proj * vec4<f32>(world, 1.0);
            o.uv = vec2<f32>(mix(i.uv.x, i.uv.z, c.x + 0.5), mix(i.uv.y, i.uv.w, 0.5 - c.y));
            o.color = i.color;
            o.softness = i.size_facing.w;
            o.distance = distance(world, g.camera.xyz);
            o.added = f32(kind >> 2u);
            return o;
        }

        @fragment
        fn fs_main(v: VsOut) -> @location(0) vec4<f32> {
            let c = textureSample(tex, samp, v.uv) * v.color;
            if (c.a < 0.003) { discard; }
            return vec4<f32>(ephir_fogged(c.rgb, v.distance, g.fog_color, g.fog, v.added), c.a);
        }
        """;

    /// <summary>Appended for soft particles: compares the particle's distance with the depth buffer's.</summary>
    const string SoftWgsl = """

        @group(2) @binding(0) var scene_depth: texture_depth_2d;

        // Depth buffer value -> distance from the camera plane in world units.
        fn distance_of(d: f32) -> f32 {
            let near = g.depth.x;
            let far = g.depth.y;
            if (g.depth.z > 0.5) { return near + d * (far - near); }
            return near * far / (far - d * (far - near));
        }

        @fragment
        fn fs_soft(v: VsOut) -> @location(0) vec4<f32> {
            var c = textureSample(tex, samp, v.uv) * v.color;
            if (v.softness > 0.0) {
                let behind = distance_of(textureLoad(scene_depth, vec2<i32>(v.position.xy), 0)) - distance_of(v.position.z);
                c.a *= clamp(behind / v.softness, 0.0, 1.0);
            }
            if (c.a < 0.003) { discard; }
            return vec4<f32>(ephir_fogged(c.rgb, v.distance, g.fog_color, g.fog, v.added), c.a);
        }
        """;

    struct Item
    {
        public Texture2D Texture;
        public ParticleBlend Blend;
        public ParticleInstance Data;
        public float Depth;
        public int Order;
    }

    sealed class PipelineState(RenderPipeline pipeline, BindGroup globals) : IDisposable
    {
        public readonly RenderPipeline Pipeline = pipeline;
        public readonly BindGroup Globals = globals;
        public readonly Dictionary<Texture2D, BindGroup> Textures = [];
        public void Dispose()
        {
            foreach (var g in Textures.Values) g.Dispose();
            Globals.Dispose();
            Pipeline.Dispose();
        }
    }

    readonly List<Item> _items = [];
    ParticleInstance[] _instances = new ParticleInstance[1024];
    GraphicsDevice _device = null!;
    Shader _shader = null!;
    UniformBuffer<ParticleGlobals> _globals = null!;
    PipelineState _alpha = null!, _additive = null!;
    PipelineState? _softAlpha, _softAdditive;
    Shader? _softShader;
    BindGroup? _depthForAlpha, _depthForAdditive;
    nint _depthId;
    bool _anySoft;
    GpuBuffer? _buffer;
    Vector3 _cameraPosition, _cameraForward;

    /// <summary>Drawn after transparent sprites (200), before lines (250).</summary>
    public override int Order => 210;

    protected internal override bool ReadsDepth => _anySoft;

    /// <summary>A soft round dot, used when a particle system has no texture.</summary>
    public Texture2D DefaultTexture { get; private set; } = null!;

    /// <summary>Particles drawn in the last frame, for stats.</summary>
    public int LastParticleCount { get; private set; }

    protected internal override void Initialize(GraphicsDevice device)
    {
        _device = device;
        _shader = Shader.FromWgsl(device, Wgsl, "particles") ?? throw new InvalidOperationException("Particle shader failed to compile.");
        _globals = new UniformBuffer<ParticleGlobals>(device);
        _alpha = CreatePipeline(BlendMode.Alpha, _shader, "fs_main");
        _additive = CreatePipeline(BlendMode.Additive, _shader, "fs_main");
        DefaultTexture = CreateSoftDot(device);
    }

    /// <summary>Soft particles' pipelines, made when a scene first uses them, and the depth buffer they read.</summary>
    void PrepareSoft(Frame frame)
    {
        if (_softShader is null)
        {
            _softShader = Shader.FromWgsl(_device, Wgsl + SoftWgsl, "soft particles") ?? throw new InvalidOperationException("Soft particle shader failed to compile.");
            _softAlpha = CreatePipeline(BlendMode.Alpha, _softShader, "fs_soft");
            _softAdditive = CreatePipeline(BlendMode.Additive, _softShader, "fs_soft");
        }
        if (_depthForAlpha is not null && _depthId == frame.DepthBufferId) return;
        _depthForAlpha?.Dispose();
        _depthForAdditive?.Dispose();
        _depthId = frame.DepthBufferId;
        _depthForAlpha = BindGroup.Create(_device, _softAlpha!.Pipeline, 2, BindingEntry.Depth(0, frame));
        _depthForAdditive = BindGroup.Create(_device, _softAdditive!.Pipeline, 2, BindingEntry.Depth(0, frame));
    }

    PipelineState CreatePipeline(BlendMode blend, Shader shader, string fragment)
    {
        var pipeline = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = shader,
            FragmentEntry = fragment,
            Label = blend == BlendMode.Additive ? "particles (additive)" : "particles",
            Blend = blend,
            VertexBuffers = [ParticleInstance.Layout],
            DepthTest = true,
            DepthWrite = false,
        }) ?? throw new InvalidOperationException("Particle pipeline failed to build.");
        return new PipelineState(pipeline, BindGroup.ForUniform(_device, pipeline, _globals));
    }

    static Texture2D CreateSoftDot(GraphicsDevice device)
    {
        const int n = 32;
        var rgba = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
            float d = MathF.Min(1f, MathF.Sqrt(dx * dx + dy * dy));
            float u = 1f - d, a = u * u * (3f - 2f * u); // smoothstep: opaque center, soft edge
            int i = (y * n + x) * 4;
            rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;
            rgba[i + 3] = (byte)(Math.Clamp(a, 0f, 1f) * 255);
        }
        return Texture2D.FromPixels(device, n, n, rgba, TextureFilter.Linear, name: "particle dot");
    }

    protected internal override void Begin(RenderContext ctx)
    {
        _items.Clear();
        _anySoft = false;
        _cameraPosition = ctx.Camera.Position;
        _cameraForward = ctx.Camera.Forward;
    }

    /// <summary>Queues one particle quad.</summary>
    /// <param name="uv">Texture region: min u, min v, max u, max v (0..1).</param>
    /// <param name="softness">Fade out within this distance in front of solid things; 0 = a hard edge.</param>
    public void Add(Texture2D texture, ParticleBlend blend, Vector3 position, Vector2 size, float rotation, Color color,
        Vector4 uv, SpriteFacing facing, float softness = 0)
    {
        _anySoft |= softness > 0;
        _items.Add(new Item
        {
            Texture = texture,
            Blend = blend,
            Data = new ParticleInstance
            {
                PositionRotation = new Vector4(position, rotation),
                SizeFacing = new Vector4(size, (float)facing + (blend == ParticleBlend.Additive ? 4 : 0), softness),
                Color = new Vector4(color.R, color.G, color.B, color.A),
                Uv = uv,
            },
            Depth = Vector3.Dot(position - _cameraPosition, _cameraForward),
            Order = _items.Count,
        });
    }

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        LastParticleCount = _items.Count;
        if (_items.Count == 0) return;

        var span = CollectionsMarshal.AsSpan(_items);
        span.Sort(static (a, b) =>
        {
            if (a.Blend != b.Blend) return a.Blend.CompareTo(b.Blend); // alpha first, then additive on top
            if (a.Blend == ParticleBlend.Alpha)
                return b.Depth != a.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order);
            int t = a.Texture.GetHashCode().CompareTo(b.Texture.GetHashCode());
            return t != 0 ? t : a.Order.CompareTo(b.Order);
        });

        int count = span.Length;
        if (_instances.Length < count) _instances = new ParticleInstance[Math.Max(count, _instances.Length * 2)];
        for (int i = 0; i < count; i++) _instances[i] = span[i].Data;

        ulong bytes = (ulong)(count * 64);
        if (_buffer is null || _buffer.Size < bytes)
        {
            _buffer?.Dispose();
            _buffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(bytes * 2, 64 * 1024), "particle instances");
        }
        _buffer.Write<ParticleInstance>(_instances.AsSpan(0, count));

        var cam = ctx.Camera;
        var right = cam.Right;
        var upright = new Vector3(right.X, 0, right.Z);
        upright = upright.LengthSquared() > 1e-6f ? Vector3.Normalize(upright) : Vector3.UnitX;
        _globals.Write(new ParticleGlobals
        {
            ViewProjection = cam.ViewProjection(ctx.AspectRatio),
            CameraRight = new Vector4(right, 0),
            CameraUp = new Vector4(cam.Up, 0),
            UprightRight = new Vector4(upright, 0),
            Depth = new Vector4(cam.Near, cam.Far, cam.Projection == CameraProjection.Orthographic ? 1 : 0, 0),
            CameraPosition = new Vector4(cam.Position, 0),
            FogColor = ctx.Environment.Fog.Color,
            Fog = ctx.Environment.Fog.Params,
        });
        if (_anySoft) PrepareSoft(ctx.Frame);
        pass.SetVertexBuffer(0, _buffer);

        // One instanced draw per run of particles sharing blend mode and texture.
        PipelineState? bound = null;
        int start = 0;
        for (int i = 1; i <= count; i++)
        {
            if (i < count && span[i].Blend == span[start].Blend && ReferenceEquals(span[i].Texture, span[start].Texture)) continue;
            bool additive = span[start].Blend == ParticleBlend.Additive;
            var state = _anySoft ? (additive ? _softAdditive! : _softAlpha!) : additive ? _additive : _alpha;
            if (state != bound)
            {
                pass.SetPipeline(state.Pipeline);
                pass.SetBindGroup(0, state.Globals);
                if (_anySoft) pass.SetBindGroup(2, additive ? _depthForAdditive! : _depthForAlpha!);
                bound = state;
            }
            var texture = span[start].Texture;
            if (!state.Textures.TryGetValue(texture, out var group))
                state.Textures[texture] = group = BindGroup.ForTexture(_device, state.Pipeline, texture, group: 1);
            pass.SetBindGroup(1, group);
            pass.Draw(6, (uint)(i - start), 0, (uint)start);
            start = i;
        }
    }

    public override void Dispose()
    {
        _buffer?.Dispose();
        _depthForAlpha?.Dispose();
        _depthForAdditive?.Dispose();
        _softAlpha?.Dispose();
        _softAdditive?.Dispose();
        _softShader?.Dispose();
        _alpha?.Dispose();
        _additive?.Dispose();
        DefaultTexture?.Dispose();
        _globals?.Dispose();
        _shader?.Dispose();
    }
}
