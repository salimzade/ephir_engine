using Wgpu = Silk.NET.WebGPU;

namespace Ephir.Graphics;

// Ephir's own names for GPU options, so game code never needs to import the WebGPU bindings.

public enum VertexFormat { Float32, Float32x2, Float32x3, Float32x4, Unorm8x4, Uint32, Sint32, Uint16x4, Unorm16x4 }

public enum VertexStepMode
{
    /// <summary>Advance once per vertex.</summary>
    Vertex,
    /// <summary>Advance once per instance (instanced drawing).</summary>
    Instance,
}

public enum IndexFormat { Uint16, Uint32 }

public enum CullMode { None, Front, Back }

public enum PrimitiveTopology { TriangleList, TriangleStrip, LineList, LineStrip, PointList }

internal static class GraphicsEnumExtensions
{
    public static Wgpu.VertexFormat ToWgpu(this VertexFormat f) => f switch
    {
        VertexFormat.Float32 => Wgpu.VertexFormat.Float32,
        VertexFormat.Float32x2 => Wgpu.VertexFormat.Float32x2,
        VertexFormat.Float32x3 => Wgpu.VertexFormat.Float32x3,
        VertexFormat.Float32x4 => Wgpu.VertexFormat.Float32x4,
        VertexFormat.Unorm8x4 => Wgpu.VertexFormat.Unorm8x4,
        VertexFormat.Uint32 => Wgpu.VertexFormat.Uint32,
        VertexFormat.Sint32 => Wgpu.VertexFormat.Sint32,
        VertexFormat.Uint16x4 => Wgpu.VertexFormat.Uint16x4,
        VertexFormat.Unorm16x4 => Wgpu.VertexFormat.Unorm16x4,
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    public static Wgpu.VertexStepMode ToWgpu(this VertexStepMode m) =>
        m == VertexStepMode.Instance ? Wgpu.VertexStepMode.Instance : Wgpu.VertexStepMode.Vertex;

    public static Wgpu.IndexFormat ToWgpu(this IndexFormat f) =>
        f == IndexFormat.Uint16 ? Wgpu.IndexFormat.Uint16 : Wgpu.IndexFormat.Uint32;

    public static Wgpu.CullMode ToWgpu(this CullMode c) => c switch
    {
        CullMode.Front => Wgpu.CullMode.Front,
        CullMode.Back => Wgpu.CullMode.Back,
        _ => Wgpu.CullMode.None,
    };

    public static Wgpu.PrimitiveTopology ToWgpu(this PrimitiveTopology t) => t switch
    {
        PrimitiveTopology.TriangleStrip => Wgpu.PrimitiveTopology.TriangleStrip,
        PrimitiveTopology.LineList => Wgpu.PrimitiveTopology.LineList,
        PrimitiveTopology.LineStrip => Wgpu.PrimitiveTopology.LineStrip,
        PrimitiveTopology.PointList => Wgpu.PrimitiveTopology.PointList,
        _ => Wgpu.PrimitiveTopology.TriangleList,
    };
}
