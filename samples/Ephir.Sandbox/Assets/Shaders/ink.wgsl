// Draws ink lines around things, for a Screen Effect: where the distance from the camera jumps, there is an edge.

struct Params {
    ink: vec4<f32>,      // @color @default(#2a1c2e)
    width: f32,          // @range(0.5, 4) @default(1.5) In pixels of a picture 1080 high
    sensitivity: f32,    // @range(0, 1) @default(0.6) Higher finds smaller steps
    fade: f32,           // @range(5, 200) @default(60) Lines farther away than this are gone
};
@group(2) @binding(0) var<uniform> params: Params;

// How far the surface bends away between two opposite neighbors. On a flat one, however steep, 1 / distance changes evenly: 0.
fn bend(uv: vec2<f32>, step: vec2<f32>, here: f32) -> f32 {
    return abs(here / screen_depth(uv - step) + here / screen_depth(uv + step) - 2.0);
}

@fragment
fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
    let color = base_color(i);
    let pixel = max(params.width * screen_size().y / 1080.0, 1.0) / screen_size();
    let here = screen_depth(i.uv);
    let edge = max(bend(i.uv, vec2<f32>(pixel.x, 0.0), here), bend(i.uv, vec2<f32>(0.0, pixel.y), here));
    let limit = mix(0.3, 0.02, params.sensitivity);
    let line = smoothstep(limit, limit * 2.0, edge) * clamp(1.0 - here / params.fade, 0.0, 1.0);
    return vec4<f32>(mix(color.rgb, params.ink.rgb, line * params.ink.a), 1.0);
}
