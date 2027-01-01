using Silk.NET.WebGPU;
using WgpuTexture = Silk.NET.WebGPU.Texture;

namespace Ephir.Graphics;

/// <summary>
/// An offscreen image to render into (with its own depth buffer), which can then be sampled like a texture:
/// editor viewports, minimaps, post-processing. It has the window's format, so every pipeline works with it, unless another one is asked for.
/// </summary>
public sealed unsafe class RenderTarget : IDisposable
{
    readonly GraphicsDevice _device;
    WgpuTexture* _depthTexture;

    public Texture2D Color { get; }
    internal TextureView* DepthView { get; private set; }
    public int Width { get; }
    public int Height { get; }

    public RenderTarget(GraphicsDevice device, int width, int height, string name = "render target",
        TextureFormat? format = null)
    {
        _device = device;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Color = Texture2D.CreateRenderable(device, Width, Height, format ?? device.SurfaceFormat, name);

        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)Width, (uint)Height, 1),
            Format = GraphicsDevice.DepthFormat,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _depthTexture = device.Api.DeviceCreateTexture(device.Device, &desc);
        DepthView = device.Api.TextureCreateView(_depthTexture, null);
    }

    public void Dispose()
    {
        if (_depthTexture is null) return;
        _device.Api.TextureViewRelease(DepthView);
        _device.Api.TextureRelease(_depthTexture);
        _depthTexture = null;
        Color.Dispose();
    }
}
