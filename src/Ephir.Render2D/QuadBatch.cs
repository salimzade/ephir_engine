using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D.Text;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Render2D;

/// <summary>Vertex format of <see cref="QuadBatch"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct QuadVertex : IVertex
{
    public Vector3 Position;
    public Vector2 UV;
    public Vector4 Color;
    public Vector4 OutlineColor;
    /// <summary>x: 0 image, 1 distance-field text. y: outline width (distance units). z: extra softness.</summary>
    public Vector4 Params;

    public static VertexLayout Layout { get; } = new(68,
    [
        new(0, VertexFormat.Float32x3, 0),
        new(1, VertexFormat.Float32x2, 12),
        new(2, VertexFormat.Float32x4, 20),
        new(3, VertexFormat.Float32x4, 36),
        new(4, VertexFormat.Float32x4, 52),
    ]);
}

/// <summary>A clip rectangle in frame pixels (origin top-left).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public PixelRect Intersect(PixelRect o)
    {
        int x0 = Math.Max(X, o.X), y0 = Math.Max(Y, o.Y);
        int x1 = Math.Min(X + Width, o.X + o.Width), y1 = Math.Min(Y + Height, o.Y + o.Height);
        return new PixelRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }
}

/// <summary>
/// Draws textured quads and distance-field text, in the order given (UI) or back to front (text in the world), with
/// optional clip rectangles. One batch handles images, nine-slice panels and text, so a UI draws in one pass.
/// </summary>
public sealed class QuadBatch : IDisposable
{
    const string Wgsl = """
        struct Globals { view_proj: mat4x4<f32> };
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(1) @binding(0) var tex: texture_2d<f32>;
        @group(1) @binding(1) var samp: sampler;

        struct VsIn {
            @location(0) position: vec3<f32>,
            @location(1) uv: vec2<f32>,
            @location(2) color: vec4<f32>,
            @location(3) outline: vec4<f32>,
            @location(4) params: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) outline: vec4<f32>,
            @location(3) params: vec4<f32>,
        };

        @vertex
        fn vs_main(v: VsIn) -> VsOut {
            var o: VsOut;
            o.position = g.view_proj * vec4<f32>(v.position, 1.0);
            o.uv = v.uv;
            o.color = v.color;
            o.outline = v.outline;
            o.params = v.params;
            return o;
        }

        @fragment
        fn fs_main(i: VsOut) -> @location(0) vec4<f32> {
            // Sample and take derivatives before branching: both need uniform control flow.
            let s = textureSample(tex, samp, i.uv);
            let d = s.a;
            let w = max(fwidth(d) * 0.75, 0.0001) + i.params.z;

            let fill = smoothstep(0.5 - w, 0.5 + w, d);
            let edge = 0.5 - i.params.y;
            let ring = select(0.0, smoothstep(edge - w, edge + w, d), i.params.y > 0.0);
            let text_rgb = mix(i.outline.rgb, i.color.rgb, fill);
            let text_a = max(fill * i.color.a, ring * i.outline.a);
            let text = vec4<f32>(text_rgb, text_a);

            let image = s * i.color;
            let c = select(image, text, i.params.x > 0.5);
            if (c.a < 0.002) { discard; }
            return c;
        }
        """;

    struct Item
    {
        public Texture2D Texture;
        public QuadVertex V0, V1, V2, V3;
        public int Clip; // index into _clips, -1 for none
        public float Depth;
        public int Order;
    }

    readonly GraphicsDevice _device;
    readonly Shader _shader;
    readonly Dictionary<(bool DepthTest, TextureFormat Format), (RenderPipeline Pipeline, BindGroup Globals, Dictionary<Texture2D, BindGroup> Textures)> _pipelines = [];
    readonly UniformBuffer<Matrix4x4> _globals;
    readonly List<Item> _items = [];
    readonly List<PixelRect> _clips = [];
    QuadVertex[] _vertices = new QuadVertex[4096];
    GpuBuffer _vertexBuffer, _indexBuffer;
    int _indexCapacity;
    bool _begun, _depthTest, _sort;
    int _clip = -1;
    int _frameWidth, _frameHeight;

    public QuadBatch(GraphicsDevice device)
    {
        _device = device;
        _shader = Shader.FromWgsl(device, Wgsl, "Ephir.QuadBatch") ?? throw new InvalidOperationException("QuadBatch shader failed to compile.");
        _globals = new UniformBuffer<Matrix4x4>(device);
        _vertexBuffer = new GpuBuffer(device, BufferKind.Vertex, 1 << 18, "quad vertices");
        _indexBuffer = CreateIndices(2048);
    }

    GpuBuffer CreateIndices(int quads)
    {
        _indexCapacity = quads;
        var indices = new uint[quads * 6];
        for (uint i = 0, v = 0; i < indices.Length; i += 6, v += 4)
        {
            indices[i] = v; indices[i + 1] = v + 1; indices[i + 2] = v + 2;
            indices[i + 3] = v; indices[i + 4] = v + 2; indices[i + 5] = v + 3;
        }
        return GpuBuffer.Create<uint>(_device, BufferKind.Index, indices, "quad indices");
    }

    /// <summary>A matrix that maps frame pixels (origin top-left, y down) to the screen, for UI.</summary>
    public static Matrix4x4 PixelProjection(int width, int height) =>
        Matrix4x4.CreateOrthographicOffCenter(0, Math.Max(1, width), Math.Max(1, height), 0, -1, 1);

    /// <param name="depthTest">Hide behind solid geometry (text in the world). Off for UI.</param>
    /// <param name="sortBackToFront">Sort by the depth passed to each draw (text in the world). Off: draw in call order.</param>
    public void Begin(Frame frame, Matrix4x4 viewProjection, bool depthTest = false, bool sortBackToFront = false)
    {
        if (_begun) throw new InvalidOperationException("Begin called twice without End.");
        _begun = true;
        _depthTest = depthTest;
        _sort = sortBackToFront;
        _clip = -1;
        _clips.Clear();
        _items.Clear();
        (_frameWidth, _frameHeight) = (frame.Width, frame.Height);
        _globals.Write(viewProjection);
    }

    /// <summary>Clips later draws to a rectangle in frame pixels (null: no clipping).</summary>
    public void SetClip(PixelRect? rect)
    {
        if (rect is not { } r) { _clip = -1; return; }
        _clips.Add(r.Intersect(new PixelRect(0, 0, _frameWidth, _frameHeight)));
        _clip = _clips.Count - 1;
    }

    /// <summary>A quad from four corners (top-left, top-right, bottom-right, bottom-left).</summary>
    public void DrawQuad(Texture2D texture, Vector3 tl, Vector3 tr, Vector3 br, Vector3 bl, Vector2 uvMin, Vector2 uvMax,
        Color color, float depth = 0)
    {
        var c = new Vector4(color.R, color.G, color.B, color.A);
        _items.Add(new Item
        {
            Texture = texture,
            V0 = new QuadVertex { Position = tl, UV = uvMin, Color = c },
            V1 = new QuadVertex { Position = tr, UV = new Vector2(uvMax.X, uvMin.Y), Color = c },
            V2 = new QuadVertex { Position = br, UV = uvMax, Color = c },
            V3 = new QuadVertex { Position = bl, UV = new Vector2(uvMin.X, uvMax.Y), Color = c },
            Clip = _clip,
            Depth = depth,
            Order = _items.Count,
        });
    }

    /// <summary>An axis-aligned rectangle in the XY plane (UI pixels).</summary>
    public void DrawRect(Texture2D texture, Vector2 min, Vector2 max, Color color, Vector2? uvMin = null, Vector2? uvMax = null) =>
        DrawQuad(texture, new(min.X, min.Y, 0), new(max.X, min.Y, 0), new(max.X, max.Y, 0), new(min.X, max.Y, 0),
            uvMin ?? Vector2.Zero, uvMax ?? Vector2.One, color);

    /// <summary>
    /// A nine-slice panel: the texture's corners keep their size (<paramref name="border"/> texels, drawn
    /// <paramref name="borderScale"/> pixels per texel), edges stretch along one axis, the middle in both.
    /// </summary>
    public void DrawNineSlice(Texture2D texture, Vector2 min, Vector2 max, float border, float borderScale, Color color)
    {
        float b = border * borderScale;
        var size = max - min;
        b = MathF.Min(b, MathF.Min(size.X, size.Y) * 0.5f);
        float u = border / texture.Width, v = border / texture.Height;
        float[] xs = [min.X, min.X + b, max.X - b, max.X], ys = [min.Y, min.Y + b, max.Y - b, max.Y];
        float[] us = [0, u, 1 - u, 1], vs = [0, v, 1 - v, 1];
        for (int j = 0; j < 3; j++)
        for (int i = 0; i < 3; i++)
        {
            if (xs[i + 1] <= xs[i] || ys[j + 1] <= ys[j]) continue;
            DrawRect(texture, new(xs[i], ys[j]), new(xs[i + 1], ys[j + 1]), color, new(us[i], vs[j]), new(us[i + 1], vs[j + 1]));
        }
    }

    /// <summary>
    /// Draws laid-out text. Layout pixel (x, y) lands at <paramref name="origin"/> + <paramref name="right"/>·x +
    /// <paramref name="down"/>·y, so UI passes unit X/Y axes and world text passes camera axes scaled to world units.
    /// </summary>
    /// <param name="fontSize">The size the layout was made at, to turn <paramref name="outlinePixels"/> into distance units.</param>
    public void DrawText(Font font, TextLayout layout, Vector3 origin, Vector3 right, Vector3 down, float fontSize,
        Color color, Color outlineColor = default, float outlinePixels = 0, float depth = 0)
    {
        var atlas = font.Atlas;
        // Outline width in distance-field units: 0.5 is the edge, 0 is `Spread` atlas pixels outside it.
        float outline = outlinePixels <= 0 ? 0 : MathF.Min(0.45f, outlinePixels * atlas.PixelSize / MathF.Max(1f, fontSize) / (2f * atlas.Spread));
        var c = new Vector4(color.R, color.G, color.B, color.A);
        var oc = new Vector4(outlineColor.R, outlineColor.G, outlineColor.B, outlineColor.A);
        var p = new Vector4(1, outline, 0, 0);
        var texture = font.Texture;
        // The atlas may have grown since the layout was made.
        var uvScale = new Vector2(1, layout.AtlasHeight > 0 ? layout.AtlasHeight / (float)atlas.Height : 1);
        foreach (var quad in layout.Quads)
        {
            var q = quad with { UvMin = quad.UvMin * uvScale, UvMax = quad.UvMax * uvScale };
            var tl = origin + right * q.Min.X + down * q.Min.Y;
            var tr = origin + right * q.Max.X + down * q.Min.Y;
            var br = origin + right * q.Max.X + down * q.Max.Y;
            var bl = origin + right * q.Min.X + down * q.Max.Y;
            _items.Add(new Item
            {
                Texture = texture,
                V0 = new QuadVertex { Position = tl, UV = q.UvMin, Color = c, OutlineColor = oc, Params = p },
                V1 = new QuadVertex { Position = tr, UV = new Vector2(q.UvMax.X, q.UvMin.Y), Color = c, OutlineColor = oc, Params = p },
                V2 = new QuadVertex { Position = br, UV = q.UvMax, Color = c, OutlineColor = oc, Params = p },
                V3 = new QuadVertex { Position = bl, UV = new Vector2(q.UvMin.X, q.UvMax.Y), Color = c, OutlineColor = oc, Params = p },
                Clip = _clip,
                Depth = depth,
                Order = _items.Count,
            });
        }
    }

    /// <summary>Draws everything queued since <see cref="Begin"/>.</summary>
    public void End(RenderPass pass)
    {
        if (!_begun) throw new InvalidOperationException("End called without Begin.");
        _begun = false;
        if (_items.Count == 0) return;

        var span = CollectionsMarshal.AsSpan(_items);
        if (_sort) span.Sort(static (a, b) => b.Depth != a.Depth ? b.Depth.CompareTo(a.Depth) : a.Order.CompareTo(b.Order));

        int count = span.Length;
        if (_vertices.Length < count * 4) _vertices = new QuadVertex[Math.Max(count * 4, _vertices.Length * 2)];
        for (int i = 0; i < count; i++)
        {
            ref readonly var it = ref span[i];
            _vertices[i * 4] = it.V0;
            _vertices[i * 4 + 1] = it.V1;
            _vertices[i * 4 + 2] = it.V2;
            _vertices[i * 4 + 3] = it.V3;
        }
        ulong bytes = (ulong)(count * 4 * 68);
        if (_vertexBuffer.Size < bytes)
        {
            _vertexBuffer.Dispose();
            _vertexBuffer = new GpuBuffer(_device, BufferKind.Vertex, bytes * 2, "quad vertices");
        }
        _vertexBuffer.Write<QuadVertex>(_vertices.AsSpan(0, count * 4));
        if (count > _indexCapacity)
        {
            _indexBuffer.Dispose();
            _indexBuffer = CreateIndices(Math.Max(count, _indexCapacity * 2));
        }

        var state = GetPipeline(_depthTest, pass.ColorFormat);
        pass.SetPipeline(state.Pipeline);
        pass.SetBindGroup(0, state.Globals);
        pass.SetVertexBuffer(0, _vertexBuffer, 0, bytes);
        pass.SetIndexBuffer(_indexBuffer, IndexFormat.Uint32);

        int activeClip = int.MinValue;
        int start = 0;
        for (int i = 1; i <= count; i++)
        {
            if (i < count && ReferenceEquals(span[i].Texture, span[start].Texture) && span[i].Clip == span[start].Clip) continue;
            int clip = span[start].Clip;
            if (clip != activeClip)
            {
                var r = clip >= 0 ? _clips[clip] : new PixelRect(0, 0, _frameWidth, _frameHeight);
                if (r.Width <= 0 || r.Height <= 0) { start = i; continue; } // fully clipped away
                pass.SetScissor(r.X, r.Y, r.Width, r.Height);
                activeClip = clip;
            }
            var texture = span[start].Texture;
            if (!state.Textures.TryGetValue(texture, out var group))
                state.Textures[texture] = group = BindGroup.ForTexture(_device, state.Pipeline, texture, group: 1);
            pass.SetBindGroup(1, group);
            pass.DrawIndexed((uint)((i - start) * 6), 1, (uint)(start * 6));
            start = i;
        }
        if (activeClip >= 0) pass.SetScissor(0, 0, _frameWidth, _frameHeight); // leave the pass as we found it
        _items.Clear();
    }

    (RenderPipeline Pipeline, BindGroup Globals, Dictionary<Texture2D, BindGroup> Textures) GetPipeline(bool depthTest, TextureFormat format)
    {
        if (_pipelines.TryGetValue((depthTest, format), out var state)) return state;
        var pipeline = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = depthTest ? "quads (world)" : "quads (ui)",
            Blend = BlendMode.Alpha,
            VertexBuffers = [QuadVertex.Layout],
            DepthTest = depthTest,
            DepthWrite = false,
            TargetFormat = format,
        }) ?? throw new InvalidOperationException("QuadBatch pipeline could not be created.");
        return _pipelines[(depthTest, format)] = (pipeline, BindGroup.ForUniform(_device, pipeline, _globals), []);
    }

    public void Dispose()
    {
        foreach (var (pipeline, globals, textures) in _pipelines.Values)
        {
            foreach (var g in textures.Values) g.Dispose();
            globals.Dispose();
            pipeline.Dispose();
        }
        _vertexBuffer.Dispose();
        _indexBuffer.Dispose();
        _globals.Dispose();
        _shader.Dispose();
    }
}
