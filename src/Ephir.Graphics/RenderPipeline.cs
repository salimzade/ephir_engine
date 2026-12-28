using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace Ephir.Graphics;

public enum BlendMode { Opaque, Alpha, Additive }

/// <summary>Settings for building a <see cref="RenderPipeline"/>.</summary>
public sealed record RenderPipelineSettings
{
    public required Shader Shader { get; init; }
    public string VertexEntry { get; init; } = "vs_main";
    public string FragmentEntry { get; init; } = "fs_main";
    public BlendMode Blend { get; init; } = BlendMode.Alpha;
    public PrimitiveTopology Topology { get; init; } = PrimitiveTopology.TriangleList;
    public CullMode Cull { get; init; } = CullMode.None;
    /// <summary>Vertex buffer layouts, one per slot. Empty when the shader generates its own vertices.</summary>
    public VertexLayout[] VertexBuffers { get; init; } = [];
    /// <summary>Hide fragments behind what is already drawn.</summary>
    public bool DepthTest { get; init; } = true;
    /// <summary>Record this draw's depth so later draws can be hidden behind it.</summary>
    public bool DepthWrite { get; init; } = true;
    /// <summary>Target format; defaults to the window's back buffer format.</summary>
    public TextureFormat? TargetFormat { get; init; }
    public string Label { get; init; } = "pipeline";
}

/// <summary>
/// The full GPU state for a draw: shaders, blending, primitive type.
/// Bind group layouts are derived automatically from the shader.
/// </summary>
public sealed unsafe class RenderPipeline : IDisposable
{
    readonly GraphicsDevice _device;
    internal Silk.NET.WebGPU.RenderPipeline* Handle { get; private set; }

    RenderPipeline(GraphicsDevice device, Silk.NET.WebGPU.RenderPipeline* handle)
    {
        _device = device;
        Handle = handle;
    }

    /// <summary>Creates a pipeline. Returns null (and logs why) if the GPU rejects it.</summary>
    public static RenderPipeline? Create(GraphicsDevice device, RenderPipelineSettings s)
    {
        var api = device.Api;
        var vsEntry = SilkMarshal.StringToPtr(s.VertexEntry);
        var fsEntry = SilkMarshal.StringToPtr(s.FragmentEntry);
        var label = SilkMarshal.StringToPtr(s.Label);
        var layouts = stackalloc VertexBufferLayout[Math.Max(1, s.VertexBuffers.Length)];
        int totalElements = s.VertexBuffers.Sum(l => l.Elements.Length);
        var attributes = (VertexAttribute*)NativeMemory.Alloc((nuint)Math.Max(1, totalElements), (nuint)sizeof(VertexAttribute));
        try
        {
            int next = 0;
            for (int i = 0; i < s.VertexBuffers.Length; i++)
            {
                var vl = s.VertexBuffers[i];
                var first = attributes + next;
                foreach (var e in vl.Elements)
                    attributes[next++] = new VertexAttribute { Format = e.Format.ToWgpu(), Offset = e.Offset, ShaderLocation = e.Location };
                layouts[i] = new VertexBufferLayout
                {
                    ArrayStride = vl.Stride,
                    StepMode = vl.StepMode.ToWgpu(),
                    AttributeCount = (nuint)vl.Elements.Length,
                    Attributes = first,
                };
            }

            var blend = s.Blend switch
            {
                BlendMode.Additive => new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                },
                _ => new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                },
            };
            var target = new ColorTargetState
            {
                Format = s.TargetFormat ?? device.SurfaceFormat,
                Blend = s.Blend == BlendMode.Opaque ? null : &blend,
                WriteMask = ColorWriteMask.All,
            };
            var fragment = new FragmentState
            {
                Module = s.Shader.Handle,
                EntryPoint = (byte*)fsEntry,
                TargetCount = 1,
                Targets = &target,
            };
            var depthStencil = new DepthStencilState
            {
                Format = GraphicsDevice.DepthFormat,
                DepthWriteEnabled = s.DepthWrite,
                DepthCompare = s.DepthTest ? CompareFunction.LessEqual : CompareFunction.Always,
                StencilFront = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
                StencilBack = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
            };
            var desc = new RenderPipelineDescriptor
            {
                Label = (byte*)label,
                Layout = null, // "auto" layout: inferred from the shader's bindings
                Vertex = new VertexState
                {
                    Module = s.Shader.Handle,
                    EntryPoint = (byte*)vsEntry,
                    BufferCount = (nuint)s.VertexBuffers.Length,
                    Buffers = layouts,
                },
                Primitive = new PrimitiveState
                {
                    Topology = s.Topology.ToWgpu(),
                    StripIndexFormat = Silk.NET.WebGPU.IndexFormat.Undefined,
                    FrontFace = FrontFace.Ccw,
                    CullMode = s.Cull.ToWgpu(),
                },
                Multisample = new MultisampleState { Count = 1, Mask = ~0u },
                Fragment = &fragment,
                DepthStencil = &depthStencil,
            };

            int errorsBefore = device.ErrorCount;
            var handle = api.DeviceCreateRenderPipeline(device.Device, &desc);
            if (handle is null || device.ErrorCount != errorsBefore)
            {
                if (handle is not null) api.RenderPipelineRelease(handle);
                Log.Error($"Pipeline '{s.Label}' could not be created.");
                return null;
            }
            return new RenderPipeline(device, handle);
        }
        finally
        {
            NativeMemory.Free(attributes);
            SilkMarshal.Free(vsEntry);
            SilkMarshal.Free(fsEntry);
            SilkMarshal.Free(label);
        }
    }

    internal BindGroupLayout* GetBindGroupLayout(uint index) =>
        _device.Api.RenderPipelineGetBindGroupLayout(Handle, index);

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.RenderPipelineRelease(Handle);
        Handle = null;
    }
}
