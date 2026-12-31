using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using ImGuiNET;

namespace Ephir.Editor.ImGuiBackend;

/// <summary>Draws Dear ImGui's output with Ephir's WebGPU layer.</summary>
public sealed unsafe class ImGuiRenderer : IDisposable
{
    // ImGui colors are sRGB values; the back buffer is sRGB too, so convert them to linear
    // before blending, otherwise the whole UI looks washed out.
    const string ShaderSource = """
        struct Uniforms { projection: mat4x4<f32> };
        @group(0) @binding(0) var<uniform> u: Uniforms;
        @group(1) @binding(0) var ui_texture: texture_2d<f32>;
        @group(1) @binding(1) var ui_sampler: sampler;

        struct VsIn {
            @location(0) position: vec2<f32>,
            @location(1) uv: vec2<f32>,
            @location(2) color: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
        };

        fn to_linear(c: vec3<f32>) -> vec3<f32> {
            return select(pow((c + 0.055) / 1.055, vec3<f32>(2.4)), c / 12.92, c <= vec3<f32>(0.04045));
        }

        @vertex
        fn vs_main(v: VsIn) -> VsOut {
            var o: VsOut;
            o.position = u.projection * vec4<f32>(v.position, 0.0, 1.0);
            o.uv = v.uv;
            o.color = vec4<f32>(to_linear(v.color.rgb), v.color.a);
            return o;
        }

        @fragment
        fn fs_main(i: VsOut) -> @location(0) vec4<f32> {
            return i.color * textureSample(ui_texture, ui_sampler, i.uv);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Uniforms { public Matrix4x4 Projection; }

    readonly GraphicsDevice _device;
    readonly Shader _shader;
    readonly RenderPipeline _pipeline;
    readonly Target _main;
    readonly Dictionary<nint, Texture2D> _textures = [];
    readonly Dictionary<Texture2D, nint> _ids = [];
    readonly Dictionary<nint, BindGroup> _groups = [];
    nint _nextId = 1;
    Texture2D? _fontTexture;

    ImDrawVert[] _vertices = new ImDrawVert[4096];
    ushort[] _indices = new ushort[8192];

    public ImGuiRenderer(GraphicsDevice device)
    {
        _device = device;
        _shader = Shader.FromWgsl(device, ShaderSource, "Ephir.ImGui") ?? throw new InvalidOperationException("ImGui shader failed.");
        _pipeline = RenderPipeline.Create(device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = "Ephir.ImGui",
            Blend = BlendMode.Alpha,
            DepthTest = false,
            DepthWrite = false,
            VertexBuffers =
            [
                new VertexLayout(20,
                [
                    new(0, VertexFormat.Float32x2, 0),
                    new(1, VertexFormat.Float32x2, 8),
                    new(2, VertexFormat.Unorm8x4, 16),
                ]),
            ],
        }) ?? throw new InvalidOperationException("ImGui pipeline failed.");
        _main = CreateTarget();
    }

    /// <summary>
    /// Buffers for drawing into one more window. Each window needs its own: they are written before its frame is
    /// submitted, and the frames of different windows are submitted separately.
    /// </summary>
    public sealed class Target : IDisposable
    {
        internal readonly UniformBuffer<Uniforms> Uniforms;
        internal readonly BindGroup UniformGroup;
        internal GpuBuffer? Vertices, Indices;

        internal Target(GraphicsDevice device, RenderPipeline pipeline)
        {
            Uniforms = new UniformBuffer<Uniforms>(device);
            UniformGroup = BindGroup.ForUniform(device, pipeline, Uniforms);
        }

        public void Dispose()
        {
            Vertices?.Dispose();
            Indices?.Dispose();
            UniformGroup.Dispose();
            Uniforms.Dispose();
        }
    }

    public Target CreateTarget() => new(_device, _pipeline);

    /// <summary>Uploads the font atlas. Call after adding fonts.</summary>
    public void RebuildFontAtlas()
    {
        var io = ImGui.GetIO();
        io.Fonts.GetTexDataAsRGBA32(out byte* pixels, out int width, out int height, out _);
        var texture = Texture2D.FromPixels(_device, width, height, new ReadOnlySpan<byte>(pixels, width * height * 4),
            TextureFilter.Linear, name: "imgui font");
        if (_fontTexture is not null)
        {
            Unregister(_fontTexture);
            _fontTexture.Dispose();
        }
        _fontTexture = texture;
        io.Fonts.SetTexID(GetTextureId(texture));
        io.Fonts.ClearTexData();
    }

    /// <summary>An id to pass to <c>ImGui.Image</c> for showing an Ephir texture in the UI.</summary>
    public nint GetTextureId(Texture2D texture)
    {
        if (_ids.TryGetValue(texture, out var id)) return id;
        id = _nextId++;
        _ids[texture] = id;
        _textures[id] = texture;
        return id;
    }

    /// <summary>Forget a texture before disposing it.</summary>
    public void Unregister(Texture2D texture)
    {
        if (!_ids.Remove(texture, out var id)) return;
        _textures.Remove(id);
        if (_groups.Remove(id, out var group)) group.Dispose();
    }

    BindGroup? GroupFor(nint id)
    {
        if (_groups.TryGetValue(id, out var group)) return group;
        if (!_textures.TryGetValue(id, out var texture)) return null;
        return _groups[id] = BindGroup.ForTexture(_device, _pipeline, texture, group: 1);
    }

    /// <param name="target">Buffers of the window drawn into; null for the game's window.</param>
    public void Render(RenderPass pass, ImDrawDataPtr data, int framebufferWidth, int framebufferHeight, Target? target = null)
    {
        if (data.CmdListsCount == 0 || data.TotalVtxCount == 0) return;
        target ??= _main;

        int totalVertices = data.TotalVtxCount, totalIndices = data.TotalIdxCount;
        if (_vertices.Length < totalVertices) _vertices = new ImDrawVert[totalVertices * 2];
        if (_indices.Length < totalIndices) _indices = new ushort[totalIndices * 2];

        int vOffset = 0, iOffset = 0;
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            new Span<ImDrawVert>((void*)list.VtxBuffer.Data, list.VtxBuffer.Size).CopyTo(_vertices.AsSpan(vOffset));
            new Span<ushort>((void*)list.IdxBuffer.Data, list.IdxBuffer.Size).CopyTo(_indices.AsSpan(iOffset));
            vOffset += list.VtxBuffer.Size;
            iOffset += list.IdxBuffer.Size;
        }

        EnsureBuffer(ref target.Vertices, BufferKind.Vertex, (ulong)(totalVertices * sizeof(ImDrawVert)), "imgui vertices");
        EnsureBuffer(ref target.Indices, BufferKind.Index, (ulong)(totalIndices * sizeof(ushort)), "imgui indices");
        target.Vertices!.Write<ImDrawVert>(_vertices.AsSpan(0, totalVertices));
        target.Indices!.Write<ushort>(_indices.AsSpan(0, totalIndices));

        var pos = data.DisplayPos;
        var size = data.DisplaySize;
        target.Uniforms.Write(new Uniforms
        {
            Projection = Matrix4x4.CreateOrthographicOffCenter(pos.X, pos.X + size.X, pos.Y + size.Y, pos.Y, -1f, 1f),
        });

        pass.SetPipeline(_pipeline);
        pass.SetBindGroup(0, target.UniformGroup);
        pass.SetVertexBuffer(0, target.Vertices);
        pass.SetIndexBuffer(target.Indices, IndexFormat.Uint16);

        var scale = data.FramebufferScale;
        vOffset = 0;
        iOffset = 0;
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                if (cmd.UserCallback != 0 || cmd.ElemCount == 0) continue;

                var clip = cmd.ClipRect;
                float x1 = Math.Clamp((clip.X - pos.X) * scale.X, 0, framebufferWidth);
                float y1 = Math.Clamp((clip.Y - pos.Y) * scale.Y, 0, framebufferHeight);
                float x2 = Math.Clamp((clip.Z - pos.X) * scale.X, 0, framebufferWidth);
                float y2 = Math.Clamp((clip.W - pos.Y) * scale.Y, 0, framebufferHeight);
                if (x2 - x1 < 1 || y2 - y1 < 1) continue;

                var group = GroupFor(cmd.TextureId);
                if (group is null) continue;
                pass.SetScissor((int)x1, (int)y1, (int)(x2 - x1), (int)(y2 - y1));
                pass.SetBindGroup(1, group);
                pass.DrawIndexed(cmd.ElemCount, 1, (uint)(iOffset + (int)cmd.IdxOffset), vOffset + (int)cmd.VtxOffset);
            }
            vOffset += list.VtxBuffer.Size;
            iOffset += list.IdxBuffer.Size;
        }
        pass.SetScissor(0, 0, framebufferWidth, framebufferHeight);
    }

    void EnsureBuffer(ref GpuBuffer? buffer, BufferKind kind, ulong bytes, string label)
    {
        if (buffer is not null && buffer.Size >= bytes) return;
        buffer?.Dispose();
        buffer = new GpuBuffer(_device, kind, Math.Max(bytes * 2, 64 * 1024), label);
    }

    public void Dispose()
    {
        foreach (var g in _groups.Values) g.Dispose();
        _groups.Clear();
        _fontTexture?.Dispose();
        _main.Dispose();
        _pipeline.Dispose();
        _shader.Dispose();
    }
}
