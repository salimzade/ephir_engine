using Silk.NET.WebGPU;
using WgpuTexture = Silk.NET.WebGPU.Texture;

namespace Ephir.Graphics;

/// <summary>
/// Square depth images of one size that shaders read as a <c>texture_depth_2d_array</c>: shadow maps. Draw into a layer
/// with <see cref="Frame.BeginDepthPass"/>; compare with <see cref="BindingEntry.ComparisonSampler"/>.
/// </summary>
public sealed unsafe class DepthTextureArray : IDisposable
{
    /// <summary>The format that pipelines with <see cref="RenderPipelineSettings.DepthOnly"/> draw into.</summary>
    internal const TextureFormat Format = TextureFormat.Depth32float;

    readonly GraphicsDevice _device;
    WgpuTexture* _texture;
    readonly nint[] _layers;
    internal TextureView* View { get; private set; }
    /// <summary>Gives the lit share of the four nearest texels, smoothly in between.</summary>
    internal Sampler* Sampler { get; private set; }

    /// <summary>Width and height of a layer in pixels.</summary>
    public int Size { get; }
    public int Layers => _layers.Length;

    public DepthTextureArray(GraphicsDevice device, int size, int layers)
    {
        _device = device;
        Size = size;
        _layers = new nint[layers];
        var api = device.Api;
        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)size, (uint)size, (uint)layers),
            Format = Format,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _texture = api.DeviceCreateTexture(device.Device, &desc);
        View = CreateView(TextureViewDimension.Dimension2DArray, 0, layers);
        for (int i = 0; i < layers; i++) _layers[i] = (nint)CreateView(TextureViewDimension.Dimension2D, i, 1);
        var sampler = new SamplerDescriptor
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Nearest,
            LodMaxClamp = 32,
            Compare = CompareFunction.LessEqual,
            MaxAnisotropy = 1,
        };
        Sampler = api.DeviceCreateSampler(device.Device, &sampler);
    }

    TextureView* CreateView(TextureViewDimension dimension, int first, int count)
    {
        var desc = new TextureViewDescriptor
        {
            Format = Format,
            Dimension = dimension,
            MipLevelCount = 1,
            BaseArrayLayer = (uint)first,
            ArrayLayerCount = (uint)count,
            Aspect = TextureAspect.DepthOnly,
        };
        return _device.Api.TextureCreateView(_texture, &desc);
    }

    internal TextureView* Layer(int index) => (TextureView*)_layers[index];

    public void Dispose()
    {
        if (_texture is null) return;
        var api = _device.Api;
        foreach (var view in _layers) api.TextureViewRelease((TextureView*)view);
        api.TextureViewRelease(View);
        api.SamplerRelease(Sampler);
        api.TextureRelease(_texture);
        _texture = null;
    }
}
