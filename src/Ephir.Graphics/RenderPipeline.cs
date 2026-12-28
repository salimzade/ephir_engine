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
        try
        {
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
            var desc = new RenderPipelineDescriptor
            {
                Label = (byte*)label,
                Layout = null, // "auto" layout: inferred from the shader's bindings
                Vertex = new VertexState { Module = s.Shader.Handle, EntryPoint = (byte*)vsEntry },
                Primitive = new PrimitiveState
                {
                    Topology = s.Topology,
                    StripIndexFormat = IndexFormat.Undefined,
                    FrontFace = FrontFace.Ccw,
                    CullMode = s.Cull,
                },
                Multisample = new MultisampleState { Count = 1, Mask = ~0u },
                Fragment = &fragment,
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
