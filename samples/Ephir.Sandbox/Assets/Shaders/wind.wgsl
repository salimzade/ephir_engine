// Leaves that sway: moves the vertices and leaves the rest to the engine, which draws them as usual.

struct Params {
    strength: f32,  // @range(0, 0.5) @default(0.08) How far they move
    speed: f32,     // @range(0, 5) @default(1.5)
};
@group(2) @binding(0) var<uniform> params: Params;

@vertex
fn vs_main(v: VsIn) -> VsOut {
    var moved = v;
    let t = time() * params.speed;
    let sway = vec3<f32>(sin(t + v.position.y * 2.0), 0.0, cos(t * 0.7 + v.position.x * 2.0));
    moved.position += sway * params.strength * (0.5 + v.position.y);
    return project(moved);
}
