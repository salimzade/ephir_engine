using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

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
/// Block columns on the grid, drawn with one instanced draw call.
/// The shader is loaded from Assets and hot-reloads.
/// </summary>
sealed class Blocks : IDisposable
{
    const string ShaderPath = "Shaders/blocks.wgsl";
    public const int MaxHeight = 4;

    readonly GraphicsDevice _device;
    readonly Dictionary<(int X, int Z), int> _heights = [];
    readonly GpuBuffer _cubeVertices, _cubeIndices, _instances;
    readonly uint _indexCount;
    readonly UniformBuffer<MeshGlobals> _globals;
    readonly FileWatcher _watcher;
    readonly int _capacity;
    Shader? _shader;
    RenderPipeline? _pipeline;
    BindGroup? _bindGroup;
    bool _dirty = true;
    int _instanceCount;

    public Blocks(GraphicsDevice device, int capacity)
    {
        _device = device;
        _capacity = capacity;
        var (vertices, indices) = CubeVertex.UnitCube();
        _cubeVertices = GpuBuffer.Create<CubeVertex>(device, BufferKind.Vertex, vertices, "cube vertices");
        _cubeIndices = GpuBuffer.Create<ushort>(device, BufferKind.Index, indices, "cube indices");
        _indexCount = (uint)indices.Length;
        _instances = new GpuBuffer(device, BufferKind.Vertex, (ulong)(capacity * Marshal.SizeOf<BlockInstance>()), "block instances");
        _globals = new UniformBuffer<MeshGlobals>(device);
        if (!TryBuildPipeline()) throw new InvalidOperationException("Block shader failed to load.");
        _watcher = new FileWatcher(Assets.Path(ShaderPath));
    }

    public int Count => _heights.Count;

    public void Clear()
    {
        _heights.Clear();
        _dirty = true;
    }

    public int HeightAt(int x, int z) => _heights.GetValueOrDefault((x, z));
    public IEnumerable<KeyValuePair<(int X, int Z), int>> All => _heights;

    public void Set(int x, int z, int height)
    {
        height = Math.Clamp(height, 0, MaxHeight);
        if (height == 0) _heights.Remove((x, z));
        else if (_heights.Count < _capacity || _heights.ContainsKey((x, z))) _heights[(x, z)] = height;
        _dirty = true;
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
        });
        if (pipeline is null) { shader.Dispose(); return false; }

        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        (_shader, _pipeline) = (shader, pipeline);
        _bindGroup = BindGroup.ForUniform(_device, pipeline, _globals);
        return true;
    }

    public void Update()
    {
        if (_watcher.PollChanged())
            Log.Info(TryBuildPipeline() ? "Block shader reloaded." : "Block shader reload failed; keeping the previous version.");

        if (!_dirty) return;
        _dirty = false;
        var data = new BlockInstance[_heights.Count];
        int i = 0;
        foreach (var ((x, z), h) in _heights)
        {
            // Stable per-tile color variation.
            float tint = ((x * 73856093) ^ (z * 19349663)) % 100 / 100f * 0.12f;
            var baseColor = h switch
            {
                1 => new Vector4(0.80f, 0.70f, 0.55f, 1),
                2 => new Vector4(0.72f, 0.56f, 0.46f, 1),
                3 => new Vector4(0.60f, 0.62f, 0.70f, 1),
                _ => new Vector4(0.86f, 0.84f, 0.80f, 1),
            };
            data[i++] = new BlockInstance
            {
                Offset = new Vector3(x, 0, z),
                Height = h,
                Color = baseColor - new Vector4(tint, tint, tint, 0),
            };
        }
        _instances.Write<BlockInstance>(data);
        _instanceCount = data.Length;
    }

    public void Draw(RenderPass pass, Camera camera, float aspect)
    {
        _globals.Write(new MeshGlobals
        {
            ViewProjection = camera.ViewProjection(aspect),
            LightDirection = new Vector4(Vector3.Normalize(new Vector3(-0.45f, -1f, -0.3f)), 0),
        });
        if (_instanceCount == 0) return;
        pass.SetPipeline(_pipeline!);
        pass.SetBindGroup(0, _bindGroup!);
        pass.SetVertexBuffer(0, _cubeVertices);
        pass.SetVertexBuffer(1, _instances);
        pass.SetIndexBuffer(_cubeIndices, IndexFormat.Uint16);
        pass.DrawIndexed(_indexCount, (uint)_instanceCount);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        _globals.Dispose();
        _instances.Dispose();
        _cubeIndices.Dispose();
        _cubeVertices.Dispose();
    }
}
