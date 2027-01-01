using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>Makes the copies of a cube image that rough surfaces reflect: each level is blurred as GGX spreads light.</summary>
sealed class CubeFilter(GraphicsDevice device) : IDisposable
{
    const string Wgsl = """
        // which face, roughness, size of the source
        @group(0) @binding(0) var<uniform> g: vec4<f32>;
        @group(0) @binding(1) var cubes: texture_cube_array<f32>;
        @group(0) @binding(2) var smp: sampler;

        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) at: vec2<f32> };
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> VsOut {
            let p = vec2<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0);
            return VsOut(vec4<f32>(p, 0.0, 1.0), vec2<f32>(p.x, -p.y)); // at: right and down
        }
        // The way from the middle to a place on a face, in the cube's own (left-handed) space.
        fn way(at: vec2<f32>) -> vec3<f32> {
            switch (i32(g.x)) {
                case 0: { return normalize(vec3<f32>(1.0, -at.y, -at.x)); }
                case 1: { return normalize(vec3<f32>(-1.0, -at.y, at.x)); }
                case 2: { return normalize(vec3<f32>(at.x, 1.0, at.y)); }
                case 3: { return normalize(vec3<f32>(at.x, -1.0, -at.y)); }
                case 4: { return normalize(vec3<f32>(at.x, -at.y, 1.0)); }
                default: { return normalize(vec3<f32>(-at.x, -at.y, -1.0)); }
            }
        }
        // Seen straight on (the way of the normal, the view and the reflection are the same), after Karis, "Real Shading in Unreal Engine 4".
        @fragment fn fs_blur(i: VsOut) -> @location(0) vec4<f32> {
            let n = way(i.at);
            if (g.y <= 0.0) { return textureSampleLevel(cubes, smp, n, 0, 0.0); }
            let a = g.y * g.y;
            let helper = select(vec3<f32>(0.0, 0.0, 1.0), vec3<f32>(1.0, 0.0, 0.0), abs(n.z) > 0.9);
            let tangent = normalize(cross(helper, n));
            let bitangent = cross(n, tangent);
            let count = 128u;
            var sum = vec3<f32>(0.0);
            var weight = 0.0;
            for (var k = 0u; k < count; k++) {
                let x = (f32(k) + 0.5) / f32(count);
                let angle = f32(reverseBits(k)) * 2.3283064365386963e-10 * 6.2831853;
                let cos2 = (1.0 - x) / (1.0 + (a * a - 1.0) * x);
                let c = sqrt(cos2);
                let s = sqrt(1.0 - cos2);
                let l2 = 2.0 * c; // l = reflect(-n, h), with h = (s cos, s sin, c)
                let nl = l2 * c - 1.0;
                if (nl <= 0.0) { continue; }
                let l = tangent * (l2 * s * cos(angle)) + bitangent * (l2 * s * sin(angle)) + n * nl;
                // From a smaller copy where the samples are far apart: no fireflies from a small bright sun.
                let d = cos2 * (a * a - 1.0) + 1.0;
                let density = a * a / (3.14159265 * d * d) * 0.25;
                let lod = max(0.5 * log2(6.0 * g.z * g.z / (4.0 * 3.14159265 * f32(count) * density)) + 1.0, 0.0);
                sum += textureSampleLevel(cubes, smp, l, 0, lod).rgb * nl;
                weight += nl;
            }
            return vec4<f32>(sum / max(weight, 0.0001), 1.0);
        }
        """;

    const string CopyWgsl = """
        @group(0) @binding(0) var image: texture_2d<f32>;
        @group(0) @binding(1) var smp: sampler;
        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) uv: vec2<f32> };
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> VsOut {
            let p = vec2<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0);
            return VsOut(vec4<f32>(p, 0.0, 1.0), vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5));
        }
        // To the same size, or smoothly to half of it.
        @fragment fn fs_main(i: VsOut) -> @location(0) vec4<f32> {
            return vec4<f32>(clamp(textureSampleLevel(image, smp, i.uv, 0.0).rgb, vec3<f32>(0.0), vec3<f32>(60000.0)), 1.0);
        }
        """;

    RenderPipeline? _blur, _copy;
    Shader? _blurShader, _copyShader;
    readonly List<UniformBuffer<Vector4>> _uniforms = [];
    readonly List<BindGroup> _groups = [];

    public static int LevelsOf(int size) => BitOperations.Log2((uint)size) + 1;

    /// <summary>The level that a roughness is in, as the mesh shader looks it up, and the other way around.</summary>
    internal static float RoughnessOf(int level, int levels) => level / (levels - 1f);

    RenderPipeline Make(ref Shader? shader, string wgsl, string entry, string label)
    {
        shader = Shader.FromWgsl(device, wgsl, label) ?? throw new InvalidOperationException($"The shader of {label} failed to compile.");
        return RenderPipeline.Create(device, new RenderPipelineSettings
        {
            Shader = shader,
            FragmentEntry = entry,
            Label = label,
            Blend = BlendMode.Opaque,
            DepthBuffer = false,
            TargetFormat = GraphicsDevice.HdrFormat,
        }) ?? throw new InvalidOperationException($"The pipeline of {label} failed to build.");
    }

    public void Copy(Frame frame, Texture2D picture, CubeTextureArray target, int face)
    {
        _copy ??= Make(ref _copyShader, CopyWgsl, "fs_main", "cube copy");
        Draw(frame, _copy, target, face, 0, BindingEntry.Texture(0, picture), BindingEntry.Sampler(1, picture));
    }

    /// <param name="seen">One cube, whose smaller copies are made here.</param>
    /// <param name="slot">Which cube of <paramref name="target"/> to fill.</param>
    public void Blur(Frame frame, CubeTextureArray seen, CubeTextureArray target, int slot)
    {
        for (int level = 1; level < seen.Levels; level++)
        for (int face = 0; face < 6; face++)
            Draw(frame, _copy!, seen, face, level, BindingEntry.Face(0, seen, face, level - 1), BindingEntry.Sampler(1, seen));

        _blur ??= Make(ref _blurShader, Wgsl, "fs_blur", "cube blur");
        for (int level = 0; level < target.Levels; level++)
        for (int face = 0; face < 6; face++)
        {
            int k = level * 6 + face;
            if (_uniforms.Count <= k)
            {
                _uniforms.Add(new UniformBuffer<Vector4>(device));
                _uniforms[k].Write(new Vector4(face, RoughnessOf(level, target.Levels), seen.Size, 0));
            }
            Draw(frame, _blur, target, slot * 6 + face, level, BindingEntry.Uniform(0, _uniforms[k]), BindingEntry.CubeArray(1, seen), BindingEntry.Sampler(2, seen));
        }
        frame.Flush();
        foreach (var g in _groups) g.Dispose();
        _groups.Clear();
    }

    void Draw(Frame frame, RenderPipeline pipeline, CubeTextureArray target, int face, int level, params ReadOnlySpan<BindingEntry> entries)
    {
        var group = BindGroup.Create(device, pipeline, 0, entries);
        _groups.Add(group);
        using var pass = frame.BeginFacePass(target, face, level);
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group);
        pass.Draw(3);
    }

    public void Dispose()
    {
        foreach (var g in _groups) g.Dispose();
        foreach (var u in _uniforms) u.Dispose();
        _blur?.Dispose();
        _copy?.Dispose();
        _blurShader?.Dispose();
        _copyShader?.Dispose();
    }
}
