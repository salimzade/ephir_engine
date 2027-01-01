using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Render2D;

/// <summary>
/// Fog by distance from the camera, as shaders read it. The default has none. Shaders put <see cref="Wgsl"/> in their
/// code and two <c>vec4</c>s, <see cref="Color"/> and <see cref="Params"/>, in their uniforms.
/// </summary>
public readonly struct FogSettings
{
    /// <summary>rgb: color, w: 0 none, 1 linear, 2 exponential.</summary>
    public Vector4 Color { get; private init; }
    /// <summary>Linear: start and 1 / length. Exponential: density.</summary>
    public Vector4 Params { get; private init; }

    /// <summary>Nothing up to <paramref name="start"/>, only fog from <paramref name="end"/> on.</summary>
    public static FogSettings Linear(Color color, float start, float end) => new()
    {
        Color = new Vector4(color.R, color.G, color.B, 1),
        Params = new Vector4(start, 1f / MathF.Max(end - start, 1e-3f), 0, 0),
    };

    /// <summary>Thickens smoothly and never quite hides everything. 63% is fog at a distance of 1 / <paramref name="density"/>.</summary>
    public static FogSettings Exponential(Color color, float density) => new()
    {
        Color = new Vector4(color.R, color.G, color.B, 2),
        Params = new Vector4(MathF.Max(density, 0), 0, 0, 0),
    };

    /// <summary>How much of what is this far away is hidden, 0..1. The same as <c>ephir_fog_at</c> in <see cref="Wgsl"/>.</summary>
    public float At(float distance)
    {
        if (Color.W < 0.5f) return 0;
        if (Color.W < 1.5f) return Math.Clamp((distance - Params.X) * Params.Y, 0, 1);
        float f = distance * Params.X;
        return 1 - MathF.Exp(-f * f);
    }

    /// <summary><c>ephir_fogged</c>: a color as it looks through the fog. Light that is added (1) fades to nothing instead.</summary>
    public const string Wgsl = """

        fn ephir_fog_at(distance: f32, fog_color: vec4<f32>, fog: vec4<f32>) -> f32 {
            if (fog_color.w < 0.5) { return 0.0; }
            if (fog_color.w < 1.5) { return clamp((distance - fog.x) * fog.y, 0.0, 1.0); }
            let f = distance * fog.x;
            return 1.0 - exp(-f * f);
        }
        fn ephir_fogged(color: vec3<f32>, distance: f32, fog_color: vec4<f32>, fog: vec4<f32>, added: f32) -> vec3<f32> {
            return mix(color, fog_color.rgb * (1.0 - added), ephir_fog_at(distance, fog_color, fog));
        }

        """;
}
