// Water for a flat mesh: two layers of ripples that glitter, and a rim of sky when looking along it.

struct Params {
    deep: vec4<f32>,     // @color @default(#1d5f8a) Looking straight down
    shallow: vec4<f32>,  // @color @default(#8fd3e8) Looking along the surface
    wave_scale: f32,     // @range(0.2, 10) @default(2.2) How many waves per unit
    speed: f32,          // @range(0, 4) @default(1) How fast they move
    glitter: f32,        // @range(0, 2) @default(0.6) Light on the crests
};
@group(2) @binding(0) var<uniform> params: Params;

fn waves(p: vec2<f32>, t: f32) -> f32 {
    return sin(p.x * 1.7 + t) * sin(p.y * 1.3 - t * 0.8) + 0.5 * sin((p.x + p.y) * 2.9 - t * 1.7) * sin((p.x - p.y) * 2.3 + t);
}

@fragment
fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
    let p = i.world.xz * params.wave_scale;
    let t = time() * params.speed;
    let to_camera = normalize(camera_position() - i.world);
    let facing = clamp(dot(to_camera, surface_normal(i)), 0.0, 1.0);
    var color = mix(params.shallow, params.deep, facing) * base_color(i);
    let crest = smoothstep(0.75, 1.2, waves(p, t));
    color = vec4<f32>(color.rgb + crest * params.glitter, color.a);
    return shade(i, color);
}
