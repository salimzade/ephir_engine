using Silk.NET.WebGPU;

namespace Ephir.Graphics;

/// <summary>
/// Records draw commands into one render pass. Dispose it (e.g. with <c>using</c>) to end the pass.
/// </summary>
public readonly unsafe struct RenderPass : IDisposable
{
    readonly GraphicsDevice _device;
    readonly RenderPassEncoder* _encoder;

    /// <summary>
    /// The format of the image drawn into: give it to the pipeline as <see cref="RenderPipelineSettings.TargetFormat"/>.
    /// It isn't always the window's: a scene with post-processing is drawn in <see cref="GraphicsDevice.HdrFormat"/>.
    /// </summary>
    public TextureFormat ColorFormat { get; }

    internal RenderPass(GraphicsDevice device, RenderPassEncoder* encoder, TextureFormat colorFormat)
    {
        ColorFormat = colorFormat;
        _device = device;
        _encoder = encoder;
    }

    public void SetPipeline(RenderPipeline pipeline) =>
        _device.Api.RenderPassEncoderSetPipeline(_encoder, pipeline.Handle);

    public void SetBindGroup(uint index, BindGroup group) =>
        _device.Api.RenderPassEncoderSetBindGroup(_encoder, index, group.Handle, 0, null);

    public void SetVertexBuffer(uint slot, GpuBuffer buffer, ulong offset = 0, ulong? size = null) =>
        _device.Api.RenderPassEncoderSetVertexBuffer(_encoder, slot, buffer.Handle, offset, size ?? buffer.Size - offset);

    public void SetIndexBuffer(GpuBuffer buffer, IndexFormat format, ulong offset = 0, ulong? size = null) =>
        _device.Api.RenderPassEncoderSetIndexBuffer(_encoder, buffer.Handle, format.ToWgpu(), offset, size ?? buffer.Size - offset);

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0)
    {
        _device.Stats.Count(vertexCount / 3, instanceCount);
        _device.Api.RenderPassEncoderDraw(_encoder, vertexCount, instanceCount, firstVertex, firstInstance);
    }

    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int baseVertex = 0, uint firstInstance = 0)
    {
        _device.Stats.Count(indexCount / 3, instanceCount);
        _device.Api.RenderPassEncoderDrawIndexed(_encoder, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
    }

    public void SetScissor(int x, int y, int width, int height) =>
        _device.Api.RenderPassEncoderSetScissorRect(_encoder, (uint)x, (uint)y, (uint)width, (uint)height);

    public void Dispose()
    {
        _device.Api.RenderPassEncoderEnd(_encoder);
        _device.Api.RenderPassEncoderRelease(_encoder);
    }
}
