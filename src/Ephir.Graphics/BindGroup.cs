using Silk.NET.WebGPU;
using WgpuBindGroup = Silk.NET.WebGPU.BindGroup;

namespace Ephir.Graphics;

/// <summary>One resource for a bind group: a buffer, a texture or a sampler at a <c>@binding</c> slot.</summary>
public readonly unsafe struct BindingEntry
{
    internal readonly BindGroupEntry Entry;

    BindingEntry(BindGroupEntry entry) => Entry = entry;

    public static BindingEntry Uniform<T>(uint binding, UniformBuffer<T> buffer) where T : unmanaged =>
        new(new BindGroupEntry { Binding = binding, Buffer = buffer.Handle, Offset = 0, Size = buffer.Size });

    public static BindingEntry Buffer(uint binding, GpuBuffer buffer) =>
        new(new BindGroupEntry { Binding = binding, Buffer = buffer.Handle, Offset = 0, Size = buffer.Size });

    public static BindingEntry Texture(uint binding, Texture2D texture) =>
        new(new BindGroupEntry { Binding = binding, TextureView = texture.View });

    /// <summary>The frame's current depth buffer as a <c>texture_depth_2d</c>, for passes opened with <c>readDepth</c>.</summary>
    public static BindingEntry Depth(uint binding, Frame frame) =>
        new(new BindGroupEntry { Binding = binding, TextureView = frame.DepthView });

    /// <summary>A target's depth buffer as a <c>texture_depth_2d</c>, for passes that don't draw into that target.</summary>
    public static BindingEntry Depth(uint binding, RenderTarget target) =>
        new(new BindGroupEntry { Binding = binding, TextureView = target.DepthView });

    /// <summary>All layers, as a <c>texture_depth_2d_array</c>.</summary>
    public static BindingEntry DepthArray(uint binding, DepthTextureArray array) =>
        new(new BindGroupEntry { Binding = binding, TextureView = array.View });

    /// <summary>All of them with all levels, as a <c>texture_cube_array</c>.</summary>
    public static BindingEntry CubeArray(uint binding, CubeTextureArray cubes) =>
        new(new BindGroupEntry { Binding = binding, TextureView = cubes.View });

    /// <summary>All images, as a <c>texture_2d_array</c>.</summary>
    public static BindingEntry TextureArray(uint binding, LightTextureArray array) =>
        new(new BindGroupEntry { Binding = binding, TextureView = array.View });

    /// <summary>One level of one face, as a <c>texture_2d</c>. Faces are counted through all cubes, six for each.</summary>
    public static BindingEntry Face(uint binding, CubeTextureArray cubes, int face, int level) =>
        new(new BindGroupEntry { Binding = binding, TextureView = cubes.Face(face, level) });

    /// <summary>Smooth inside and between the levels.</summary>
    public static BindingEntry Sampler(uint binding, CubeTextureArray cubes) =>
        new(new BindGroupEntry { Binding = binding, Sampler = cubes.Sampler });

    /// <summary>A <c>sampler_comparison</c> for depth arrays.</summary>
    public static BindingEntry ComparisonSampler(uint binding, DepthTextureArray array) =>
        new(new BindGroupEntry { Binding = binding, Sampler = array.Sampler });

    /// <summary>Smooth and repeating, whatever the texture's own settings are.</summary>
    public static BindingEntry SmoothSampler(uint binding, Texture2D texture) =>
        new(new BindGroupEntry { Binding = binding, Sampler = texture.SmoothSampler });

    public static BindingEntry Sampler(uint binding, Texture2D texture) =>
        new(new BindGroupEntry { Binding = binding, Sampler = texture.Sampler });
}

/// <summary>A set of resources (buffers, textures, samplers) bound to a shader's <c>@group(n)</c>.</summary>
/// <remarks>
/// Pipelines use layouts inferred from their shader, so a bind group works only with the pipeline it was created for.
/// </remarks>
public sealed unsafe class BindGroup : IDisposable
{
    readonly GraphicsDevice _device;
    internal WgpuBindGroup* Handle { get; private set; }

    BindGroup(GraphicsDevice device, WgpuBindGroup* handle)
    {
        _device = device;
        Handle = handle;
    }

    /// <summary>Creates a bind group for <c>@group(group)</c> of <paramref name="pipeline"/>.</summary>
    public static BindGroup Create(GraphicsDevice device, RenderPipeline pipeline, uint group, params ReadOnlySpan<BindingEntry> entries)
    {
        var layout = pipeline.GetBindGroupLayout(group);
        var native = stackalloc BindGroupEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++) native[i] = entries[i].Entry;
        var desc = new BindGroupDescriptor { Layout = layout, EntryCount = (nuint)entries.Length, Entries = native };
        var handle = device.Api.DeviceCreateBindGroup(device.Device, &desc);
        device.Api.BindGroupLayoutRelease(layout);
        return new BindGroup(device, handle);
    }

    /// <summary>Shortcut: a single uniform buffer at <c>@group(group) @binding(binding)</c>.</summary>
    public static BindGroup ForUniform<T>(GraphicsDevice device, RenderPipeline pipeline, UniformBuffer<T> buffer,
        uint group = 0, uint binding = 0) where T : unmanaged =>
        Create(device, pipeline, group, BindingEntry.Uniform(binding, buffer));

    /// <summary>Shortcut: a texture at <c>binding</c> and its sampler at <c>binding + 1</c>.</summary>
    public static BindGroup ForTexture(GraphicsDevice device, RenderPipeline pipeline, Texture2D texture,
        uint group, uint binding = 0) =>
        Create(device, pipeline, group, BindingEntry.Texture(binding, texture), BindingEntry.Sampler(binding + 1, texture));

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.BindGroupRelease(Handle);
        Handle = null;
    }
}
