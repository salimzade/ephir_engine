using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Rendering;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Sandbox;

[StructLayout(LayoutKind.Sequential)]
struct CubeVertex : IVertex
{
    public Vector3 Position;
    public Vector3 Normal;

    public static VertexLayout Layout { get; } = new(24,
    [
        new(0, VertexFormat.Float32x3, 0),
        new(1, VertexFormat.Float32x3, 12),
    ]);

    /// <summary>A unit cube from (0,0,0) to (1,1,1): 24 vertices (flat normals per face) and 36 indices.</summary>
    public static (CubeVertex[] Vertices, ushort[] Indices) UnitCube()
    {
        (Vector3 n, Vector3[] c)[] faces =
        [
            (Vector3.UnitY,  [new(0, 1, 0), new(1, 1, 0), new(1, 1, 1), new(0, 1, 1)]),
            (-Vector3.UnitY, [new(0, 0, 0), new(1, 0, 0), new(1, 0, 1), new(0, 0, 1)]),
            (Vector3.UnitX,  [new(1, 0, 0), new(1, 1, 0), new(1, 1, 1), new(1, 0, 1)]),
            (-Vector3.UnitX, [new(0, 0, 0), new(0, 1, 0), new(0, 1, 1), new(0, 0, 1)]),
            (Vector3.UnitZ,  [new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)]),
            (-Vector3.UnitZ, [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)]),
        ];
        var vertices = new List<CubeVertex>();
        var indices = new List<ushort>();
        foreach (var (n, corners) in faces)
        {
            ushort b = (ushort)vertices.Count;
            foreach (var c in corners) vertices.Add(new CubeVertex { Position = c, Normal = n });
            indices.AddRange([b, (ushort)(b + 1), (ushort)(b + 2), b, (ushort)(b + 2), (ushort)(b + 3)]);
        }
        return (vertices.ToArray(), indices.ToArray());
    }
}

/// <summary>Per-instance data: one per block column.</summary>
[StructLayout(LayoutKind.Sequential)]
struct BlockInstance : IVertex
{
    public Vector3 Offset;
    public float Height;
    public Vector4 Color;

    public static VertexLayout Layout { get; } = new VertexLayout(32,
    [
        new(2, VertexFormat.Float32x3, 0),
        new(3, VertexFormat.Float32, 12),
        new(4, VertexFormat.Float32x4, 16),
    ]).PerInstance();
}

[StructLayout(LayoutKind.Sequential)]
struct MeshGlobals
{
    public Matrix4x4 ViewProjection;
    public Vector4 LightDirection;
}

/// <summary>
/// Draws every <see cref="BlockStack"/> with one instanced draw call.
/// The shader is loaded from Assets/Shaders/blocks.wgsl and reloads when the file is saved.
/// </summary>
public sealed class BlockFeature : RenderFeature
{
    const string ShaderPath = "Shaders/blocks.wgsl";

    readonly List<BlockInstance> _instances = [];
    GraphicsDevice _device = null!;
    GpuBuffer _cubeVertices = null!, _cubeIndices = null!;
    GpuBuffer? _instanceBuffer;
    uint _indexCount;
    UniformBuffer<MeshGlobals> _globals = null!;
    FileWatcher _watcher = null!;
    Shader? _shader;
    RenderPipeline? _pipeline;
    BindGroup? _bindGroup;
    TextureFormat _format; // not the window's when the scene has post-processing

    public override int Order => 50; // opaque, before sprites

    protected override void Initialize(GraphicsDevice device)
    {
        _device = device;
        var (vertices, indices) = CubeVertex.UnitCube();
        _cubeVertices = GpuBuffer.Create<CubeVertex>(device, BufferKind.Vertex, vertices, "cube vertices");
        _cubeIndices = GpuBuffer.Create<ushort>(device, BufferKind.Index, indices, "cube indices");
        _indexCount = (uint)indices.Length;
        _globals = new UniformBuffer<MeshGlobals>(device);
        _watcher = new FileWatcher(Assets.Path(ShaderPath));
    }

    bool TryBuildPipeline()
    {
        var shader = Shader.Load(_device, ShaderPath);
        if (shader is null) return false;
        var pipeline = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = shader,
            Label = "blocks",
            Blend = BlendMode.Opaque,
            Cull = CullMode.Back,
            VertexBuffers = [CubeVertex.Layout, BlockInstance.Layout],
            TargetFormat = _format,
        });
        if (pipeline is null) { shader.Dispose(); return false; }

        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        (_shader, _pipeline) = (shader, pipeline);
        _bindGroup = BindGroup.ForUniform(_device, pipeline, _globals);
        return true;
    }

    protected override void Begin(RenderContext ctx)
    {
        _instances.Clear();
        if (ctx.Frame.ColorFormat != _format)
        {
            _format = ctx.Frame.ColorFormat;
            _pipeline?.Dispose();
            _pipeline = null;
            if (!TryBuildPipeline()) Log.Error("Block shader failed to load; blocks will not be drawn until it is fixed.");
        }
        else if (_watcher.PollChanged())
            Log.Info(TryBuildPipeline() ? "Block shader reloaded." : "Block shader reload failed; keeping the previous version.");
    }

    public void Add(Vector3 corner, float height, Vector4 color) =>
        _instances.Add(new BlockInstance { Offset = corner, Height = height, Color = color });

    protected override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (_instances.Count == 0 || _pipeline is null) return;
        ulong size = (ulong)(_instances.Count * Marshal.SizeOf<BlockInstance>());
        if (_instanceBuffer is null || _instanceBuffer.Size < size)
        {
            _instanceBuffer?.Dispose();
            _instanceBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(size * 2, 4096), "block instances");
        }
        _instanceBuffer.Write<BlockInstance>(CollectionsMarshal.AsSpan(_instances));
        _globals.Write(new MeshGlobals
        {
            ViewProjection = ctx.Camera.ViewProjection(ctx.AspectRatio),
            LightDirection = new Vector4(Vector3.Normalize(new Vector3(-0.45f, -1f, -0.3f)), 0),
        });
        pass.SetPipeline(_pipeline);
        pass.SetBindGroup(0, _bindGroup!);
        pass.SetVertexBuffer(0, _cubeVertices);
        pass.SetVertexBuffer(1, _instanceBuffer);
        pass.SetIndexBuffer(_cubeIndices, IndexFormat.Uint16);
        pass.DrawIndexed(_indexCount, (uint)_instances.Count);
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        _globals?.Dispose();
        _instanceBuffer?.Dispose();
        _cubeIndices?.Dispose();
        _cubeVertices?.Dispose();
    }
}
