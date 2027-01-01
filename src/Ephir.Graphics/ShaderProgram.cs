using Silk.NET.WebGPU;

namespace Ephir.Graphics;

/// <summary>
/// A shader with the vertex format and bindings it is drawn with, and a pipeline for every combination of target format,
/// blending, culling and depth it has been used with so far.
/// </summary>
public sealed class ShaderProgram : IDisposable
{
    readonly GraphicsDevice _device;
    readonly Shader _shader;
    readonly VertexLayout[] _vertexBuffers;
    readonly GroupBinding[][] _groups;
    readonly Dictionary<(TextureFormat, BlendMode, CullMode, bool, bool), RenderPipeline?> _pipelines = [];
    readonly Dictionary<TextureFormat, RenderPipeline?> _imagePipelines = [];
    readonly Dictionary<bool, RenderPipeline?> _depthPipelines = [];

    ShaderProgram(GraphicsDevice device, Shader shader, VertexLayout[] vertexBuffers, GroupBinding[][] groups)
    {
        _device = device;
        _shader = shader;
        _vertexBuffers = vertexBuffers;
        _groups = groups;
    }

    /// <summary>
    /// Compiles WGSL with <c>vs_main</c> and <c>fs_main</c>. Returns null, with the reason in <paramref name="error"/>
    /// (also logged), when it doesn't compile or doesn't fit the vertex format and bindings.
    /// </summary>
    public static ShaderProgram? Create(GraphicsDevice device, string wgsl, string name, VertexLayout[] vertexBuffers,
        GroupBinding[][] groups, out string? error, bool discards = false,
        bool movesVertices = false, bool restless = false, bool custom = false)
    {
        int before = device.ErrorCount;
        error = null;
        if (Shader.FromWgsl(device, wgsl, name) is { } shader)
        {
            var program = new ShaderProgram(device, shader, vertexBuffers, groups) 
            {
                Discards = discards, MovesVertices = movesVertices, Restless = restless, Custom = custom,
            };
            // Mistakes such as a missing binding only show when a pipeline is made: find them now, not in the middle of a frame.
            if (program.Pipeline(BlendMode.Opaque) is not null) return program;
            program.Dispose();
        }
        error = device.ErrorCount != before ? device.LastError : "The shader could not be compiled.";
        return null;
    }

    public string Name => _shader.Name;

    /// <summary>The fragment shader may leave out pixels by itself, so shadows need it too.</summary>
    public bool Discards { get; init; }

    /// <summary>The vertex shader may put vertices elsewhere than they were modeled, so a box around the mesh says little.</summary>
    public bool MovesVertices { get; init; }

    /// <summary>The same things may look different in the next frame, for example because the shader reads the time.</summary>
    public bool Restless { get; init; }

    /// <summary>Made from a shader file of the game, not the engine's own.</summary>
    public bool Custom { get; init; }

    /// <summary>The pipeline for these settings, made on first use; null when the GPU rejects it (logged once).</summary>
    /// <param name="format">Of the image drawn into (<see cref="RenderPass.ColorFormat"/>); null: the window's.</param>
    public RenderPipeline? Pipeline(BlendMode blend, CullMode cull = CullMode.None, bool depthTest = true, bool depthWrite = true,
        TextureFormat? format = null)
    {
        var target = format ?? _device.SurfaceFormat;
        var key = (target, blend, cull, depthTest, depthWrite);
        if (_pipelines.TryGetValue(key, out var pipeline)) return pipeline;
        return _pipelines[key] = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = $"{_shader.Name} ({blend}, cull {cull})",
            Blend = blend,
            Cull = cull,
            DepthTest = depthTest,
            DepthWrite = depthWrite,
            VertexBuffers = _vertexBuffers,
            Groups = _groups,
            TargetFormat = target,
        });
    }

    /// <summary>The pipeline for passes from <see cref="Frame.BeginImagePass"/>; null when the GPU rejects it (logged once).</summary>
    public RenderPipeline? ImagePipeline(TextureFormat format)
    {
        if (_imagePipelines.TryGetValue(format, out var pipeline)) return pipeline;
        return _imagePipelines[format] = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = $"{_shader.Name} (image)",
            Blend = BlendMode.Opaque,
            DepthBuffer = false,
            WriteAlpha = false,
            VertexBuffers = _vertexBuffers,
            Groups = _groups,
            TargetFormat = format,
        });
    }

    /// <summary>
    /// The pipeline that draws only depth, both sides of faces. <paramref name="holes"/>: with the fragment shader, for
    /// surfaces that leave out pixels. Null when the GPU rejects it (logged once).
    /// </summary>
    public RenderPipeline? DepthPipeline(bool holes)
    {
        if (_depthPipelines.TryGetValue(holes, out var pipeline)) return pipeline;
        return _depthPipelines[holes] = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = $"{_shader.Name} (depth)",
            FragmentEntry = holes ? "fs_main" : null,
            DepthOnly = true,
            Blend = BlendMode.Opaque,
            VertexBuffers = _vertexBuffers,
            Groups = _groups,
        });
    }

    public void Dispose()
    {
        foreach (var p in _pipelines.Values) p?.Dispose();
        _pipelines.Clear();
        foreach (var p in _depthPipelines.Values) p?.Dispose();
        _depthPipelines.Clear();
        foreach (var p in _imagePipelines.Values) p?.Dispose();
        _imagePipelines.Clear();
        _shader.Dispose();
    }
}
