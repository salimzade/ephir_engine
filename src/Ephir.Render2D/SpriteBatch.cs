using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Render2D;

/// <summary>
/// Draws many textured quads with few draw calls. Sprites live in 3D world space, so one batch
/// serves 2D games, isometric tiles and billboards in 3D scenes alike.
/// </summary>
/// <example>
/// <code>
/// sprites.Begin(frame, camera);
/// sprites.Draw(tile, new Vector3(x, 0, z), Vector2.One, SpriteFacing.Ground);
/// sprites.Draw(hero, heroPos, new Vector2(1, 1.5f), SpriteFacing.Billboard, origin: new(0.5f, 0));
/// sprites.End(pass);
/// </code>
/// </example>
public sealed class SpriteBatch : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Globals
    {
        public Matrix4x4 ViewProjection;
        /// <summary>xyz: camera position, w: time.</summary>
        public Vector4 Camera;
        /// <summary>x: alpha cutoff, y: 1 = additive.</summary>
        public Vector4 Params;
        public Vector4 FogColor, Fog;
    }

    struct Item
    {
        public Texture2D Texture;
        public SpriteEffect? Effect;
        public Vector3 P0, P1, P2, P3; // top-left, top-right, bottom-right, bottom-left
        public Vector2 UvMin, UvMax;
        public Vector4 Color;
        public float Depth;
        public int Order;
    }

    /// <summary>
    /// A camera uniform slot. Each Begin in a frame, and each alpha cutoff and way of blending in it, needs its own, since uploads land
    /// before the frame runs.
    /// </summary>
    sealed class UniformSlot(UniformBuffer<Globals> buffer) : IDisposable
    {
        public readonly UniformBuffer<Globals> Buffer = buffer;
        public readonly BindGroupCache Groups = new();
        public void Dispose()
        {
            Groups.Dispose();
            Buffer.Dispose();
        }
    }

    readonly GraphicsDevice _device;
    readonly ShaderProgram _program;
    readonly Dictionary<Texture2D, BindGroupCache> _textureGroups = [];
    readonly List<UniformSlot> _uniformSlots = [];
    readonly Dictionary<(float Cutoff, bool Additive), UniformSlot> _slots = [];
    Globals _globals;
    readonly List<Item> _items = [];
    SpriteVertex[] _vertices = new SpriteVertex[4 * 1024];

    GpuBuffer _vertexBuffer;
    ulong _vertexOffset;
    GpuBuffer _indexBuffer;
    int _indexCapacitySprites;

    long _frameIndex = -1;
    int _slotIndex;
    bool _begun;
    SpriteBatchSettings _settings = SpriteBatchSettings.Default;
    Camera _camera = null!;
    Vector3 _cameraRight, _cameraUp, _cameraForward, _cameraPosition;

    /// <summary>Draw calls issued by the last <see cref="End"/>, for profiling.</summary>
    public int LastDrawCalls { get; private set; }

    public SpriteBatch(GraphicsDevice device)
    {
        _device = device;
        _program = SpriteShader.Compile(device, "", "Ephir.SpriteBatch", [], out var error)
                   ?? throw new InvalidOperationException($"SpriteBatch shader failed to compile: {error}");
        _vertexBuffer = new GpuBuffer(device, BufferKind.Vertex, 1 << 20, "sprite vertices");
        _indexBuffer = CreateIndexBuffer(1024);
    }

    GpuBuffer CreateIndexBuffer(int sprites)
    {
        _indexCapacitySprites = sprites;
        var indices = new uint[sprites * 6];
        for (uint i = 0, v = 0; i < indices.Length; i += 6, v += 4)
        {
            indices[i] = v; indices[i + 1] = v + 2; indices[i + 2] = v + 1;
            indices[i + 3] = v; indices[i + 4] = v + 3; indices[i + 5] = v + 2;
        }
        return GpuBuffer.Create<uint>(_device, BufferKind.Index, indices, "sprite indices");
    }

    public void Begin(Frame frame, Camera camera, SpriteBatchSettings? settings = null)
    {
        if (_begun) throw new InvalidOperationException("Begin called twice without End.");
        _begun = true;
        _settings = settings ?? SpriteBatchSettings.Default;
        _camera = camera;
        _cameraRight = camera.Right;
        _cameraUp = camera.Up;
        _cameraForward = camera.Forward;
        _cameraPosition = camera.Position;

        if (frame.Index != _frameIndex)
        {
            _frameIndex = frame.Index;
            _vertexOffset = 0;
            _slotIndex = 0;
        }

        _globals = new Globals
        {
            ViewProjection = camera.ViewProjection(frame.AspectRatio),
            Camera = new Vector4(_cameraPosition, _settings.Time),
            FogColor = _settings.Fog.Color,
            Fog = _settings.Fog.Params,
        };
    }

    /// <summary>
    /// Queues a sprite.
    /// </summary>
    /// <param name="position">World position of the sprite's <paramref name="origin"/> point.</param>
    /// <param name="size">Size in world units.</param>
    /// <param name="origin">Pivot inside the sprite, 0..1. (0.5, 0.5) is the center, (0.5, 0) the bottom middle (feet).</param>
    /// <param name="rotation">Rotation in radians within the sprite's plane.</param>
    /// <param name="effect">A shader and blending of its own; null for the batch's.</param>
    public void Draw(Texture2D texture, Vector3 position, Vector2 size, SpriteFacing facing = SpriteFacing.Flat,
        Color? tint = null, SourceRect? source = null, Vector2? origin = null, float rotation = 0f, bool flipX = false,
        SpriteEffect? effect = null)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin before Draw.");

        var (right, up) = facing switch
        {
            SpriteFacing.Ground => (Vector3.UnitX, -Vector3.UnitZ),
            SpriteFacing.Billboard => (_cameraRight, _cameraUp),
            SpriteFacing.UprightBillboard => (Vector3.Normalize(new Vector3(_cameraRight.X, 0, _cameraRight.Z)), Vector3.UnitY),
            _ => (Vector3.UnitX, Vector3.UnitY),
        };
        if (rotation != 0f)
        {
            float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
            (right, up) = (right * c + up * s, up * c - right * s);
        }

        var o = origin ?? new Vector2(0.5f, 0.5f);
        float x0 = -o.X * size.X, x1 = (1 - o.X) * size.X;
        float y0 = -o.Y * size.Y, y1 = (1 - o.Y) * size.Y;

        Vector2 uvMin = Vector2.Zero, uvMax = Vector2.One;
        if (source is { } r)
        {
            uvMin = new Vector2((float)r.X / texture.Width, (float)r.Y / texture.Height);
            uvMax = new Vector2((float)(r.X + r.Width) / texture.Width, (float)(r.Y + r.Height) / texture.Height);
        }
        if (flipX) (uvMin.X, uvMax.X) = (uvMax.X, uvMin.X);

        var color = tint ?? Color.White;
        _items.Add(new Item
        {
            Texture = texture,
            Effect = effect,
            P0 = position + right * x0 + up * y1,
            P1 = position + right * x1 + up * y1,
            P2 = position + right * x1 + up * y0,
            P3 = position + right * x0 + up * y0,
            UvMin = uvMin,
            UvMax = uvMax,
            Color = new Vector4(color.R, color.G, color.B, color.A),
            Depth = Vector3.Dot(position - _cameraPosition, _cameraForward),
            Order = _items.Count,
        });
    }

    /// <summary>Uploads the queued sprites and records their draw calls into <paramref name="pass"/>.</summary>
    public void End(RenderPass pass)
    {
        if (!_begun) throw new InvalidOperationException("End called without Begin.");
        _begun = false;
        LastDrawCalls = 0;
        if (_items.Count == 0) return;

        var span = CollectionsMarshal.AsSpan(_items);
        switch (_settings.SortMode)
        {
            case SpriteSortMode.BackToFront:
                span.Sort(static (a, b) => b.Depth != a.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order));
                break;
            case SpriteSortMode.Texture:
                span.Sort(static (a, b) =>
                {
                    int e = (a.Effect?.Id ?? 0).CompareTo(b.Effect?.Id ?? 0);
                    if (e != 0) return e;
                    int t = a.Texture.GetHashCode().CompareTo(b.Texture.GetHashCode());
                    return t != 0 ? t : a.Order.CompareTo(b.Order);
                });
                break;
        }

        int count = span.Length;
        if (_vertices.Length < count * 4) _vertices = new SpriteVertex[Math.Max(count * 4, _vertices.Length * 2)];
        for (int i = 0; i < count; i++)
        {
            ref readonly var it = ref span[i];
            int v = i * 4;
            _vertices[v] = new SpriteVertex { Position = it.P0, UV = it.UvMin, Color = it.Color };
            _vertices[v + 1] = new SpriteVertex { Position = it.P1, UV = new Vector2(it.UvMax.X, it.UvMin.Y), Color = it.Color };
            _vertices[v + 2] = new SpriteVertex { Position = it.P2, UV = it.UvMax, Color = it.Color };
            _vertices[v + 3] = new SpriteVertex { Position = it.P3, UV = new Vector2(it.UvMin.X, it.UvMax.Y), Color = it.Color };
        }

        // Each End in a frame gets a fresh region of the vertex buffer; uploads must not overlap within a frame.
        ulong bytes = (ulong)(count * 4 * 36);
        if (_vertexOffset + bytes > _vertexBuffer.Size)
        {
            _vertexBuffer.Dispose(); // wgpu keeps it alive until earlier draws that use it have run
            _vertexBuffer = new GpuBuffer(_device, BufferKind.Vertex, Math.Max(_vertexBuffer.Size * 2, bytes * 2), "sprite vertices");
            _vertexOffset = 0;
        }
        _vertexBuffer.Write<SpriteVertex>(_vertices.AsSpan(0, count * 4), _vertexOffset);

        if (count > _indexCapacitySprites)
        {
            _indexBuffer.Dispose();
            _indexBuffer = CreateIndexBuffer(Math.Max(count, _indexCapacitySprites * 2));
        }

        pass.SetVertexBuffer(0, _vertexBuffer, _vertexOffset, bytes);
        pass.SetIndexBuffer(_indexBuffer, IndexFormat.Uint32);

        // One draw call per run of sprites sharing an effect and a texture.
        _slots.Clear();
        RenderPipeline pipeline = null!;
        int start = 0;
        for (int i = 1; i <= count; i++)
        {
            if (i < count && ReferenceEquals(span[i].Texture, span[start].Texture) && ReferenceEquals(span[i].Effect, span[start].Effect)) continue;
            if (start == 0 || !ReferenceEquals(span[start].Effect, span[start - 1].Effect)) pipeline = Use(pass, span[start].Effect);
            var texture = span[start].Texture;
            if (!_textureGroups.TryGetValue(texture, out var groups)) _textureGroups[texture] = groups = new BindGroupCache();
            pass.SetBindGroup(1, groups.For(pipeline, p => BindGroup.ForTexture(_device, p, texture, group: 1)));
            pass.DrawIndexed((uint)((i - start) * 6), 1, (uint)(start * 6));
            LastDrawCalls++;
            start = i;
        }

        _vertexOffset += (bytes + 255) & ~255ul;
        _items.Clear();
    }

    /// <summary>Sets the pipeline, camera and parameters of an effect, or of the batch itself.</summary>
    RenderPipeline Use(RenderPass pass, SpriteEffect? effect)
    {
        var pipeline = effect?.Program?.Pipeline(effect.Blend, depthTest: _settings.DepthTest, depthWrite: _settings.DepthWrite, format: pass.ColorFormat);
        bool custom = pipeline is not null;
        pipeline ??= _program.Pipeline(effect?.Blend ?? _settings.Blend, depthTest: _settings.DepthTest, depthWrite: _settings.DepthWrite, format: pass.ColorFormat)
                     ?? throw new InvalidOperationException("SpriteBatch pipeline could not be created.");
        pass.SetPipeline(pipeline);
        var slot = SlotFor(effect?.AlphaCutoff ?? _settings.AlphaCutoff, (effect?.Blend ?? _settings.Blend) == BlendMode.Additive);
        pass.SetBindGroup(0, slot.Groups.For(pipeline, p => BindGroup.ForUniform(_device, p, slot.Buffer)));
        if (custom && effect!.Parameters?.Invoke(pipeline) is { } parameters) pass.SetBindGroup(2, parameters);
        return pipeline;
    }

    UniformSlot SlotFor(float cutoff, bool additive)
    {
        if (_slots.TryGetValue((cutoff, additive), out var slot)) return slot;
        if (_slotIndex == _uniformSlots.Count)
            _uniformSlots.Add(new UniformSlot(new UniformBuffer<Globals>(_device)));
        slot = _uniformSlots[_slotIndex++];
        _globals.Params = new Vector4(cutoff, additive ? 1 : 0, 0, 0);
        slot.Buffer.Write(_globals);
        return _slots[(cutoff, additive)] = slot;
    }

    public void Dispose()
    {
        foreach (var g in _textureGroups.Values) g.Dispose();
        foreach (var s in _uniformSlots) s.Dispose();
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();
        _program.Dispose();
    }
}
