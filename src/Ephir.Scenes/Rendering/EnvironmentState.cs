using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>The colors of a sky without an image.</summary>
readonly record struct SkyGradient(Vector3 Top, Vector3 Horizon, Vector3 Ground)
{
    /// <summary>The color in a direction; <paramref name="y"/> is its height, -1 to 1. The same as <c>gradient</c> in <see cref="SkyFeature"/>.</summary>
    public Vector3 At(float y)
    {
        if (y >= 0) return Vector3.Lerp(Top, Horizon, (1 - y) * (1 - y));
        float t = Math.Clamp(-y / 0.15f, 0, 1);
        return Vector3.Lerp(Horizon, Ground, t * t * (3 - 2 * t));
    }

    /// <summary>The light that reaches a surface facing up, and one facing down.</summary>
    public (Vector3 Sky, Vector3 Ground) Ambient()
    {
        const int steps = 32;
        Vector3 sky = default, ground = default;
        for (int i = 0; i < steps; i++)
        {
            float y = (i + 0.5f) / steps; // light from straight ahead counts most
            sky += At(y) * (2 * y / steps);
            ground += At(-y) * (2 * y / steps);
        }
        return (sky, ground);
    }
}

/// <summary>The surroundings that a frame is drawn with, from the scene's <see cref="SceneEnvironment"/>.</summary>
sealed class EnvironmentState
{
    /// <summary>A cool sky and a dark ground below, for scenes without an environment.</summary>
    static readonly Vector3 DefaultSky = new(0.42f, 0.47f, 0.56f), DefaultGround = new(0.2f, 0.18f, 0.16f);

    public Vector3 AmbientSky { get; private set; }
    public Vector3 AmbientGround { get; private set; }
    public FogSettings Fog { get; private set; }
    /// <summary>0..1: how much of the sky at the horizon the fog covers.</summary>
    public float FogOnSky { get; private set; }

    public bool DrawsSky { get; private set; }
    public SkyGradient Gradient { get; private set; }
    /// <summary>Width of the sun in degrees; 0 = none.</summary>
    public float SunSize { get; private set; }
    /// <summary>Drawn instead of the gradient.</summary>
    public Texture2D? Panorama { get; private set; }
    /// <summary>In turns.</summary>
    public float PanoramaRotation { get; private set; }
    public float Brightness { get; private set; }

    /// <summary>Smooth surfaces show the sky. Also set with a camera that doesn't.</summary>
    public bool ReflectsSky { get; private set; }
    public float ReflectionIntensity { get; private set; }

    /// <param name="background">The camera's background.</param>
    /// <param name="textures">For panoramas; null leaves them out.</param>
    public void Collect(Scene scene, Color background, bool perspective, TextureCache? textures)
    {
        (AmbientSky, AmbientGround) = (DefaultSky, DefaultGround);
        (Fog, FogOnSky, DrawsSky, SunSize, Panorama, PanoramaRotation, Brightness) = (default, 0, false, 0, null, 0, 1);
        (ReflectsSky, ReflectionIntensity) = (false, 0);
        var behind = Rgb(background);
        Gradient = new SkyGradient(behind, behind, behind);

        SceneEnvironment? e = null;
        foreach (var found in scene.ComponentsOf<SceneEnvironment>())
            if (found.IsActive && !found.IsRemoved) { e = found; break; }
        if (e is null) return;

        var light = (Sky: behind, Ground: behind * 0.5f);
        if (e.Sky == SkyType.Panorama && textures?.Get(e.Panorama) is { } image)
        {
            Panorama = image;
            PanoramaRotation = e.SkyRotation / 360f;
            light = textures.PanoramaLight(e.Panorama);
        }
        else if (e.Sky == SkyType.Gradient)
        {
            Gradient = new SkyGradient(Rgb(e.SkyColor), Rgb(e.HorizonColor), Rgb(e.GroundColor));
            SunSize = Math.Clamp(e.SunSize, 0, 90);
            light = Gradient.Ambient();
        }
        bool hasSky = Panorama is not null || e.Sky == SkyType.Gradient;
        if (hasSky) Brightness = MathF.Max(e.SkyBrightness, 0);
        ReflectionIntensity = MathF.Max(e.ReflectionIntensity, 0);
        ReflectsSky = hasSky && e.Reflections && ReflectionIntensity > 0;

        float intensity = MathF.Max(e.AmbientIntensity, 0);
        (AmbientSky, AmbientGround) = e.Ambient == AmbientType.Colors
            ? (Rgb(e.AmbientSky) * intensity, Rgb(e.AmbientGround) * intensity)
            : (light.Sky * (intensity * Brightness), light.Ground * (intensity * Brightness));

        // Parallel rays all show the same spot of the sky, and how far an orthographic camera stands away means nothing.
        if (!perspective) return;
        Fog = e.Fog switch
        {
            FogMode.Linear => FogSettings.Linear(e.FogColor, e.FogStart, e.FogEnd),
            FogMode.Exponential => FogSettings.Exponential(e.FogColor, e.FogDensity),
            _ => default,
        };
        if (e.Fog != FogMode.None) FogOnSky = Math.Clamp(e.FogOnSky, 0, 1);
        DrawsSky = hasSky || FogOnSky > 0;
    }

    static Vector3 Rgb(Color c) => new(c.R, c.G, c.B);

    /// <summary>The light from a panorama on a surface facing up, and one facing down.</summary>
    /// <param name="rgba">Its pixels (sRGB), top row first.</param>
    internal static (Vector3 Sky, Vector3 Ground) LightOf(byte[] rgba, int width, int height) =>
        LightOf(width, height, i => Rgb(Color.FromSrgb(rgba[i], rgba[i + 1], rgba[i + 2])));

    internal static (Vector3 Sky, Vector3 Ground) LightOf(HdrImage image)
    {
        int level = 0;
        while (level < image.Levels.Length - 1 && image.Height >> level > 64) level++;
        var p = image.Levels[level];
        return LightOf(Math.Max(image.Width >> level, 1), Math.Max(image.Height >> level, 1), i => new Vector3((float)p[i], (float)p[i + 1], (float)p[i + 2]));
    }

    /// <param name="pixel">The light of a pixel, by four times its index.</param>
    static (Vector3 Sky, Vector3 Ground) LightOf(int width, int height, Func<int, Vector3> pixel)
    {
        Vector3 sky = default, ground = default;
        float skyWeight = 0, groundWeight = 0;
        for (int row = 0; row < height; row++)
        {
            var (sin, cos) = MathF.SinCos((row + 0.5f) / height * MathF.PI); // cos: height of the direction; sin: size of the row
            Vector3 sum = default;
            for (int x = 0; x < width; x++)
            {
                int i = (row * width + x) * 4;
                sum += pixel(i);
            }
            float weight = MathF.Abs(cos) * sin;
            if (cos > 0) (sky, skyWeight) = (sky + sum / width * weight, skyWeight + weight);
            else (ground, groundWeight) = (ground + sum / width * weight, groundWeight + weight);
        }
        return (skyWeight > 0 ? sky / skyWeight : sky, groundWeight > 0 ? ground / groundWeight : ground);
    }
}
