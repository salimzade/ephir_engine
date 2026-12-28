using Silk.NET.WebGPU;
using WgpuColor = Silk.NET.WebGPU.Color;

namespace Ephir.Graphics;

/// <summary>
/// One frame of rendering: the acquired back buffer plus a command encoder.
/// Get it from <see cref="GraphicsDevice.TryBeginFrame"/> and open render passes on it.
/// </summary>
public sealed unsafe class Frame
{
    readonly GraphicsDevice _device;
    Texture* _texture;
    TextureView* _view;
    CommandEncoder* _encoder;

    public int Width => _device.Width;
    public int Height => _device.Height;

    internal Frame(GraphicsDevice device) => _device = device;

    internal bool Begin()
    {
        var api = _device.Api;
        SurfaceTexture surfaceTexture;
        api.SurfaceGetCurrentTexture(_device.Surface, &surfaceTexture);

        switch (surfaceTexture.Status)
        {
            case SurfaceGetCurrentTextureStatus.Success:
                break;
            case SurfaceGetCurrentTextureStatus.Timeout:
            case SurfaceGetCurrentTextureStatus.Outdated:
            case SurfaceGetCurrentTextureStatus.Lost:
                if (surfaceTexture.Texture is not null) api.TextureRelease(surfaceTexture.Texture);
                _device.RequestReconfigure();
                return false;
            default:
                throw new InvalidOperationException($"WebGPU: cannot acquire back buffer ({surfaceTexture.Status}).");
        }
        if (surfaceTexture.Suboptimal) _device.RequestReconfigure();

        _texture = surfaceTexture.Texture;
        _view = api.TextureCreateView(_texture, null);
        var encoderDesc = new CommandEncoderDescriptor();
        _encoder = api.DeviceCreateCommandEncoder(_device.Device, &encoderDesc);
        return true;
    }

    /// <summary>
    /// Opens a render pass that draws into the back buffer.
    /// Pass a color to clear first, or null to keep what is already there.
    /// </summary>
    public RenderPass BeginPass(Color? clear = null)
    {
        var c = clear ?? Color.Black;
        var attachment = new RenderPassColorAttachment
        {
            View = _view,
            DepthSlice = uint.MaxValue, // WGPU_DEPTH_SLICE_UNDEFINED: required for 2D targets
            LoadOp = clear.HasValue ? LoadOp.Clear : LoadOp.Load,
            StoreOp = StoreOp.Store,
            ClearValue = new WgpuColor(c.R, c.G, c.B, c.A),
        };
        var desc = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &attachment,
        };
        var pass = _device.Api.CommandEncoderBeginRenderPass(_encoder, &desc);
        return new RenderPass(_device, pass);
    }

    internal void End()
    {
        var api = _device.Api;
        var bufferDesc = new CommandBufferDescriptor();
        var commands = api.CommandEncoderFinish(_encoder, &bufferDesc);
        api.QueueSubmit(_device.Queue, 1, &commands);
        api.SurfacePresent(_device.Surface);

        api.CommandBufferRelease(commands);
        api.CommandEncoderRelease(_encoder);
        api.TextureViewRelease(_view);
        api.TextureRelease(_texture);
        _encoder = null;
        _view = null;
        _texture = null;
    }
}
