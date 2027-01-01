// Burns holes into a mesh or a sprite, with a glowing edge. Use it with the Cutout blend.

struct Params {
    edge: vec4<f32>,   // @color @default(#ff8a2b)
    amount: f32,       // @range(0, 1) @default(0.4) 0: whole, 1: gone
    edge_width: f32,   // @range(0, 0.3) @default(0.08)
    scale: f32,        // @range(1, 40) @default(8) Size of the holes: higher is finer
    animate: u32,      // @toggle Goes back and forth by itself
};
@group(2) @binding(0) var<uniform> params: Params;

fn hash(p: vec2<f32>) -> f32 { return fract(sin(dot(p, vec2<f32>(127.1, 311.7))) * 43758.547); }

fn noise(p: vec2<f32>) -> f32 {
    let cell = floor(p);
    let f = fract(p);
    let s = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(cell), hash(cell + vec2<f32>(1.0, 0.0)), s.x),
               mix(hash(cell + vec2<f32>(0.0, 1.0)), hash(cell + vec2<f32>(1.0, 1.0)), s.x), s.y);
}

@fragment
fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
    let color = base_color(i);
    clip_alpha(color.a);
    var amount = params.amount;
    if (params.animate != 0u) { amount = 0.5 - 0.5 * cos(time()); }
    let n = noise(i.uv * params.scale) * 0.7 + noise(i.uv * params.scale * 2.7) * 0.3;
    let left = n - amount * 1.01;
    if (left < 0.0) { discard; }
    let glow = (1.0 - smoothstep(0.0, params.edge_width + 0.0001, left)) * step(0.001, amount);
    return vec4<f32>(mix(shade(i, color).rgb, params.edge.rgb * 1.5, glow), color.a);
}
