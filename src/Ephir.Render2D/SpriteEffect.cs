using System.Text.RegularExpressions;
using Ephir.Graphics;

namespace Ephir.Render2D;

/// <summary>How some sprites of a <see cref="SpriteBatch"/> are drawn differently: with a shader, blending and alpha cutoff of their own.</summary>
public sealed class SpriteEffect
{
    static int _nextId;
    internal int Id { get; } = Interlocked.Increment(ref _nextId);

    /// <summary>From <see cref="SpriteShader.Compile"/>; null for the usual sprite shader.</summary>
    public ShaderProgram? Program { get; init; }
    public BlendMode Blend { get; init; } = BlendMode.Alpha;
    /// <summary>Pixels with alpha below this are discarded.</summary>
    public float AlphaCutoff { get; init; } = 0.5f;
    /// <summary>The shader's own bindings (<c>@group(2)</c>) for a pipeline of <see cref="Program"/>; null when it has none.</summary>
    public Func<RenderPipeline, BindGroup>? Parameters { get; init; }
}

/// <summary>
/// The WGSL that sprites are drawn with, and the functions that custom sprite shaders build on. Meshes offer the same
/// names, so one shader can work for both.
/// </summary>
public static partial class SpriteShader
{
    const string Library = FogSettings.Wgsl + """

        struct EphirGlobals { view_proj: mat4x4<f32>, camera: vec4<f32>, params: vec4<f32>, fog_color: vec4<f32>, fog: vec4<f32> };
        @group(0) @binding(0) var<uniform> ephir_g: EphirGlobals;
        @group(1) @binding(0) var ephir_tex: texture_2d<f32>;
        @group(1) @binding(1) var ephir_smp: sampler;

        struct VsIn {
            @location(0) position: vec3<f32>, // in the world
            @location(1) uv: vec2<f32>,
            @location(2) color: vec4<f32>,
        };
        struct VsOut {
            @builtin(position) position: vec4<f32>,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
        };
        struct FsIn {
            @builtin(position) position: vec4<f32>,
            @builtin(front_facing) front: bool,
            @location(0) uv: vec2<f32>,
            @location(1) color: vec4<f32>,
            @location(2) normal: vec3<f32>,
            @location(3) world: vec3<f32>,
        };

        fn time() -> f32 { return ephir_g.camera.w; }
        fn camera_position() -> vec3<f32> { return ephir_g.camera.xyz; }
        fn project(v: VsIn) -> VsOut {
            var o: VsOut;
            o.position = ephir_g.view_proj * vec4<f32>(v.position, 1.0);
            o.uv = v.uv;
            o.color = v.color;
            o.normal = vec3<f32>(0.0, 0.0, 1.0);
            o.world = v.position;
            return o;
        }
        fn base_color_at(i: FsIn, uv: vec2<f32>) -> vec4<f32> { return textureSample(ephir_tex, ephir_smp, uv) * i.color; }
        fn base_color(i: FsIn) -> vec4<f32> { return base_color_at(i, i.uv); }
        fn surface_normal(i: FsIn) -> vec3<f32> { return i.normal; }
        fn clip_alpha(alpha: f32) { if (alpha < ephir_g.params.x) { discard; } }
        // The color as it looks through the fog between the surface and the camera.
        fn apply_fog(i: FsIn, color: vec4<f32>) -> vec4<f32> {
            return vec4<f32>(ephir_fogged(color.rgb, distance(i.world, ephir_g.camera.xyz), ephir_g.fog_color, ephir_g.fog, ephir_g.params.y), color.a);
        }
        fn shade(i: FsIn, color: vec4<f32>) -> vec4<f32> { return apply_fog(i, color); }

        """;

    static readonly GroupBinding[][] Groups =
    [
        [new(0, BindingKind.Uniform)],
        [new(0, BindingKind.Texture), new(1, BindingKind.Sampler)],
    ];

    /// <summary>Compiles a shader for sprites: <paramref name="wgsl"/> completed by <see cref="Complete"/>.</summary>
    /// <param name="parameters">What the shader declares in <c>@group(2)</c>.</param>
    public static ShaderProgram? Compile(GraphicsDevice device, string wgsl, string name, GroupBinding[] parameters, out string? error) =>
        ShaderProgram.Create(device, Complete(wgsl, Library), name, [SpriteVertex.Layout],
            parameters.Length == 0 ? Groups : [.. Groups, parameters], out error);

    /// <summary>
    /// Puts a library after a shader's own code (so errors name the lines of the file), with the usual <c>vs_main</c> and
    /// <c>fs_main</c> if the shader doesn't have them.
    /// </summary>
    public static string Complete(string wgsl, string library)
    {
        var code = Comments().Replace(wgsl, " ");
        var result = wgsl + "\n" + library;
        if (!VertexMain().IsMatch(code)) result += "@vertex fn vs_main(v: VsIn) -> VsOut { return project(v); }\n";
        if (!FragmentMain().IsMatch(code))
            result += """
                @fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
                    let color = base_color(i);
                    clip_alpha(color.a);
                    return shade(i, color);
                }

                """;
        return result;
    }

    /// <summary>The shader has a fragment function of its own that may leave out pixels.</summary>
    public static bool Discards(string wgsl)
    {
        var code = Comments().Replace(wgsl, " ");
        return FragmentMain().IsMatch(code) && DiscardCall().IsMatch(code);
    }

    /// <summary>The shader has a vertex function of its own.</summary>
    public static bool MovesVertices(string wgsl) => VertexMain().IsMatch(Comments().Replace(wgsl, " "));

    /// <summary>The shader reads something that changes by itself: the time or the camera.</summary>
    public static bool IsRestless(string wgsl) => Restless().IsMatch(Comments().Replace(wgsl, " "));

    [GeneratedRegex(@"\b(time\s*\(|camera_position\b|ephir_)")]
    private static partial Regex Restless();
    [GeneratedRegex(@"\b(discard|clip_alpha)\b")]
    private static partial Regex DiscardCall();
    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
    [GeneratedRegex(@"\bfn\s+vs_main\b")]
    private static partial Regex VertexMain();
    [GeneratedRegex(@"\bfn\s+fs_main\b")]
    private static partial Regex FragmentMain();
}
