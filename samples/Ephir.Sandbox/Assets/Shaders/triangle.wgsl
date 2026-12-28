// Ephir sandbox shader. Edit and save this file while the game runs:
// it reloads instantly. If it doesn't compile, the previous version keeps running.

struct Globals {
    time: f32,
    aspect: f32,
    _pad: vec2<f32>,
};

@group(0) @binding(0) var<uniform> globals: Globals;

struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec3<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) index: u32) -> VsOut {
    // No vertex buffer yet: the triangle is generated from the vertex index.
    var positions = array<vec2<f32>, 3>(
        vec2<f32>( 0.0,   0.6),
        vec2<f32>(-0.52, -0.3),
        vec2<f32>( 0.52, -0.3),
    );
    var colors = array<vec3<f32>, 3>(
        vec3<f32>(1.0, 0.35, 0.3),
        vec3<f32>(0.3, 1.0, 0.45),
        vec3<f32>(0.3, 0.5, 1.0),
    );

    let a = globals.time * 0.8;
    let rotation = mat2x2<f32>(cos(a), sin(a), -sin(a), cos(a));
    var p = rotation * positions[index];
    p.x = p.x / globals.aspect; // keep the triangle undistorted when the window is resized

    var out: VsOut;
    out.position = vec4<f32>(p, 0.0, 1.0);
    out.color = colors[index];
    return out;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let pulse = 0.85 + 0.15 * sin(globals.time * 3.0);
    return vec4<f32>(in.color * pulse, 1.0);
}
