using Silk.NET.WebGPU;

namespace Ephir.Graphics;

/// <summary>
/// Records draw commands into one render pass. Dispose it (e.g. with <c>using</c>) to end the pass.
/// </summary>
public readonly unsafe struct RenderPass : IDisposable
{
    readonly GraphicsDevice _device;
    readonly RenderPassEncoder* _encoder;

    internal RenderPass(GraphicsDevice device, RenderPassEncoder* encoder)
    {
        _device = device;
        _encoder = encoder;
    }

    public void SetPipeline(RenderPipeline pipeline) =>
        _device.Api.RenderPassEncoderSetPipeline(_encoder, pipeline.Handle);

    public void SetBindGroup(uint index, BindGroup group) =>
        _device.Api.RenderPassEncoderSetBindGroup(_encoder, index, group.Handle, 0, null);

    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0) =>
        _device.Api.RenderPassEncoderDraw(_encoder, vertexCount, instanceCount, firstVertex, firstInstance);

    public void Dispose()
    {
        _device.Api.RenderPassEncoderEnd(_encoder);
        _device.Api.RenderPassEncoderRelease(_encoder);
    }
}
