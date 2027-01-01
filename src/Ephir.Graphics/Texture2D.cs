using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using StbImageSharp;
using WgpuTexture = Silk.NET.WebGPU.Texture;

namespace Ephir.Graphics;

public enum TextureFilter
{
    /// <summary>Crisp pixels. The right choice for pixel art.</summary>
    Nearest,
    /// <summary>Smooth interpolation. The right choice for painted or photographic textures.</summary>
    Linear,
}

/// <summary>An RGBA image on the GPU with its own sampler.</summary>
public sealed unsafe class Texture2D : IDisposable
{
    readonly GraphicsDevice _device;
    internal WgpuTexture* Handle { get; private set; }
    internal TextureView* View { get; private set; }
    internal Sampler* Sampler { get; private set; }
    Sampler* _smooth;
    internal Sampler* SmoothSampler => _smooth is null ? _smooth = CreateSampler(_device, TextureFilter.Linear, repeat: true, LevelCount > 1) : _smooth;

    public int Width { get; }
    public int Height { get; }
    /// <summary>Goes up when other pixels are written.</summary>
    public int Version { get; private set; }
    public string Name { get; }

    Texture2D(GraphicsDevice device, int width, int height, string name)
    {
        _device = device;
        Width = width;
        Height = height;
        Name = name;
    }

    /// <summary>Creates a texture from tightly packed RGBA8 pixels (sRGB, top row first).</summary>
    public static Texture2D FromPixels(GraphicsDevice device, int width, int height, ReadOnlySpan<byte> rgba,
        TextureFilter filter = TextureFilter.Nearest, bool repeat = false, string name = "texture")
    {
        if (rgba.Length < width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} bytes of RGBA data, got {rgba.Length}.", nameof(rgba));

        var api = device.Api;
        var tex = new Texture2D(device, width, height, name);
        var label = SilkMarshal.StringToPtr(name);
        try
        {
            var size = new Extent3D((uint)width, (uint)height, 1);
            var desc = new TextureDescriptor
            {
                Label = (byte*)label,
                Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
                Dimension = TextureDimension.Dimension2D,
                Size = size,
                Format = TextureFormat.Rgba8UnormSrgb,
                MipLevelCount = 1,
                SampleCount = 1,
            };
            tex.Handle = api.DeviceCreateTexture(device.Device, &desc);

            var dst = new ImageCopyTexture { Texture = tex.Handle, MipLevel = 0, Aspect = TextureAspect.All };
            var layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(width * 4), RowsPerImage = (uint)height };
            fixed (byte* p = rgba)
                api.QueueWriteTexture(device.Queue, &dst, p, (nuint)(width * height * 4), &layout, &size);

            tex.View = api.TextureCreateView(tex.Handle, null);
            tex.Sampler = CreateSampler(device, filter, repeat);
            return tex;
        }
        finally
        {
            SilkMarshal.Free(label);
        }
    }

    /// <summary>Replaces all pixels of a texture made with <see cref="FromPixels"/> (tightly packed RGBA8, top row first).</summary>
    public void Write(ReadOnlySpan<byte> rgba)
    {
        Version++;
        if (rgba.Length != Width * Height * 4)
            throw new ArgumentException($"Expected {Width * Height * 4} bytes of RGBA data, got {rgba.Length}.", nameof(rgba));
        ObjectDisposedException.ThrowIf(Handle is null, this);
        var size = new Extent3D((uint)Width, (uint)Height, 1);
        var dst = new ImageCopyTexture { Texture = Handle, MipLevel = 0, Aspect = TextureAspect.All };
        var layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(Width * 4), RowsPerImage = (uint)Height };
        fixed (byte* p = rgba)
            _device.Api.QueueWriteTexture(_device.Queue, &dst, p, (nuint)rgba.Length, &layout, &size);
    }

    /// <summary>The format on the GPU, which pipelines that draw into the texture must have.</summary>
    internal TextureFormat GpuFormat { get; private init; } = TextureFormat.Rgba8UnormSrgb;

    /// <summary>A texture that can be rendered into, with <see cref="Frame.BeginImagePass"/>, and sampled smoothly.</summary>
    public static Texture2D CreateRenderable(GraphicsDevice device, int width, int height, TextureFormat format, string name)
    {
        var api = device.Api;
        var tex = new Texture2D(device, width, height, name) { GpuFormat = format };
        var label = SilkMarshal.StringToPtr(name);
        try
        {
            var desc = new TextureDescriptor
            {
                Label = (byte*)label,
                Usage = TextureUsage.TextureBinding | TextureUsage.RenderAttachment,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D((uint)width, (uint)height, 1),
                Format = format,
                MipLevelCount = 1,
                SampleCount = 1,
            };
            tex.Handle = api.DeviceCreateTexture(device.Device, &desc);
            tex.View = api.TextureCreateView(tex.Handle, null);
            tex.Sampler = CreateSampler(device, TextureFilter.Linear, repeat: false);
            return tex;
        }
        finally
        {
            SilkMarshal.Free(label);
        }
    }

    /// <summary>
    /// Creates a texture from an imported one (all of its mip levels, RGBA8 or block-compressed). Compressed data needs
    /// <see cref="GraphicsDevice.SupportsBlockCompression"/>.
    /// </summary>
    /// <param name="linear">The pixels are numbers (normals, roughness), not sRGB colors. RGBA8 only.</param>
    public static Texture2D FromImported(GraphicsDevice device, ImportedTexture image, TextureFilter filter, bool repeat, string name,
        bool linear = false)
    {
        if (image.IsCompressed && linear) throw new ArgumentException("Compressed textures hold sRGB colors.", nameof(linear));
        if (image.IsCompressed && !device.SupportsBlockCompression)
            throw new InvalidOperationException("This GPU can't read block-compressed textures.");
        var api = device.Api;
        var tex = new Texture2D(device, image.Width, image.Height, name) { LevelCount = image.Levels.Length, Format = image.Format };
        var label = SilkMarshal.StringToPtr(name);
        try
        {
            var desc = new TextureDescriptor
            {
                Label = (byte*)label,
                Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D((uint)image.Width, (uint)image.Height, 1),
                Format = image.Format switch
                {
                    TexturePixelFormat.Bc1 => TextureFormat.BC1RgbaUnormSrgb,
                    TexturePixelFormat.Bc3 => TextureFormat.BC3RgbaUnormSrgb,
                    _ => linear ? TextureFormat.Rgba8Unorm : TextureFormat.Rgba8UnormSrgb,
                },
                MipLevelCount = (uint)image.Levels.Length,
                SampleCount = 1,
            };
            tex.Handle = api.DeviceCreateTexture(device.Device, &desc);
            for (int level = 0; level < image.Levels.Length; level++)
            {
                int w = image.LevelWidth(level), h = image.LevelHeight(level);
                var data = image.Levels[level];
                Extent3D size;
                TextureDataLayout layout;
                if (image.IsCompressed)
                {
                    // Whole 4×4 blocks: small levels are padded up to one block.
                    int bw = (w + 3) / 4, bh = (h + 3) / 4, block = image.Format == TexturePixelFormat.Bc1 ? 8 : 16;
                    size = new Extent3D((uint)(bw * 4), (uint)(bh * 4), 1);
                    layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(bw * block), RowsPerImage = (uint)bh };
                }
                else
                {
                    size = new Extent3D((uint)w, (uint)h, 1);
                    layout = new TextureDataLayout { Offset = 0, BytesPerRow = (uint)(w * 4), RowsPerImage = (uint)h };
                }
                var dst = new ImageCopyTexture { Texture = tex.Handle, MipLevel = (uint)level, Aspect = TextureAspect.All };
                fixed (byte* p = data)
                    api.QueueWriteTexture(device.Queue, &dst, p, (nuint)data.Length, &layout, &size);
            }
            tex.View = api.TextureCreateView(tex.Handle, null);
            tex.Sampler = CreateSampler(device, filter, repeat, image.Levels.Length > 1);
            return tex;
        }
        finally
        {
            SilkMarshal.Free(label);
        }
    }

    /// <summary>Creates a smooth texture of light from an HDR image. It goes around: its left edge joins the right one.</summary>
    public static Texture2D FromHdr(GraphicsDevice device, HdrImage image, string name)
    {
        var api = device.Api;
        var tex = new Texture2D(device, image.Width, image.Height, name) { LevelCount = image.Levels.Length, GpuFormat = GraphicsDevice.HdrFormat };
        var label = SilkMarshal.StringToPtr(name);
        try
        {
            var desc = new TextureDescriptor
            {
                Label = (byte*)label,
                Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
                Dimension = TextureDimension.Dimension2D,
                Size = new Extent3D((uint)image.Width, (uint)image.Height, 1),
                Format = GraphicsDevice.HdrFormat,
                MipLevelCount = (uint)image.Levels.Length,
                SampleCount = 1,
            };
            tex.Handle = api.DeviceCreateTexture(device.Device, &desc);
            for (int level = 0; level < image.Levels.Length; level++)
            {
                uint w = (uint)Math.Max(image.Width >> level, 1), h = (uint)Math.Max(image.Height >> level, 1);
                var size = new Extent3D(w, h, 1);
                var layout = new TextureDataLayout { Offset = 0, BytesPerRow = w * 8, RowsPerImage = h };
                var dst = new ImageCopyTexture { Texture = tex.Handle, MipLevel = (uint)level, Aspect = TextureAspect.All };
                fixed (Half* p = image.Levels[level])
                    api.QueueWriteTexture(device.Queue, &dst, p, (nuint)(w * h * 8), &layout, &size);
            }
            tex.View = api.TextureCreateView(tex.Handle, null);
            tex.Sampler = CreateSampler(device, TextureFilter.Linear, repeat: true, image.Levels.Length > 1);
            return tex;
        }
        finally
        {
            SilkMarshal.Free(label);
        }
    }

    /// <summary>Mip levels: 1 unless the texture was imported with mipmaps.</summary>
    public int LevelCount { get; private init; } = 1;

    /// <summary>How the pixels are stored on the GPU.</summary>
    public TexturePixelFormat Format { get; private init; } = TexturePixelFormat.Rgba8;

    /// <summary>
    /// How much finer smooth textures with mipmaps are read along surfaces seen at a slant, such as floors: they stay sharp
    /// into the distance. 1 = not at all.
    /// </summary>
    const ushort Anisotropy = 8;

    static Sampler* CreateSampler(GraphicsDevice device, TextureFilter filter, bool repeat, bool mipmaps = false)
    {
        {
            var mode = repeat ? AddressMode.Repeat : AddressMode.ClampToEdge;
            var f = filter == TextureFilter.Nearest ? FilterMode.Nearest : FilterMode.Linear;
            var samplerDesc = new SamplerDescriptor
            {
                AddressModeU = mode,
                AddressModeV = mode,
                AddressModeW = mode,
                MagFilter = f,
                MinFilter = f,
                MipmapFilter = mipmaps ? MipmapFilterMode.Linear : MipmapFilterMode.Nearest,
                LodMinClamp = 0,
                LodMaxClamp = 32,
                MaxAnisotropy = filter == TextureFilter.Linear && mipmaps ? Anisotropy : (ushort)1,
            };
            return device.Api.DeviceCreateSampler(device.Device, &samplerDesc);
        }
    }

    /// <summary>Loads a PNG, JPG, BMP, TGA or GIF from the game's Assets folder.</summary>
    public static Texture2D Load(GraphicsDevice device, string assetPath,
        TextureFilter filter = TextureFilter.Nearest, bool repeat = false)
    {
        var bytes = Assets.ReadBytes(assetPath);
        var image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
        return FromPixels(device, image.Width, image.Height, image.Data, filter, repeat, assetPath);
    }

    /// <summary>Decodes a PNG, JPG, BMP, TGA or GIF from a stream, such as an embedded resource.</summary>
    public static Texture2D FromImage(GraphicsDevice device, Stream stream, TextureFilter filter = TextureFilter.Nearest, string name = "image")
    {
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        return FromPixels(device, image.Width, image.Height, image.Data, filter, name: name);
    }

    /// <summary>A 1x1 white texture, handy for drawing solid-colored sprites.</summary>
    public static Texture2D White(GraphicsDevice device) =>
        FromPixels(device, 1, 1, [255, 255, 255, 255], name: "white");

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.SamplerRelease(Sampler);
        if (_smooth is not null) _device.Api.SamplerRelease(_smooth);
        _smooth = null;
        _device.Api.TextureViewRelease(View);
        _device.Api.TextureRelease(Handle);
        Handle = null;
    }
}
