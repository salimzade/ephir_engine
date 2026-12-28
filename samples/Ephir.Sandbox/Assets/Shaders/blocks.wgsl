// Instanced blocks for the isometric sandbox. Saved edits hot-reload while the game runs.

struct Globals {
    view_proj: mat4x4<f32>,
    light_dir: vec4<f32>, // xyz = direction the light travels
};
@group(0) @binding(0) var<uniform> globals: Globals;

struct VsIn {
    // per vertex (unit cube 0..1)
    @location(0) position: vec3<f32>,
    @location(1) normal: vec3<f32>,
    // per instance
    @location(2) offset: vec3<f32>,
    @location(3) height: f32,
    @location(4) color: vec4<f32>,
};

struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) normal: vec3<f32>,
    @location(1) color: vec4<f32>,
    @location(2) height01: f32,
};

@vertex
fn vs_main(v: VsIn) -> VsOut {
    let world = v.offset + vec3<f32>(v.position.x, v.position.y * v.height, v.position.z);
    var o: VsOut;
    o.position = globals.view_proj * vec4<f32>(world, 1.0);
    o.normal = v.normal;
    o.color = v.color;
    o.height01 = v.position.y;
    return o;
}

@fragment
fn fs_main(i: VsOut) -> @location(0) vec4<f32> {
    let n = normalize(i.normal);
    let diffuse = max(dot(n, -normalize(globals.light_dir.xyz)), 0.0);
    let ambient = 0.42;
    // Cheap ambient occlusion: darker near the ground.
    let ao = mix(0.72, 1.0, i.height01);
    let rgb = i.color.rgb * (ambient + (1.0 - ambient) * diffuse) * ao;
    return vec4<f32>(rgb, 1.0);
}
