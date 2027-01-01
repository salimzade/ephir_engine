using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// The WGSL that meshes are drawn with, and the functions that custom mesh shaders build on. Sprites offer the same names
/// (<see cref="SpriteShader"/>), so one shader can work for both.
/// </summary>
static class MeshShader
{
    static readonly string Library = """

        struct EphirLight { position: vec4<f32>, direction: vec4<f32>, color: vec4<f32>, cone: vec4<f32> };
        struct EphirGlobals {
            view_proj: mat4x4<f32>,
            sky: vec4<f32>,
            ground: vec4<f32>,
            camera: vec4<f32>,
            counts: vec4<f32>,
            view: vec4<f32>,
            lights: array<EphirLight, EPHIR_MAX_LIGHTS>,
        };
        @group(0) @binding(0) var<uniform> ephir_g: EphirGlobals;

        struct EphirMaterial { base_color: vec4<f32>, emissive: vec4<f32>, params: vec4<f32>, surface: vec4<f32>, uv_u: vec4<f32>, uv_v: vec4<f32> };
        @group(1) @binding(0) var<uniform> ephir_mat: EphirMaterial;
        @group(1) @binding(1) var ephir_tex: texture_2d<f32>;
        @group(1) @binding(2) var ephir_smp: sampler;
        @group(1) @binding(3) var ephir_surface_map: texture_2d<f32>;
        @group(1) @binding(4) var ephir_normal_map: texture_2d<f32>;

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
            var n = normalize(i.normal);
            // Double-sided: light the back of a face as if it were a front. Single-sided faces seen are always fronts.
            if (ephir_mat.params.w > 0.5) { n = n * select(-1.0, 1.0, i.front) * i.mirror; }
            if (ephir_mat.surface.w > 0.0) { return ephir_bumped(i, n); }
            return n;
        }
        // The normal map's direction. Which way the texture runs across the surface comes from the neighboring pixels.
        fn ephir_bumped(i: FsIn, n: vec3<f32>) -> vec3<f32> {
            let dp1 = dpdx(i.world);
            let dp2 = dpdy(i.world);
            let du1 = dpdx(i.uv);
            let du2 = dpdy(i.uv);
            let map = textureSample(ephir_normal_map, ephir_smp, i.uv).xyz * 2.0 - 1.0;
            let a = cross(dp2, n);
            let b = cross(n, dp1);
            let turn = sign(dot(dp1, a));
            let u = (a * du1.x + b * du2.x) * turn;
            let v = (a * du1.y + b * du2.y) * turn;
            let size = max(dot(u, u), dot(v, v));
            if (size <= 0.0) { return n; } // no texture coordinates
            let bump = map.xy * ephir_mat.surface.w * inverseSqrt(size);
            return normalize(u * bump.x - v * bump.y + n * map.z); // green points up the image, v down
        }
        fn clip_alpha(alpha: f32) { if (ephir_mat.params.y > 0.5 && alpha < ephir_mat.params.x) { discard; } }
        // How much of a light reaches a point (w), and the way to the light (xyz).
        fn ephir_reach(light: EphirLight, world: vec3<f32>) -> vec4<f32> {
            if (light.direction.w < 0.5) { return vec4<f32>(-light.direction.xyz, 1.0); }
            let to = light.position.xyz - world;
            let q = dot(to, to) / (light.position.w * light.position.w);
            if (q >= 1.0) { return vec4<f32>(0.0, 1.0, 0.0, 0.0); }
            let l = to / max(length(to), 0.0001);
            var reach = (1.0 - q) * (1.0 - q) / (1.0 + 8.0 * q); // bright near the light, nothing at its range
            if (light.direction.w > 1.5) {
                let cone = clamp(dot(-l, light.direction.xyz) * light.cone.x + light.cone.y, 0.0, 1.0);
                reach *= cone * cone;
            }
            return vec4<f32>(l, reach);
        }
        fn ephir_ambient(up: f32) -> vec3<f32> { return mix(ephir_g.ground.rgb, ephir_g.sky.rgb, up * 0.5 + 0.5); }

        fn ephir_pbr(i: FsIn, color: vec3<f32>) -> vec3<f32> {
            let map = textureSample(ephir_surface_map, ephir_smp, i.uv);
            let metallic = ephir_mat.surface.x * map.b;
            let rough = clamp(ephir_mat.surface.y * map.g, 0.05, 1.0);
            let n = surface_normal(i);
            let v = ephir_to_camera(i);
            let nv = max(dot(n, v), 0.001);
            let diffuse = color * (1.0 - metallic);
            let f0 = mix(vec3<f32>(0.04), color, metallic);
            let a = rough * rough;

            // The sky and the ground: light from all around, and their blurry reflection (fit by Karis, "Mobile BRDF").
            let r = vec4<f32>(-1.0, -0.0275, -0.572, 0.022) * rough + vec4<f32>(1.0, 0.0425, 1.04, -0.04);
            let a004 = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
            let env = vec2<f32>(-1.04, 1.04) * a004 + r.zw;
            var lit = diffuse * ephir_ambient(n.y) + ephir_ambient(reflect(-v, n).y) * (f0 * env.x + env.y);

            for (var k = 0u; k < u32(ephir_g.counts.x); k++) {
                let light = ephir_g.lights[k];
                let reach = ephir_reach(light, i.world);
                let nl = dot(n, reach.xyz);
                if (reach.w <= 0.0 || nl <= 0.0) { continue; }
                let h = normalize(reach.xyz + v);
                let nh = max(dot(n, h), 0.0);
                let f = f0 + (1.0 - f0) * pow(1.0 - max(dot(v, h), 0.0), 5.0);
                let d = nh * nh * (a * a - 1.0) + 1.0;
                // GGX highlights. Lights have no 1/pi: a white surface facing a light of 1 is white.
                let highlight = f * (a * a / (d * d) * 0.5 / mix(2.0 * nl * nv, nl + nv, a));
                lit += (diffuse * (1.0 - f) + highlight) * light.color.rgb * (reach.w * nl);
            }
            return lit;
        }

        fn ephir_toon(i: FsIn, color: vec3<f32>) -> vec3<f32> {
            let n = surface_normal(i);
            let v = ephir_to_camera(i);
            let steps = ephir_mat.surface.z;
            let a = max(ephir_mat.surface.y * ephir_mat.surface.y, 0.01);
            let shine = max(1.0 - 1.5 * ephir_mat.surface.y, 0.0);
            var lit = color * ephir_ambient(0.5); // the same all around: flat
            for (var k = 0u; k < u32(ephir_g.counts.x); k++) {
                let light = ephir_g.lights[k];
                let reach = ephir_reach(light, i.world);
                let level = max(dot(n, reach.xyz), 0.0) * reach.w * steps;
                let step = (floor(level) + smoothstep(0.47, 0.53, fract(level))) / steps;
                if (step <= 0.0) { continue; }
                let nh = max(dot(n, normalize(reach.xyz + v)), 0.0);
                let highlight = smoothstep(0.45, 0.55, pow(nh, 2.0 / (a * a))) * shine;
                lit += (color + highlight) * light.color.rgb * step;
            }
            return lit;
        }

        // The way to the camera. An orthographic one sees everything from the same side.
        fn ephir_to_camera(i: FsIn) -> vec3<f32> {
            if (ephir_g.counts.y > 0.5) { return ephir_g.view.xyz; }
            return normalize(ephir_g.camera.xyz - i.world);
        }

        fn shade(i: FsIn, color: vec4<f32>) -> vec4<f32> {
            let shading = ephir_mat.params.z;
            var lit = color.rgb;
            if (shading < 0.5) { lit = ephir_pbr(i, color.rgb); }
            else if (shading < 1.5) { lit = ephir_toon(i, color.rgb); }
            return vec4<f32>(lit + ephir_mat.emissive.rgb, color.a);
        }

        """.Replace("EPHIR_MAX_LIGHTS", LightSet.Max.ToString());

    static readonly GroupBinding[][] Groups =
    [
        [new(0, BindingKind.Uniform)],
        [new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler),
            new(3, BindingKind.Texture), new(4, BindingKind.Texture)],
    ];

    /// <summary>Compiles a shader for meshes; what <paramref name="wgsl"/> leaves out is filled in.</summary>
    public static ShaderProgram? Compile(GraphicsDevice device, string wgsl, string name, GroupBinding[] parameters, out string? error) =>
        ShaderProgram.Create(device, SpriteShader.Complete(wgsl, Library), name, [MeshVertex.Layout, MeshInstance.Layout],
            parameters.Length == 0 ? Groups : [.. Groups, parameters], out error);
}
