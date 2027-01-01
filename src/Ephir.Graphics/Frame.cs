using Silk.NET.WebGPU;
using Silk.NET.WebGPU.Extensions.WGPU;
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
    RenderTarget? _target;

    /// <summary>Increases by one every rendered frame.</summary>
    public long Index { get; private set; }
    /// <summary>Where <see cref="BeginPass"/> draws: an offscreen target, or null for the window.</summary>
    public RenderTarget? Target => _target;
    /// <summary>Size of the current target in pixels.</summary>
    public int Width => _target?.Width ?? _device.Width;
    public float AspectRatio => Height == 0 ? 1f : (float)Width / Height;
    public int Height => _target?.Height ?? _device.Height;

    /// <summary>The format of the current target's image. See <see cref="RenderPass.ColorFormat"/>.</summary>
    public TextureFormat ColorFormat => _target?.Color.GpuFormat ?? _device.SurfaceFormat;

    internal TextureView* DepthView => _target is null ? _device.DepthView : _target.DepthView;

    /// <summary>Identifies the current depth buffer: bind groups made with <see cref="BindingEntry.Depth"/> last until it changes.</summary>
    public nint DepthBufferId => (nint)DepthView;

    /// <summary>
    /// Redirects following passes into <paramref name="target"/> (null = the window).
    /// Game code calling <see cref="BeginPass"/> needs no changes; this is how the editor shows the game in a panel.
    /// </summary>
    public void SetTarget(RenderTarget? target) => _target = target;

    internal Frame(GraphicsDevice device) => _device = device;

    Action<int, int, byte[]>? _capture;

    /// <summary>
    /// Reads this frame back once it's finished: <paramref name="done"/> gets the width, height and RGBA8 pixels
    /// (for screenshots). Does nothing when <see cref="GraphicsDevice.CanCapture"/> is false.
    /// </summary>
    public void Capture(Action<int, int, byte[]> done) => _capture = done;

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
        Index++;
        _target = null;
        return true;
    }

    /// <summary>
    /// Opens a render pass that draws into the back buffer.
    /// Pass a color to clear first, or null to keep what is already there.
    /// The depth buffer is cleared too unless <paramref name="clearDepth"/> is false.
    /// With <paramref name="readDepth"/> it is kept and can't be written, so shaders may read it
    /// (see <see cref="BindingEntry.Depth"/>); depth testing still works.
    /// </summary>
    public RenderPass BeginPass(Color? clear = null, bool clearDepth = true, bool readDepth = false)
    {
        var c = clear ?? Color.Black;
        var attachment = new RenderPassColorAttachment
        {
            View = _target is null ? _view : _target.Color.View,
            DepthSlice = uint.MaxValue, // WGPU_DEPTH_SLICE_UNDEFINED: required for 2D targets
            LoadOp = clear.HasValue ? LoadOp.Clear : LoadOp.Load,
            StoreOp = StoreOp.Store,
            ClearValue = new WgpuColor(c.R, c.G, c.B, c.A),
        };
        var depth = new RenderPassDepthStencilAttachment
        {
            View = DepthView,
            DepthReadOnly = readDepth,
            DepthLoadOp = readDepth ? LoadOp.Undefined : clearDepth ? LoadOp.Clear : LoadOp.Load,
            DepthStoreOp = readDepth ? StoreOp.Undefined : StoreOp.Store,
            DepthClearValue = 1f,
            StencilLoadOp = LoadOp.Undefined, // depth-only format: no stencil aspect
            StencilStoreOp = StoreOp.Undefined,
        };
        var desc = new RenderPassDescriptor
        {
            ColorAttachmentCount = 1,
            ColorAttachments = &attachment,
            DepthStencilAttachment = &depth,
        };
        var pass = _device.Api.CommandEncoderBeginRenderPass(_encoder, &desc);
        return new RenderPass(_device, pass, ColorFormat);
    }

    /// <summary>
    /// Opens a pass without a depth buffer that replaces a whole image, starting from black: <paramref name="image"/>, or
    /// the current target (null). Pipelines for it have <see cref="RenderPipelineSettings.DepthBuffer"/> off.
    /// With <paramref name="keep"/> what is already there stays.
    /// </summary>
    public RenderPass BeginImagePass(Texture2D? image = null, bool keep = false)
    {
        var attachment = new RenderPassColorAttachment
        {
            View = image is not null ? image.View : _target is null ? _view : _target.Color.View,
            DepthSlice = uint.MaxValue,
            LoadOp = keep ? LoadOp.Load : LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new WgpuColor(0, 0, 0, 1),
        };
        var desc = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        return new RenderPass(_device, _device.Api.CommandEncoderBeginRenderPass(_encoder, &desc), image?.GpuFormat ?? ColorFormat);
    }

    /// <summary>
    /// Opens a pass without a depth buffer that replaces one level of one face, counted through all cubes of
    /// <paramref name="cubes"/>, six for each. Shaders can't read that level of that face in the same pass.
    /// </summary>
    public RenderPass BeginFacePass(CubeTextureArray cubes, int face, int level)
    {
        var attachment = new RenderPassColorAttachment
        {
            View = cubes.Face(face, level),
            DepthSlice = uint.MaxValue,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new WgpuColor(0, 0, 0, 1),
        };
        var desc = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        return new RenderPass(_device, _device.Api.CommandEncoderBeginRenderPass(_encoder, &desc), GraphicsDevice.HdrFormat);
    }

    /// <summary>
    /// Hands everything drawn so far to the GPU, between passes. What is written into buffers afterwards counts only for
    /// what is drawn afterwards: without this, all draws of a frame see what was written last.
    /// </summary>
    public void Flush()
    {
        Submit();
        var encoderDesc = new CommandEncoderDescriptor();
        _encoder = _device.Api.DeviceCreateCommandEncoder(_device.Device, &encoderDesc);
    }

    void Submit()
    {
        var api = _device.Api;
        var desc = new CommandBufferDescriptor();
        var commands = api.CommandEncoderFinish(_encoder, &desc);
        api.QueueSubmit(_device.Queue, 1, &commands);
        api.CommandBufferRelease(commands);
        api.CommandEncoderRelease(_encoder);
        _encoder = null;
    }

    /// <summary>
    /// Opens a pass that draws only depth into one layer, which is cleared first. Pipelines for it have
    /// <see cref="RenderPipelineSettings.DepthOnly"/>. Shaders can't read the array in the same pass.
    /// </summary>
    public RenderPass BeginDepthPass(DepthTextureArray target, int layer)
    {
        var depth = new RenderPassDepthStencilAttachment
        {
            View = target.Layer(layer),
            DepthLoadOp = LoadOp.Clear,
            DepthStoreOp = StoreOp.Store,
            DepthClearValue = 1f,
            StencilLoadOp = LoadOp.Undefined,
            StencilStoreOp = StoreOp.Undefined,
        };
        var desc = new RenderPassDescriptor { DepthStencilAttachment = &depth };
        return new RenderPass(_device, _device.Api.CommandEncoderBeginRenderPass(_encoder, &desc), TextureFormat.Undefined);
    }

    internal void End()
    {
        var api = _device.Api;
        Silk.NET.WebGPU.Buffer* readback = null;
        uint w = (uint)_device.Width, h = (uint)_device.Height, rowBytes = (w * 4 + 255) / 256 * 256;
        var capture = _capture;
        _capture = null;
        if (capture is not null && _device.CanCapture && w > 0 && h > 0)
        {
            var desc = new BufferDescriptor { Size = rowBytes * h, Usage = BufferUsage.MapRead | BufferUsage.CopyDst };
            readback = api.DeviceCreateBuffer(_device.Device, &desc);
            var src = new ImageCopyTexture { Texture = _texture, Aspect = TextureAspect.All };
            var dst = new ImageCopyBuffer { Buffer = readback, Layout = new TextureDataLayout { BytesPerRow = rowBytes, RowsPerImage = h } };
            var size = new Extent3D(w, h, 1);
            api.CommandEncoderCopyTextureToBuffer(_encoder, &src, &dst, &size);
        }

        Submit();
        if (readback is not null) ReadBack(readback, w, h, rowBytes, capture!);
        api.SurfacePresent(_device.Surface);

        api.TextureViewRelease(_view);
        api.TextureRelease(_texture);
        _view = null;
        _texture = null;
    }

    void ReadBack(Silk.NET.WebGPU.Buffer* buffer, uint w, uint h, uint rowBytes, Action<int, int, byte[]> done)
    {
        var api = _device.Api;
        bool mapped = false;
        var callback = new PfnBufferMapCallback((status, _) => mapped = status == BufferMapAsyncStatus.Success);
        api.BufferMapAsync(buffer, MapMode.Read, 0, rowBytes * h, callback, null);
        if (api.TryGetDeviceExtension<Wgpu>(_device.Device, out var wgpu)) wgpu.DevicePoll(_device.Device, true, (WrappedSubmissionIndex*)null);
        if (mapped)
        {
            var src = (byte*)api.BufferGetConstMappedRange(buffer, 0, rowBytes * h);
            var rgba = new byte[w * h * 4];
            bool bgra = _device.SurfaceFormat is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb;
            for (uint y = 0; y < h; y++)
            for (uint x = 0; x < w; x++)
            {
                byte* p = src + y * rowBytes + x * 4;
                uint o = (y * w + x) * 4;
                rgba[o] = bgra ? p[2] : p[0];
                rgba[o + 1] = p[1];
                rgba[o + 2] = bgra ? p[0] : p[2];
                rgba[o + 3] = 255;
            }
            api.BufferUnmap(buffer);
            done((int)w, (int)h, rgba);
        }
        else Log.Warn("Frame capture failed: the readback buffer could not be mapped.");
        api.BufferDestroy(buffer);
        api.BufferRelease(buffer);
        GC.KeepAlive(callback);
    }
}
