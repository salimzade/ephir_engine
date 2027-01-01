using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// Draws one layer of a depth array into a depth pass. WebGPU's own copy only takes whole depth textures, with all layers.
/// </summary>
sealed class DepthCopy(GraphicsDevice device) : IDisposable
{
    const string Wgsl = """
        @group(0) @binding(0) var<uniform> layer: vec4<f32>;
        @group(0) @binding(1) var map: texture_depth_2d_array;
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> @builtin(position) vec4<f32> {
            return vec4<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0, 0.0, 1.0);
        }
        @fragment fn fs_main(@builtin(position) at: vec4<f32>) -> @builtin(frag_depth) f32 {
            return textureLoad(map, vec2<i32>(at.xy), i32(layer.x), 0);
        }
        """;

    Shader? _shader;
    RenderPipeline? _pipeline;
    bool _tried;
    readonly Dictionary<(DepthTextureArray, int), (UniformBuffer<Vector4> Layer, BindGroup Group)> _groups = [];

    /// <summary>False when the GPU rejects the shader (logged once).</summary>
    public bool Works
    {
        get
        {
            if (_tried) return _pipeline is not null;
            _tried = true;
            _shader = Shader.FromWgsl(device, Wgsl, "depth copy");
            if (_shader is not null)
                _pipeline = RenderPipeline.Create(device, new RenderPipelineSettings { Shader = _shader, DepthOnly = true, Blend = BlendMode.Opaque, Label = "depth copy" });
            return _pipeline is not null;
        }
    }

    /// <summary>Call first in a pass whose layer has the same size.</summary>
    public void Draw(RenderPass pass, DepthTextureArray from, int layer)
    {
        if (!_groups.TryGetValue((from, layer), out var source))
        {
            var number = new UniformBuffer<Vector4>(device);
            number.Write(new Vector4(layer, 0, 0, 0));
            source = (number, BindGroup.Create(device, _pipeline!, 0, BindingEntry.Uniform(0, number), BindingEntry.DepthArray(1, from)));
            _groups[(from, layer)] = source;
        }
        pass.SetPipeline(_pipeline!);
        pass.SetBindGroup(0, source.Group);
        pass.Draw(3);
    }

    /// <summary>Call before an array is disposed.</summary>
    public void Forget(DepthTextureArray array)
    {
        foreach (var key in _groups.Keys.Where(k => k.Item1 == array).ToList())
        {
            _groups[key].Group.Dispose();
            _groups[key].Layer.Dispose();
            _groups.Remove(key);
        }
    }

    public void Dispose()
    {
        foreach (var (layer, group) in _groups.Values)
        {
            group.Dispose();
            layer.Dispose();
        }
        _groups.Clear();
        _pipeline?.Dispose();
        _shader?.Dispose();
    }
}
