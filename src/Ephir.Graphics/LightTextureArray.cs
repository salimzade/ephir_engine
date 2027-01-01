using Silk.NET.WebGPU;
using WgpuTexture = Silk.NET.WebGPU.Texture;

namespace Ephir.Graphics;

/// <summary>Images of the same size that hold light in 32 bits for each pixel (rgb9e5), read smoothly as a <c>texture_2d_array</c>.</summary>
public sealed unsafe class LightTextureArray : IDisposable
{
    readonly GraphicsDevice _device;
    WgpuTexture* _texture;
    internal TextureView* View { get; private set; }

    /// <summary>Width and height in pixels.</summary>
    public int Size { get; }
    public int Count { get; }

    /// <param name="pages">The pixels of each image, top row first. There must be one at least.</param>
    public LightTextureArray(GraphicsDevice device, int size, params uint[][] pages)
    {
        _device = device;
        (Size, Count) = (size, pages.Length);
        var api = device.Api;
        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.CopyDst | TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)size, (uint)size, (uint)pages.Length),
            Format = TextureFormat.Rgb9E5Ufloat,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _texture = api.DeviceCreateTexture(device.Device, &desc);
        for (int i = 0; i < pages.Length; i++)
        {
            if (pages[i].Length != size * size) throw new ArgumentException($"Image {i} has {pages[i].Length} pixels instead of {size}².", nameof(pages));
            var target = new ImageCopyTexture { Texture = _texture, Origin = new Origin3D(0, 0, (uint)i), Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { BytesPerRow = (uint)size * 4, RowsPerImage = (uint)size };
            var extent = new Extent3D((uint)size, (uint)size, 1);
            fixed (uint* p = pages[i]) api.QueueWriteTexture(device.Queue, &target, p, (nuint)(pages[i].Length * 4L), &layout, &extent);
        }
        var view = new TextureViewDescriptor
        {
            Format = TextureFormat.Rgb9E5Ufloat,
            Dimension = TextureViewDimension.Dimension2DArray,
            MipLevelCount = 1,
            ArrayLayerCount = (uint)pages.Length,
            Aspect = TextureAspect.All,
        };
        View = api.TextureCreateView(_texture, &view);
    }

    public void Dispose()
    {
        if (_texture is null) return;
        _device.Api.TextureViewRelease(View);
        _device.Api.TextureRelease(_texture);
        _texture = null;
    }
}
