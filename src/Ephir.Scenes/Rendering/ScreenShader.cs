using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>What every screen effect of a frame can read.</summary>
[StructLayout(LayoutKind.Sequential)]
struct ScreenGlobals
{
    /// <summary>Width and height in pixels, and 1 / each.</summary>
    public Vector4 Size;
    /// <summary>near, far, 1 = orthographic, time.</summary>
    public Vector4 Depth;
    public Vector4 Camera;
}

/// <summary>
/// The WGSL around the shader of a <see cref="Components.ScreenEffect"/>. It has the names of <see cref="MeshShader"/>
/// and <see cref="SpriteShader"/> that make sense for a whole picture, and some of its own.
/// </summary>
static class ScreenShader
{
    const string Library = """

        struct EphirScreen { size: vec4<f32>, depth: vec4<f32>, camera: vec4<f32> };
        @group(0) @binding(0) var<uniform> ephir_g: EphirScreen;
        @group(0) @binding(1) var ephir_screen: texture_2d<f32>;
        @group(0) @binding(2) var ephir_smp: sampler;
        @group(0) @binding(3) var ephir_depth: texture_depth_2d;
        @group(1) @binding(0) var<uniform> ephir_color: vec4<f32>;

        struct VsIn { @builtin(vertex_index) index: u32 };
        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) uv: vec2<f32> };
        struct FsIn { @builtin(position) position: vec4<f32>, @location(0) uv: vec2<f32> };

        // One triangle over the whole view.
        fn project(v: VsIn) -> VsOut {
            let p = vec2<f32>(f32(v.index & 1u) * 4.0 - 1.0, f32(v.index >> 1u) * 4.0 - 1.0);
            var o: VsOut;
            o.position = vec4<f32>(p, 0.0, 1.0);
            o.uv = vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
            return o;
        }
        fn time() -> f32 { return ephir_g.depth.w; }
        fn camera_position() -> vec3<f32> { return ephir_g.camera.xyz; }
        fn screen_size() -> vec2<f32> { return ephir_g.size.xy; }
        fn screen_color(uv: vec2<f32>) -> vec4<f32> { return vec4<f32>(textureSampleLevel(ephir_screen, ephir_smp, uv, 0.0).rgb, 1.0); }
        // How far what is seen there is from the camera, in world units along the view. The sky is at the camera's Far.
        fn screen_depth(uv: vec2<f32>) -> f32 {
            let size = vec2<i32>(textureDimensions(ephir_depth));
            let d = textureLoad(ephir_depth, clamp(vec2<i32>(uv * vec2<f32>(size)), vec2<i32>(0), size - 1), 0);
            let near = ephir_g.depth.x;
            let far = ephir_g.depth.y;
            if (ephir_g.depth.z > 0.5) { return near + d * (far - near); }
            return near * far / (far - d * (far - near));
        }
        fn base_color_at(i: FsIn, uv: vec2<f32>) -> vec4<f32> { return screen_color(uv) * ephir_color; }
        fn base_color(i: FsIn) -> vec4<f32> { return base_color_at(i, i.uv); }
        fn clip_alpha(alpha: f32) { }
        fn apply_fog(i: FsIn, color: vec4<f32>) -> vec4<f32> { return color; }
        fn shade(i: FsIn, color: vec4<f32>) -> vec4<f32> { return color; }

        """;

    static readonly GroupBinding[][] Groups =
    [
        [new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler), new(3, BindingKind.Depth)],
        [new(0, BindingKind.Uniform)],
    ];

    /// <summary>Compiles a shader for the whole screen; what <paramref name="wgsl"/> leaves out is filled in.</summary>
    public static ShaderProgram? Compile(GraphicsDevice device, string wgsl, string name, GroupBinding[] parameters, out string? error) =>
        ShaderProgram.Create(device, SpriteShader.Complete(wgsl, Library), name, [],
            parameters.Length == 0 ? Groups : [.. Groups, parameters], out error);
}

/// <summary>A material as a screen effect: its shader, color and parameters on the GPU.</summary>
sealed class ScreenMaterial(GraphicsDevice device, ShaderProgram program, MaterialBindings? bindings) : IDisposable
{
    readonly UniformBuffer<Vector4> _color = new(device);
    readonly BindGroupCache _groups = new();

    public ShaderProgram Program { get; } = program;
    public MaterialBindings? Bindings { get; } = bindings;

    public void Write(Material material) => _color.Write(new Vector4(material.Color.R, material.Color.G, material.Color.B, material.Color.A));

    public void Bind(RenderPass pass, RenderPipeline pipeline)
    {
        pass.SetBindGroup(1, _groups.For(pipeline, p => BindGroup.ForUniform(device, p, _color, group: 1)));
        if (Bindings is not null) pass.SetBindGroup(2, Bindings.For(pipeline));
    }

    public void Dispose()
    {
        _groups.Dispose();
        _color.Dispose();
    }
}
