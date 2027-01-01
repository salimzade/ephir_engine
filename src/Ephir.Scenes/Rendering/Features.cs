using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

/// <summary>Alpha-tested sprites (hard edges, depth-written), sorted by texture for fewer draw calls.</summary>
public class SpriteFeature : RenderFeature
{
    public SpriteBatch Batch { get; private set; } = null!;
    public override int Order => 100;
    protected virtual SpriteBatchSettings Settings => SpriteBatchSettings.Default with { SortMode = SpriteSortMode.Texture };

    protected internal override void Initialize(GraphicsDevice device) => Batch = new SpriteBatch(device);
    protected internal override void Begin(RenderContext ctx) => Batch.Begin(ctx.Frame, ctx.Camera, Settings with { Time = ctx.Time, Fog = ctx.Environment.Fog });
    protected internal override void Draw(RenderPass pass, RenderContext ctx) => Batch.End(pass);
    public override void Dispose() => Batch?.Dispose();
}

/// <summary>Blended sprites drawn back to front without writing depth: shadows, glows, highlights.</summary>
public sealed class TransparentSpriteFeature : SpriteFeature
{
    public override int Order => 200;
    protected override SpriteBatchSettings Settings => SpriteBatchSettings.Transparent;
}

[StructLayout(LayoutKind.Sequential)]
struct LineVertex : IVertex
{
    public Vector3 Position;
    public Vector4 Color;

    public static VertexLayout Layout { get; } = new(28,
    [
        new(0, VertexFormat.Float32x3, 0),
        new(1, VertexFormat.Float32x4, 12),
    ]);
}

/// <summary>Colored 3D lines in one draw call.</summary>
public abstract class LineFeatureBase : RenderFeature
{
    const string Wgsl = """
        struct Globals { view_proj: mat4x4<f32> };
        @group(0) @binding(0) var<uniform> globals: Globals;
        struct VsIn { @location(0) position: vec3<f32>, @location(1) color: vec4<f32> };
        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) color: vec4<f32> };
        @vertex fn vs_main(v: VsIn) -> VsOut {
            var o: VsOut;
            o.position = globals.view_proj * vec4<f32>(v.position, 1.0);
            o.color = v.color;
            return o;
        }
        @fragment fn fs_main(i: VsOut) -> @location(0) vec4<f32> { return i.color; }
        """;

    readonly List<LineVertex> _vertices = [];
    GraphicsDevice _device = null!;
    Shader _shader = null!;
    readonly Dictionary<TextureFormat, (RenderPipeline Pipeline, BindGroup Globals)> _pipelines = [];
    UniformBuffer<Matrix4x4> _globals = null!;
    GpuBuffer? _buffer;

    protected abstract bool DepthTest { get; }

    protected internal override void Initialize(GraphicsDevice device)
    {
        _device = device;
        _shader = Shader.FromWgsl(device, Wgsl, "lines") ?? throw new InvalidOperationException("Line shader failed to compile.");
        _globals = new UniformBuffer<Matrix4x4>(device);
    }

    (RenderPipeline Pipeline, BindGroup Globals) PipelineFor(TextureFormat format)
    {
        if (_pipelines.TryGetValue(format, out var found)) return found;
        var pipeline = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = DepthTest ? "lines" : "overlay lines",
            Blend = BlendMode.Alpha,
            Topology = PrimitiveTopology.LineList,
            VertexBuffers = [LineVertex.Layout],
            DepthTest = DepthTest,
            DepthWrite = false,
            TargetFormat = format,
        }) ?? throw new InvalidOperationException("Line pipeline failed to build.");
        return _pipelines[format] = (pipeline, BindGroup.ForUniform(_device, pipeline, _globals));
    }

    protected internal override void Begin(RenderContext ctx) => _vertices.Clear();

    public void Add(Vector3 a, Vector3 b, Color color)
    {
        var c = new Vector4(color.R, color.G, color.B, color.A);
        _vertices.Add(new LineVertex { Position = a, Color = c });
        _vertices.Add(new LineVertex { Position = b, Color = c });
    }

    public void AddBox(Bounds box, Color color)
    {
        var (n, x) = (box.Min, box.Max);
        Vector3[] p =
        [
            new(n.X, n.Y, n.Z), new(x.X, n.Y, n.Z), new(x.X, n.Y, x.Z), new(n.X, n.Y, x.Z),
            new(n.X, x.Y, n.Z), new(x.X, x.Y, n.Z), new(x.X, x.Y, x.Z), new(n.X, x.Y, x.Z),
        ];
        for (int i = 0; i < 4; i++)
        {
            Add(p[i], p[(i + 1) % 4], color);
            Add(p[i + 4], p[(i + 1) % 4 + 4], color);
            Add(p[i], p[i + 4], color);
        }
    }

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (_vertices.Count == 0) return;
        ulong size = (ulong)(_vertices.Count * 28);
        if (_buffer is null || _buffer.Size < size)
        {
            _buffer?.Dispose();
            _buffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(size * 2, 4096), "lines");
        }
        _buffer.Write<LineVertex>(CollectionsMarshal.AsSpan(_vertices));
        _globals.Write(ctx.Camera.ViewProjection(ctx.AspectRatio));
        var (pipeline, globals) = PipelineFor(pass.ColorFormat);
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, globals);
        pass.SetVertexBuffer(0, _buffer);
        pass.Draw((uint)_vertices.Count);
    }

    public override void Dispose()
    {
        _buffer?.Dispose();
        foreach (var (pipeline, globals) in _pipelines.Values)
        {
            globals.Dispose();
            pipeline.Dispose();
        }
        _globals?.Dispose();
        _shader?.Dispose();
    }
}

/// <summary>Lines hidden behind solid geometry (grids, debug drawing).</summary>
public sealed class LineFeature : LineFeatureBase
{
    public override int Order => 250;
    protected override bool DepthTest => true;
}

/// <summary>Lines drawn on top of everything (selection outlines, gizmos).</summary>
public sealed class OverlayLineFeature : LineFeatureBase
{
    public override int Order => 400;
    protected override bool DepthTest => false;
}

/// <summary>World-space text (<see cref="Components.TextRenderer"/>): depth-tested, sorted back to front, after particles.</summary>
public class WorldTextFeature : RenderFeature
{
    public QuadBatch Batch { get; private set; } = null!;
    public override int Order => 230;
    protected virtual bool DepthTest => true;

    protected internal override void Initialize(GraphicsDevice device) => Batch = new QuadBatch(device);
    protected internal override void Begin(RenderContext ctx) =>
        Batch.Begin(ctx.Frame, ctx.Camera.ViewProjection(ctx.AspectRatio), DepthTest, sortBackToFront: true);
    protected internal override void Draw(RenderPass pass, RenderContext ctx) => Batch.End(pass);
    public override void Dispose() => Batch?.Dispose();
}

/// <summary>World-space text drawn over everything (name tags, damage numbers).</summary>
public sealed class OverlayTextFeature : WorldTextFeature
{
    public override int Order => 300;
    protected override bool DepthTest => false;
}
