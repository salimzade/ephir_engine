using Silk.NET.WebGPU;
using WgpuBindGroup = Silk.NET.WebGPU.BindGroup;

namespace Ephir.Graphics;

/// <summary>A set of resources (buffers, textures, samplers) bound to a shader's <c>@group(n)</c>.</summary>
public sealed unsafe class BindGroup : IDisposable
{
    readonly GraphicsDevice _device;
    internal WgpuBindGroup* Handle { get; private set; }

    BindGroup(GraphicsDevice device, WgpuBindGroup* handle)
    {
        _device = device;
        Handle = handle;
    }

    /// <summary>Binds a single uniform buffer at <c>@group(group) @binding(binding)</c> of the pipeline.</summary>
    public static BindGroup ForUniform<T>(GraphicsDevice device, RenderPipeline pipeline, UniformBuffer<T> buffer,
        uint group = 0, uint binding = 0) where T : unmanaged
    {
        var layout = pipeline.GetBindGroupLayout(group);
        var entry = new BindGroupEntry { Binding = binding, Buffer = buffer.Handle, Offset = 0, Size = buffer.Size };
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
        var handle = device.Api.DeviceCreateBindGroup(device.Device, &desc);
        device.Api.BindGroupLayoutRelease(layout);
        return new BindGroup(device, handle);
    }

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.BindGroupRelease(Handle);
        Handle = null;
    }
}
