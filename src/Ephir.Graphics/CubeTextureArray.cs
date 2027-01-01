using Silk.NET.WebGPU;
using WgpuTexture = Silk.NET.WebGPU.Texture;

namespace Ephir.Graphics;

/// <summary>
/// Images of everything around a point, as six square faces each, which shaders read as a <c>texture_cube_array</c> by
/// direction. They hold light (HDR) and have smaller copies. Draw into a face with <see cref="Frame.BeginFacePass"/>.
/// </summary>
/// <remarks>
/// The faces are drawn with a camera at the point, and cube textures are left-handed while the world is right-handed:
/// shaders turn a direction's z around (<c>vec3(d.x, d.y, -d.z)</c>). <see cref="LookInto"/> gives the camera for each face.
/// </remarks>
public sealed unsafe class CubeTextureArray : IDisposable
{
    readonly GraphicsDevice _device;
    WgpuTexture* _texture;
    readonly nint[] _faces;
    internal TextureView* View { get; private set; }
    internal Sampler* Sampler { get; private set; }

    /// <summary>Width and height of a face in pixels.</summary>
    public int Size { get; }
    public int Count { get; }
    public int Levels { get; }

    public CubeTextureArray(GraphicsDevice device, int size, int count, int levels)
    {
        _device = device;
        (Size, Count, Levels) = (size, count, levels);
        _faces = new nint[count * 6 * levels];
        var api = device.Api;
        var desc = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D((uint)size, (uint)size, (uint)(count * 6)),
            Format = GraphicsDevice.HdrFormat,
            MipLevelCount = (uint)levels,
            SampleCount = 1,
        };
        _texture = api.DeviceCreateTexture(device.Device, &desc);
        View = CreateView(TextureViewDimension.DimensionCubeArray, 0, count * 6, 0, levels);
        for (int face = 0; face < count * 6; face++)
        for (int level = 0; level < levels; level++)
            _faces[face * levels + level] = (nint)CreateView(TextureViewDimension.Dimension2D, face, 1, level, 1);
        var sampler = new SamplerDescriptor
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Linear,
            LodMaxClamp = 32,
            MaxAnisotropy = 1,
        };
        Sampler = api.DeviceCreateSampler(device.Device, &sampler);
    }

    TextureView* CreateView(TextureViewDimension dimension, int face, int faces, int level, int levels)
    {
        var desc = new TextureViewDescriptor
        {
            Format = GraphicsDevice.HdrFormat,
            Dimension = dimension,
            BaseMipLevel = (uint)level,
            MipLevelCount = (uint)levels,
            BaseArrayLayer = (uint)face,
            ArrayLayerCount = (uint)faces,
            Aspect = TextureAspect.All,
        };
        return _device.Api.TextureCreateView(_texture, &desc);
    }

    internal TextureView* Face(int face, int level) => (TextureView*)_faces[face * Levels + level];

    /// <summary>Yaw and pitch of a <see cref="Camera"/> that sees exactly face 0 to 5, with a field of view of 90° and a square picture.</summary>
    public static (float Yaw, float Pitch) LookInto(int face) => face switch
    {
        0 => (-90, 0),
        1 => (90, 0),
        2 => (0, -90),
        3 => (0, 90),
        4 => (0, 0),
        _ => (180, 0),
    };

    public void Dispose()
    {
        if (_texture is null) return;
        var api = _device.Api;
        foreach (var view in _faces) api.TextureViewRelease((TextureView*)view);
        api.TextureViewRelease(View);
        api.SamplerRelease(Sampler);
        api.TextureRelease(_texture);
        _texture = null;
    }
}
