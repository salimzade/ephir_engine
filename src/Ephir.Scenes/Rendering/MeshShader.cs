using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// The WGSL that meshes are drawn with, and the functions that custom mesh shaders build on. Sprites offer the same names
/// (<see cref="SpriteShader"/>), so one shader can work for both.
/// </summary>
static class MeshShader
{
    static readonly string Library = (FogSettings.Wgsl + """

        struct EphirLight { position: vec4<f32>, direction: vec4<f32>, color: vec4<f32>, cone: vec4<f32>, shadow: vec4<f32> };
        struct EphirShadowView { view_proj: mat4x4<f32>, texel: vec4<f32> };
        struct EphirProbe { center: vec4<f32>, half_size: vec4<f32>, eye: vec4<f32> };
        struct EphirGlobals {
            view_proj: mat4x4<f32>,
            sky: vec4<f32>,
            ground: vec4<f32>,
            camera: vec4<f32>,
            counts: vec4<f32>,
            view: vec4<f32>,
            fog_color: vec4<f32>,
            fog: vec4<f32>,
            lights: array<EphirLight, EPHIR_MAX_LIGHTS>,
            shadows: array<EphirShadowView, EPHIR_MAX_SHADOWS>,
            probes: array<EphirProbe, EPHIR_MAX_PROBES>,
        };
        @group(0) @binding(0) var<uniform> ephir_g: EphirGlobals;
        @group(0) @binding(1) var ephir_sun_shadows: texture_depth_2d_array;
        @group(0) @binding(2) var ephir_lamp_shadows: texture_depth_2d_array;
        @group(0) @binding(3) var ephir_shadow_smp: sampler_comparison;
        @group(0) @binding(4) var<storage, read> ephir_joints: array<mat4x4<f32>>;
        @group(0) @binding(5) var ephir_reflections: texture_cube_array<f32>;
        @group(0) @binding(6) var ephir_reflection_smp: sampler;
        @group(0) @binding(7) var<storage, read> ephir_around: array<vec4<f32>>;
        @group(0) @binding(8) var ephir_lightmaps: texture_2d_array<f32>;

        struct EphirMaterial { base_color: vec4<f32>, emissive: vec4<f32>, params: vec4<f32>, surface: vec4<f32>, uv_u: vec4<f32>, uv_v: vec4<f32>, extra: vec4<f32> };
        @group(1) @binding(0) var<uniform> ephir_mat: EphirMaterial;
        @group(1) @binding(1) var ephir_tex: texture_2d<f32>;
        @group(1) @binding(2) var ephir_smp: sampler;
        @group(1) @binding(3) var ephir_surface_map: texture_2d<f32>;
        @group(1) @binding(4) var ephir_normal_map: texture_2d<f32>;
        @group(1) @binding(5) var ephir_occlusion_map: texture_2d<f32>;
        @group(1) @binding(6) var ephir_map_smp: sampler;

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
            @location(12) joints: vec4<u32>,
            @location(13) weights: vec4<f32>,
            @location(14) light: u32,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
            @location(4) mirror: f32,
            @location(5) light: vec3<f32>,
            @location(6) @interpolate(flat) light_kind: f32,
        };
        struct FsIn {
            @builtin(position) position: vec4<f32>,
            @builtin(front_facing) front: bool,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
            @location(4) mirror: f32,
            @location(5) light: vec3<f32>,
            @location(6) @interpolate(flat) light_kind: f32,
        };

        fn time() -> f32 { return ephir_g.camera.w; }
        fn camera_position() -> vec3<f32> { return ephir_g.camera.xyz; }
        // The vertex where the bones put it, still in the model; the same vertex for a mesh without bones.
        fn ephir_skinned(v: VsIn) -> VsIn {
            if (v.n1.w < 0.5) { return v; }
            let first = u32(v.n1.w) - 1u;
            let m = ephir_joints[first + v.joints.x] * v.weights.x + ephir_joints[first + v.joints.y] * v.weights.y
                + ephir_joints[first + v.joints.z] * v.weights.z + ephir_joints[first + v.joints.w] * v.weights.w;
            var o = v;
            o.position = (m * vec4<f32>(v.position, 1.0)).xyz;
            // Normals turn with the inverse transpose, which is this up to its length.
            let side = cross(m[1].xyz, m[2].xyz);
            o.normal = (side * v.normal.x + cross(m[2].xyz, m[0].xyz) * v.normal.y + cross(m[0].xyz, m[1].xyz) * v.normal.z)
                * sign(dot(m[0].xyz, side));
            return o;
        }
        fn project(vertex: VsIn) -> VsOut {
            let v = ephir_skinned(vertex);
            let world = mat4x4<f32>(v.m0, v.m1, v.m2, v.m3) * vec4<f32>(v.position, 1.0);
            let uv1 = vec3<f32>(v.uv, 1.0);
            var o: VsOut;
            o.position = ephir_g.view_proj * world;
            o.uv = vec2<f32>(dot(ephir_mat.uv_u.xyz, uv1), dot(ephir_mat.uv_v.xyz, uv1));
            o.color = v.color * v.tint * ephir_mat.base_color;
            o.normal = mat3x3<f32>(v.n0.xyz, v.n1.xyz, v.n2.xyz) * v.normal;
            o.world = world.xyz;
            o.mirror = v.n0.w;
            o.light = ephir_baked_at(v);
            o.light_kind = v.n2.w;
            return o;
        }
        // What is baked into the vertex: a place in the lightmaps (u, v, page), or the light itself.
        fn ephir_baked_at(v: VsIn) -> vec3<f32> {
            if (v.n2.w > -0.5) { return vec3<f32>(0.0); }
            if (v.n2.w > -1.5) { return vec3<f32>(f32(v.light & 16383u) / 16383.0, f32((v.light >> 14u) & 16383u) / 16383.0, f32(v.light >> 28u)); }
            return vec3<f32>(f32(v.light & 511u), f32((v.light >> 9u) & 511u), f32((v.light >> 18u) & 511u)) * exp2(f32(v.light >> 27u) - 24.0);
        }
        fn base_color_at(i: FsIn, uv: vec2<f32>) -> vec4<f32> { return textureSample(ephir_tex, ephir_smp, uv) * i.color; }
        fn base_color(i: FsIn) -> vec4<f32> { return base_color_at(i, i.uv); }
        fn surface_normal(i: FsIn) -> vec3<f32> {
            let n = ephir_normal(i);
            if (ephir_mat.surface.w > 0.0) { return ephir_bumped(i, n); }
            return n;
        }
        fn ephir_normal(i: FsIn) -> vec3<f32> {
            var n = normalize(i.normal);
            // Double-sided: light the back of a face as if it were a front. Single-sided faces seen are always fronts.
            if (ephir_mat.params.w > 0.5) { n = n * select(-1.0, 1.0, i.front) * i.mirror; }
            return n;
        }
        // The normal map's direction. Which way the texture runs across the surface comes from the neighboring pixels.
        fn ephir_bumped(i: FsIn, n: vec3<f32>) -> vec3<f32> {
            let dp1 = dpdx(i.world);
            let dp2 = dpdy(i.world);
            let du1 = dpdx(i.uv);
            let du2 = dpdy(i.uv);
            let map = textureSample(ephir_normal_map, ephir_map_smp, i.uv).xyz * 2.0 - 1.0;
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

        // The lit share (0..1) of a point p in a shadow map: 9 samples, each smooth over 4 texels.
        fn ephir_lit(sun: bool, layer: i32, p: vec3<f32>, texel: f32) -> f32 {
            var sum = 0.0;
            for (var y = -1; y <= 1; y++) {
                for (var x = -1; x <= 1; x++) {
                    let uv = p.xy + vec2<f32>(f32(x), f32(y)) * texel;
                    if (sun) { sum += textureSampleCompareLevel(ephir_sun_shadows, ephir_shadow_smp, uv, layer, p.z); }
                    else { sum += textureSampleCompareLevel(ephir_lamp_shadows, ephir_shadow_smp, uv, layer, p.z); }
                }
            }
            return sum / 9.0;
        }
        // A point in the world as a place in a shadow map (0..1) and its depth there. It is moved off the surface by about
        // the size of the blur, more where light grazes it, so that a surface doesn't shade itself.
        fn ephir_in_map(view: EphirShadowView, world: vec3<f32>, n: vec3<f32>, l: vec3<f32>, texel: f32) -> vec4<f32> {
            let nl = clamp(dot(n, l), 0.0, 1.0);
            let p = world + (n * (2.5 * sqrt(1.0 - nl * nl)) + l) * texel;
            let c = view.view_proj * vec4<f32>(p, 1.0);
            return vec4<f32>(c.x / c.w * 0.5 + 0.5, 0.5 - c.y / c.w * 0.5, c.z / c.w, c.w);
        }
        // How much of a light gets past everything in its way. l: the way to the light.
        fn ephir_shadow(light: EphirLight, i: FsIn, l: vec3<f32>) -> f32 {
            if (light.shadow.x < 0.0) { return 1.0; }
            let n = ephir_normal(i);
            var first = i32(light.shadow.x);
            var lit = 1.0;
            if (light.direction.w < 0.5) {
                // The finest map the point is in, fading into the next one at its edge, and into no shadow after the last.
                lit = 0.0;
                var rest = 1.0;
                for (var k = first; k < first + i32(light.shadow.y); k++) {
                    let view = ephir_g.shadows[k];
                    let p = ephir_in_map(view, i.world, n, l, view.texel.x);
                    let inside = 1.0 - 2.0 * max(abs(p.x - 0.5), abs(p.y - 0.5));
                    if (inside <= 4.0 * view.texel.y || p.z > 1.0) { continue; }
                    let share = rest * clamp(inside * 10.0, 0.0, 1.0);
                    lit += share * ephir_lit(true, k, p.xyz, view.texel.y);
                    rest -= share;
                    if (rest <= 0.0) { break; }
                }
                lit += rest;
            } else {
                let away = i.world - light.position.xyz;
                var distance = dot(away, light.direction.xyz);
                if (light.direction.w < 1.5) { // a point light: the side of the cube that the point is on
                    let a = abs(away);
                    distance = max(a.x, max(a.y, a.z));
                    if (a.x >= distance) { first += select(1, 0, away.x > 0.0); }
                    else if (a.y >= distance) { first += select(3, 2, away.y > 0.0); }
                    else { first += select(5, 4, away.z > 0.0); }
                }
                let view = ephir_g.shadows[first];
                let p = ephir_in_map(view, i.world, n, l, view.texel.x * max(distance, 0.0));
                if (p.w > 0.0 && p.x > 0.0 && p.x < 1.0 && p.y > 0.0 && p.y < 1.0) {
                    lit = ephir_lit(false, first - EPHIR_CASCADES, p.xyz, view.texel.y);
                }
            }
            return mix(1.0, lit, light.shadow.z);
        }
        fn ephir_ambient(up: f32) -> vec3<f32> { return mix(ephir_g.ground.rgb, ephir_g.sky.rgb, up * 0.5 + 0.5); }

        // The soft light from a side, for a surface that faces it.
        fn ephir_soft(i: FsIn, n: vec3<f32>) -> vec3<f32> {
            if (abs(i.light_kind) < 0.5) { return ephir_ambient(n.y); }
            var light = i.light;
            if (i.light_kind > 0.0) {
                let k = (u32(i.light_kind + 0.5) - 1u) * 3u;
                let d = vec4<f32>(n, 1.0);
                light = vec3<f32>(dot(ephir_around[k], d), dot(ephir_around[k + 1u], d), dot(ephir_around[k + 2u], d));
            } else if (i.light_kind > -1.5) {
                light = textureSampleLevel(ephir_lightmaps, ephir_reflection_smp, i.light.xy, i32(i.light.z + 0.5), 0.0).rgb;
            }
            return max(light, vec3<f32>(0.0)) * ephir_g.ground.w;
        }

        fn ephir_in_cube(way: vec3<f32>, cube: f32, rough: f32) -> vec3<f32> {
            return textureSampleLevel(ephir_reflections, ephir_reflection_smp, vec3<f32>(way.xy, -way.z), i32(cube), rough * EPHIR_ROUGHEST).rgb;
        }
        // What comes from a direction to a surface this rough: from the room around the point, or else from the sky.
        fn ephir_reflected(i: FsIn, way: vec3<f32>, rough: f32) -> vec3<f32> {
            let world = i.world;
            var sum = vec3<f32>(0.0);
            var rest = 1.0;
            // No return or continue in here: Mesa's software Vulkan (llvmpipe) never comes out of the loop then.
            for (var k = 0u; k < u32(ephir_g.counts.z); k++) {
                let probe = ephir_g.probes[k];
                let away = world - probe.center.xyz;
                let room = probe.half_size.xyz - abs(away);
                let share = rest * clamp(min(room.x, min(room.y, room.z)) / probe.half_size.w + 1.0, 0.0, 1.0);
                if (share > 0.0) {
                    var from_eye = way;
                    if (probe.eye.w < 0.0) {
                        // Where the ray meets the walls of the box, seen from where the picture was taken.
                        let bend = select(way, vec3<f32>(0.00001), abs(way) < vec3<f32>(0.00001));
                        let wall = (sign(bend) * probe.half_size.xyz - away) / bend;
                        from_eye = world + way * max(min(wall.x, min(wall.y, wall.z)), 0.0) - probe.eye.xyz;
                    }
                    sum += share * abs(probe.eye.w) * ephir_in_cube(from_eye, probe.center.w, rough);
                    rest -= share;
                }
            }
            if (rest <= 0.0) { return sum; }
            if (ephir_g.sky.w > 0.0) { return sum + rest * ephir_g.sky.w * ephir_in_cube(way, 0.0, rough); }
            return sum + rest * ephir_soft(i, way);
        }

        fn ephir_pbr(i: FsIn, color: vec3<f32>) -> vec3<f32> {
            let map = textureSample(ephir_surface_map, ephir_map_smp, i.uv);
            let open = mix(1.0, textureSample(ephir_occlusion_map, ephir_map_smp, i.uv).r, ephir_mat.extra.x);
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
            var lit = (diffuse * ephir_soft(i, n) + ephir_reflected(i, reflect(-v, n), rough) * (f0 * env.x + env.y)) * open;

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
                lit += (diffuse * (1.0 - f) + highlight) * light.color.rgb * (reach.w * nl * ephir_shadow(light, i, reach.xyz));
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
                var level = max(dot(n, reach.xyz), 0.0) * reach.w * steps;
                if (level <= 0.47) { continue; }
                level *= ephir_shadow(light, i, reach.xyz); // the edge of a shadow is a step too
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
            return apply_fog(i, vec4<f32>(lit + ephir_mat.emissive.rgb, color.a));
        }
        // The color as it looks through the fog between the surface and the camera.
        fn apply_fog(i: FsIn, color: vec4<f32>) -> vec4<f32> {
            return vec4<f32>(ephir_fogged(color.rgb, distance(i.world, ephir_g.camera.xyz), ephir_g.fog_color, ephir_g.fog, ephir_mat.uv_u.w), color.a);
        }

        """).Replace("EPHIR_MAX_LIGHTS", LightSet.Max.ToString())
        .Replace("EPHIR_MAX_SHADOWS", ShadowPlan.MaxViews.ToString()).Replace("EPHIR_CASCADES", ShadowPlan.MaxCascades.ToString())
        .Replace("EPHIR_MAX_PROBES", Components.ReflectionProbe.Max.ToString()).Replace("EPHIR_ROUGHEST", $"{ReflectionMaps.Levels - 1}.0");

    /// <summary><see cref="RenderPart.Light"/>.</summary>
    static readonly VertexLayout LightLayout = new(4, [new(14, VertexFormat.Uint32, 0)]);

    static readonly GroupBinding[][] Groups =
    [
        [new(0, BindingKind.Uniform), new(1, BindingKind.DepthArray), new(2, BindingKind.DepthArray), new(3, BindingKind.ComparisonSampler),
            new(4, BindingKind.ReadOnlyStorage), new(5, BindingKind.CubeArray), new(6, BindingKind.Sampler),
            new(7, BindingKind.ReadOnlyStorage), new(8, BindingKind.TextureArray)],
        [new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler),
            new(3, BindingKind.Texture), new(4, BindingKind.Texture), new(5, BindingKind.Texture), new(6, BindingKind.Sampler)],
    ];

    /// <summary>Compiles a shader for meshes; what <paramref name="wgsl"/> leaves out is filled in.</summary>
    public static ShaderProgram? Compile(GraphicsDevice device, string wgsl, string name, GroupBinding[] parameters, out string? error) =>
        ShaderProgram.Create(device, SpriteShader.Complete(wgsl, Library), name, [MeshVertex.Layout, MeshInstance.Layout, SkinVertex.Layout, LightLayout],
            parameters.Length == 0 ? Groups : [.. Groups, parameters], out error, SpriteShader.Discards(wgsl),
            SpriteShader.MovesVertices(wgsl), SpriteShader.IsRestless(wgsl), custom: wgsl.Length > 0);
}
