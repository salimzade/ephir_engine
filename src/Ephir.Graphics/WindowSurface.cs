using Silk.NET.Core.Contexts;
using Silk.NET.WebGPU;
using WgpuColor = Silk.NET.WebGPU.Color;

namespace Ephir.Graphics;

/// <summary>
/// The back buffer of one more window, drawn with the same device as the game's (so textures and pipelines are
/// shared). Each <see cref="Draw"/> is a frame of its own: acquire, one pass, submit, present.
/// </summary>
public sealed unsafe class WindowSurface : IDisposable
{
    readonly GraphicsDevice _device;
    readonly Surface* _surface;
    readonly PresentMode _presentMode;
    Texture* _depthTexture;
    TextureView* _depthView;
    bool _needsConfigure = true;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public WindowSurface(GraphicsDevice device, INativeWindowSource window, int width, int height)
    {
        _device = device;
        var api = device.Api;
        _surface = WebGPUSurface.CreateWebGPUSurface(window, api, device.Instance);
        if (_surface is null) throw new InvalidOperationException("WebGPU: failed to create a surface for the window.");

        SurfaceCapabilities caps = default;
        api.SurfaceGetCapabilities(_surface, device.Adapter, &caps);
        bool formatOk = false;
        for (nuint i = 0; i < caps.FormatCount; i++) formatOk |= caps.Formats[i] == device.SurfaceFormat;
        if (!formatOk)
        {
            api.SurfaceRelease(_surface);
            throw new InvalidOperationException($"WebGPU: the window can't show {device.SurfaceFormat}.");
        }
        // Never wait for the display here: the game's window already paces the frames, and on Wayland a window that
        // isn't on screen would block a waiting present for good.
        _presentMode = PresentMode.Fifo;
        for (nuint i = 0; i < caps.PresentModeCount; i++)
            if (caps.PresentModes[i] is PresentMode.Mailbox) _presentMode = PresentMode.Mailbox;
        if (_presentMode == PresentMode.Fifo)
            for (nuint i = 0; i < caps.PresentModeCount; i++)
                if (caps.PresentModes[i] is PresentMode.Immediate) _presentMode = PresentMode.Immediate;
        Resize(width, height);
    }

    /// <summary>Takes in a new framebuffer size (applied at the next <see cref="Draw"/>).</summary>
    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        Width = width;
        Height = height;
        _needsConfigure = true;
    }

    void Configure()
    {
        var api = _device.Api;
        var config = new SurfaceConfiguration
        {
            Device = _device.Device,
            Format = _device.SurfaceFormat,
            Usage = TextureUsage.RenderAttachment,
            AlphaMode = CompositeAlphaMode.Auto,
            Width = (uint)Width,
            Height = (uint)Height,
            PresentMode = _presentMode,
        };
        api.SurfaceConfigure(_surface, &config);

        // Every pipeline declares the depth format, so a pass needs a depth buffer even when nothing tests it.
        if (_depthView is not null) api.TextureViewRelease(_depthView);
        if (_depthTexture is not null) api.TextureRelease(_depthTexture);
        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)Width, (uint)Height, 1),
            Format = GraphicsDevice.DepthFormat,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _depthTexture = api.DeviceCreateTexture(_device.Device, &desc);
        _depthView = api.TextureCreateView(_depthTexture, null);
        _needsConfigure = false;
    }

    /// <summary>Clears the window, lets <paramref name="draw"/> record one pass and shows it. False when nothing was drawn.</summary>
    public bool Draw(Color clear, Action<RenderPass> draw)
    {
        if (Width <= 0 || Height <= 0) return false;
        if (_needsConfigure) Configure();
        var api = _device.Api;

        SurfaceTexture surfaceTexture;
        api.SurfaceGetCurrentTexture(_surface, &surfaceTexture);
        if (surfaceTexture.Status != SurfaceGetCurrentTextureStatus.Success)
        {
            if (surfaceTexture.Texture is not null) api.TextureRelease(surfaceTexture.Texture);
            _needsConfigure = true;
            return false;
        }
        if (surfaceTexture.Suboptimal) _needsConfigure = true;

        var view = api.TextureCreateView(surfaceTexture.Texture, null);
        var encoderDesc = new CommandEncoderDescriptor();
        var encoder = api.DeviceCreateCommandEncoder(_device.Device, &encoderDesc);
        var color = new RenderPassColorAttachment
        {
            View = view,
            DepthSlice = uint.MaxValue,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new WgpuColor(clear.R, clear.G, clear.B, clear.A),
        };
        var depth = new RenderPassDepthStencilAttachment
        {
            View = _depthView,
            DepthLoadOp = LoadOp.Clear,
            DepthStoreOp = StoreOp.Discard,
            DepthClearValue = 1f,
            StencilLoadOp = LoadOp.Undefined,
            StencilStoreOp = StoreOp.Undefined,
        };
        var passDesc = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &color, DepthStencilAttachment = &depth };
        using (var pass = new RenderPass(_device, api.CommandEncoderBeginRenderPass(encoder, &passDesc), _device.SurfaceFormat)) draw(pass);

        var bufferDesc = new CommandBufferDescriptor();
        var commands = api.CommandEncoderFinish(encoder, &bufferDesc);
        api.QueueSubmit(_device.Queue, 1, &commands);
        api.SurfacePresent(_surface);
        api.CommandBufferRelease(commands);
        api.CommandEncoderRelease(encoder);
        api.TextureViewRelease(view);
        api.TextureRelease(surfaceTexture.Texture);
        return true;
    }

    public void Dispose()
    {
        var api = _device.Api;
        if (_depthView is not null) api.TextureViewRelease(_depthView);
        if (_depthTexture is not null) api.TextureRelease(_depthTexture);
        api.SurfaceRelease(_surface);
    }
}
