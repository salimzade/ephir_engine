using Ephir.Platform;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace Ephir.Graphics;

/// <summary>
/// Owns the WebGPU instance, adapter, device, queue and the window surface.
/// WebGPU (wgpu-native) runs on Vulkan, Metal or Direct3D 12 depending on the OS.
/// </summary>
public sealed unsafe class GraphicsDevice : IDisposable
{
    public WebGPU Api { get; }

    internal Instance* Instance { get; }
    internal Adapter* Adapter { get; private set; }
    internal Device* Device { get; private set; }
    internal Queue* Queue { get; }
    internal Surface* Surface { get; }

    /// <summary>Pixel format of the window's back buffer (pipelines that draw to the screen must match it).</summary>
    public TextureFormat SurfaceFormat { get; }
    public PresentMode PresentMode { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public float AspectRatio => Height == 0 ? 1f : (float)Width / Height;
    public string AdapterName { get; private set; } = "unknown";

    /// <summary>For images with light brighter than white (1), such as a scene before its post-processing.</summary>
    public const TextureFormat HdrFormat = TextureFormat.Rgba16float;

    /// <summary>Format of the depth buffer every screen pass uses.</summary>
    public const TextureFormat DepthFormat = TextureFormat.Depth24Plus;
    internal TextureView* DepthView { get; private set; }
    Texture* _depthTexture;

    /// <summary>Total GPU validation errors so far. Used to detect failed resource creation.</summary>
    public int ErrorCount => _errorCount;

    /// <summary>What the last whole frame drew: draw calls and triangles, in every pass (shadows too).</summary>
    public RenderStats Stats { get; } = new();

    /// <summary>The message of the latest GPU validation error, e.g. why a shader didn't compile.</summary>
    public string? LastError { get; private set; }

    readonly PfnErrorCallback _errorCallback; // kept in a field so the GC never frees it
    readonly Frame _frame;
    int _errorCount;
    bool _surfaceNeedsConfigure;
    bool _canCapture;

    /// <summary>
    /// Lets frames be read back with <see cref="Frame.Capture"/> (screenshots). Off by default: it reconfigures the
    /// swap chain so it can be copied from.
    /// </summary>
    public bool CanCapture
    {
        get => _canCapture;
        set
        {
            if (_canCapture == value) return;
            _canCapture = value;
            _surfaceNeedsConfigure = true;
        }
    }

    public GraphicsDevice(EphirWindow window)
    {
        Api = WebGPU.GetApi();

        var instanceDesc = new InstanceDescriptor();
        Instance = Api.CreateInstance(&instanceDesc);
        if (Instance is null) throw new InvalidOperationException("WebGPU: failed to create instance.");

        Surface = WebGPUSurface.CreateWebGPUSurface(window.NativeSource, Api, Instance);
        if (Surface is null) throw new InvalidOperationException("WebGPU: failed to create window surface.");

        RequestAdapter();
        RequestDevice();

        _errorCallback = new PfnErrorCallback(OnUncapturedError);
        Api.DeviceSetUncapturedErrorCallback(Device, _errorCallback, null);
        Queue = Api.DeviceGetQueue(Device);

        SurfaceCapabilities caps = default;
        Api.SurfaceGetCapabilities(Surface, Adapter, &caps);
        SurfaceFormat = PickFormat(caps);
        PresentMode = PickPresentMode(caps, window.Settings.VSync);

        var (w, h) = window.FramebufferSize;
        Configure(w, h);
        window.Resized += (nw, nh) => Configure(nw, nh);

        _frame = new Frame(this);
        Log.Info($"Graphics: {AdapterName}, format {SurfaceFormat}, present {PresentMode}");
    }

    void RequestAdapter()
    {
        var options = new RequestAdapterOptions
        {
            CompatibleSurface = Surface,
            PowerPreference = PowerPreference.HighPerformance,
        };
        nint result = 0;
        string? error = null;
        var callback = new PfnRequestAdapterCallback((status, adapter, message, _) =>
        {
            if (status == RequestAdapterStatus.Success) result = (nint)adapter;
            else error = $"{status}: {SilkMarshal.PtrToString((nint)message)}";
        });
        // wgpu-native resolves this request synchronously.
        Api.InstanceRequestAdapter(Instance, &options, callback, null);
        if (result == 0) throw new InvalidOperationException($"WebGPU: no suitable GPU adapter ({error}).");
        Adapter = (Adapter*)result;

        AdapterProperties props = default;
        Api.AdapterGetProperties(Adapter, &props);
        AdapterName = $"{SilkMarshal.PtrToString((nint)props.Name)} ({props.BackendType})";
    }

    /// <summary>The GPU reads block-compressed (BC1–BC7) textures. True on nearly every desktop GPU.</summary>
    public bool SupportsBlockCompression { get; private set; }

    /// <summary>The longest side a texture can have on this GPU: at least 8192.</summary>
    public int MaxTextureSize { get; private set; } = 8192;

    void RequestDevice()
    {
        // WebGPU gives every device the same modest limits unless more is asked for. Big scans need bigger buffers and textures.
        SupportedLimits supported = default;
        RequiredLimits required = default;
        bool known = (bool)Api.AdapterGetLimits(Adapter, &supported);
        if (known)
        {
            required.Limits = supported.Limits;
            MaxTextureSize = (int)supported.Limits.MaxTextureDimension2D;
        }
        var label = SilkMarshal.StringToPtr("Ephir Device");
        SupportsBlockCompression = Api.AdapterHasFeature(Adapter, FeatureName.TextureCompressionBC);
        var features = stackalloc FeatureName[1];
        features[0] = FeatureName.TextureCompressionBC;
        var desc = new DeviceDescriptor
        {
            Label = (byte*)label,
            RequiredFeatureCount = SupportsBlockCompression ? 1u : 0u,
            RequiredFeatures = features,
            RequiredLimits = known ? &required : null,
        };
        nint result = 0;
        string? error = null;
        var callback = new PfnRequestDeviceCallback((status, device, message, _) =>
        {
            if (status == RequestDeviceStatus.Success) result = (nint)device;
            else error = $"{status}: {SilkMarshal.PtrToString((nint)message)}";
        });
        Api.AdapterRequestDevice(Adapter, &desc, callback, null);
        SilkMarshal.Free(label);
        if (result == 0) throw new InvalidOperationException($"WebGPU: failed to create device ({error}).");
        Device = (Device*)result;
    }

    void OnUncapturedError(ErrorType type, byte* message, void* userData)
    {
        LastError = SilkMarshal.PtrToString((nint)message, NativeStringEncoding.UTF8);
        Interlocked.Increment(ref _errorCount);
        Log.Error($"GPU {type}: {LastError}");
    }

    static TextureFormat PickFormat(SurfaceCapabilities caps)
    {
        // Prefer an sRGB format so colors written by shaders are gamma-correct.
        for (nuint i = 0; i < caps.FormatCount; i++)
        {
            var f = caps.Formats[i];
            if (f is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb) return f;
        }
        return caps.FormatCount > 0 ? caps.Formats[0] : TextureFormat.Bgra8UnormSrgb;
    }

    static PresentMode PickPresentMode(SurfaceCapabilities caps, bool vsync)
    {
        if (vsync) return PresentMode.Fifo; // always supported
        for (nuint i = 0; i < caps.PresentModeCount; i++)
            if (caps.PresentModes[i] is PresentMode.Mailbox) return PresentMode.Mailbox;
        for (nuint i = 0; i < caps.PresentModeCount; i++)
            if (caps.PresentModes[i] is PresentMode.Immediate) return PresentMode.Immediate;
        return PresentMode.Fifo;
    }

    /// <summary>(Re)configures the swap chain. Ignored while the window is minimized.</summary>
    public void Configure(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        Width = width;
        Height = height;
        var config = new SurfaceConfiguration
        {
            Device = Device,
            Format = SurfaceFormat,
            Usage = TextureUsage.RenderAttachment | (CanCapture ? TextureUsage.CopySrc : TextureUsage.None),
            AlphaMode = CompositeAlphaMode.Auto,
            Width = (uint)width,
            Height = (uint)height,
            PresentMode = PresentMode,
        };
        Api.SurfaceConfigure(Surface, &config);
        CreateDepthBuffer(width, height);
        _surfaceNeedsConfigure = false;
    }

    void CreateDepthBuffer(int width, int height)
    {
        if (DepthView is not null) Api.TextureViewRelease(DepthView);
        if (_depthTexture is not null) Api.TextureRelease(_depthTexture);
        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)width, (uint)height, 1),
            Format = DepthFormat,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _depthTexture = Api.DeviceCreateTexture(Device, &desc);
        DepthView = Api.TextureCreateView(_depthTexture, null);
    }

    /// <summary>
    /// Acquires the next back buffer and starts recording commands.
    /// Returns false when there is nothing to draw to (minimized, or the surface was just recreated).
    /// </summary>
    public bool TryBeginFrame(out Frame frame)
    {
        Stats.NextFrame();
        frame = _frame;
        if (Width == 0 || Height == 0) return false;
        if (_surfaceNeedsConfigure) Configure(Width, Height);
        return _frame.Begin();
    }

    /// <summary>Submits the recorded commands and shows the frame.</summary>
    public void EndFrame() => _frame.End();

    internal void RequestReconfigure() => _surfaceNeedsConfigure = true;

    public void Dispose()
    {
        if (DepthView is not null) Api.TextureViewRelease(DepthView);
        if (_depthTexture is not null) Api.TextureRelease(_depthTexture);
        if (Queue is not null) Api.QueueRelease(Queue);
        // Releasing the device waits for the GPU. Right after a present, with another window covering this one, Intel's
        // Vulkan driver for Windows can deadlock there (its present thread needs a lock the wait holds), and the game
        // never quits. The process is about to end, which frees everything anyway.
        if (OperatingSystem.IsWindows()) return;
        if (Device is not null) Api.DeviceRelease(Device);
        if (Adapter is not null) Api.AdapterRelease(Adapter);
        if (Surface is not null) Api.SurfaceRelease(Surface);
        if (Instance is not null) Api.InstanceRelease(Instance);
        // Api.Dispose() would unload the wgpu library while the window it hooked into is still open: on Windows, closing
        // that window then calls into the missing code and the process crashes. It stays loaded until the process ends.
    }
}
