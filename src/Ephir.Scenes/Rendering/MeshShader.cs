using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// The WGSL that meshes are drawn with, and the functions that custom mesh shaders build on. Sprites offer the same names
/// (<see cref="SpriteShader"/>), so one shader can work for both.
/// </summary>
static class MeshShader
{
    const string Library = """

        struct EphirGlobals {
            view_proj: mat4x4<f32>,
            light_dir: vec4<f32>,
            light_color: vec4<f32>,
            sky: vec4<f32>,
            ground: vec4<f32>,
            camera: vec4<f32>,
        };
        @group(0) @binding(0) var<uniform> ephir_g: EphirGlobals;

        struct EphirMaterial { base_color: vec4<f32>, emissive: vec4<f32>, params: vec4<f32>, uv_u: vec4<f32>, uv_v: vec4<f32> };
        @group(1) @binding(0) var<uniform> ephir_mat: EphirMaterial;
        @group(1) @binding(1) var ephir_tex: texture_2d<f32>;
        @group(1) @binding(2) var ephir_smp: sampler;

        struct VsIn {
            @location(0) position: vec3<f32>, // in the model
            @location(1) normal: vec3<f32>,
            @location(2) uv: vec2<f32>,
            @location(3) color: vec4<f32>,
            @location(4) m0: vec4<f32>,
            @location(5) m1: vec4<f32>,
            @location(6) m2: vec4<f32>,
            @location(7) m3: vec4<f32>,
            @location(8) n0: vec4<f32>,
            @location(9) n1: vec4<f32>,
            @location(10) n2: vec4<f32>,
            @location(11) tint: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
            @location(4) mirror: f32,
        };
        struct FsIn {
            @builtin(position) position: vec4<f32>,
            @builtin(front_facing) front: bool,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
            @location(4) mirror: f32,
        };

        fn time() -> f32 { return ephir_g.camera.w; }
        fn camera_position() -> vec3<f32> { return ephir_g.camera.xyz; }
        fn project(v: VsIn) -> VsOut {
            let world = mat4x4<f32>(v.m0, v.m1, v.m2, v.m3) * vec4<f32>(v.position, 1.0);
            let uv1 = vec3<f32>(v.uv, 1.0);
            var o: VsOut;
            o.position = ephir_g.view_proj * world;
            o.uv = vec2<f32>(dot(ephir_mat.uv_u.xyz, uv1), dot(ephir_mat.uv_v.xyz, uv1));
            o.color = v.color * v.tint * ephir_mat.base_color;
            o.normal = mat3x3<f32>(v.n0.xyz, v.n1.xyz, v.n2.xyz) * v.normal;
            o.world = world.xyz;
            o.mirror = v.n0.w;
            return o;
        }
        fn base_color_at(i: FsIn, uv: vec2<f32>) -> vec4<f32> { return textureSample(ephir_tex, ephir_smp, uv) * i.color; }
        fn base_color(i: FsIn) -> vec4<f32> { return base_color_at(i, i.uv); }
        fn surface_normal(i: FsIn) -> vec3<f32> {
            let n = normalize(i.normal);
            // Double-sided: light the back of a face as if it were a front. Single-sided faces seen are always fronts.
            if (ephir_mat.params.w > 0.5) { return n * select(-1.0, 1.0, i.front) * i.mirror; }
            return n;
        }
        fn clip_alpha(alpha: f32) { if (ephir_mat.params.y > 0.5 && alpha < ephir_mat.params.x) { discard; } }
        fn shade(i: FsIn, color: vec4<f32>) -> vec4<f32> {
            if (ephir_mat.params.z > 0.5) { return vec4<f32>(color.rgb + ephir_mat.emissive.rgb, color.a); }
            let n = surface_normal(i);
            let lit = max(dot(n, -ephir_g.light_dir.xyz), 0.0);
            let ambient = mix(ephir_g.ground.rgb, ephir_g.sky.rgb, n.y * 0.5 + 0.5);
            return vec4<f32>(color.rgb * (ambient + ephir_g.light_color.rgb * lit) + ephir_mat.emissive.rgb, color.a);
        }

        """;

    static readonly GroupBinding[][] Groups =
    [
        [new(0, BindingKind.Uniform)],
        [new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler)],
    ];

    /// <summary>Compiles a shader for meshes; what <paramref name="wgsl"/> leaves out is filled in.</summary>
    public static ShaderProgram? Compile(GraphicsDevice device, string wgsl, string name, GroupBinding[] parameters, out string? error) =>
        ShaderProgram.Create(device, SpriteShader.Complete(wgsl, Library), name, [MeshVertex.Layout, MeshInstance.Layout],
            parameters.Length == 0 ? Groups : [.. Groups, parameters], out error);
}
