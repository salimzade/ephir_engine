using Ephir.Graphics;

namespace Ephir.Scenes.Components;

public enum SkyType
{
    /// <summary>The camera's background color.</summary>
    Background,
    /// <summary>From the color above over the one at the horizon to the ground, with the sun.</summary>
    Gradient,
    /// <summary>An image of everything around.</summary>
    Panorama,
}

public enum AmbientType
{
    /// <summary>What the sky gives off.</summary>
    Sky,
    /// <summary>Colors of your choice.</summary>
    Colors,
}

public enum FogMode
{
    None,
    /// <summary>Between two distances.</summary>
    Linear,
    /// <summary>Thicker and thicker, as in nature.</summary>
    Exponential,
}

/// <summary>
/// What surrounds a scene: the sky, the soft light from all around that reaches meshes also in the shade, and fog. The
/// first active one in the scene counts; without any, there is the camera's background and a fixed soft light.
/// Sky and fog need a perspective camera.
/// </summary>
[ComponentMenu("Rendering/Environment")]
public sealed class SceneEnvironment : Component
{
    [Tooltip("Background: the camera's color. Gradient: colors with a sun. Panorama: an image of everything around. Orthographic cameras always show their background.")]
    public SkyType Sky = SkyType.Gradient;

    [VisibleIf(nameof(Sky), SkyType.Gradient), Tooltip("Straight up.")]
    public Color SkyColor = new(0.2f, 0.4f, 0.76f);

    [VisibleIf(nameof(Sky), SkyType.Gradient)]
    public Color HorizonColor = new(0.66f, 0.77f, 0.87f);

    [VisibleIf(nameof(Sky), SkyType.Gradient), Tooltip("Below the horizon. It also lights what faces down.")]
    public Color GroundColor = new(0.22f, 0.2f, 0.18f);

    [VisibleIf(nameof(Sky), SkyType.Gradient), Range(0, 20), Tooltip("Width of the sun, in degrees. It stands where the brightest directional light comes from. 0 = no sun.")]
    public float SunSize = 3f;

    [VisibleIf(nameof(Sky), SkyType.Panorama), Asset(".hdr", ".png", ".jpg", ".jpeg", ".bmp", ".tga"), Tooltip("An equirectangular image, twice as wide as high: the horizon in the middle, straight up at the top edge. A .hdr file has the true brightness of its lamps and its sun.")]
    public string Panorama = "";

    [VisibleIf(nameof(Sky), SkyType.Panorama), Range(0, 360), Tooltip("Turns the image around the vertical axis, in degrees.")]
    public float SkyRotation;

    [VisibleIf(nameof(Sky), SkyType.Gradient, SkyType.Panorama), Range(0, 4), Tooltip("Brightness of the sky, and of the light from it.")]
    public float SkyBrightness = 1f;

    [Tooltip("The soft light from all around. Sky: the colors of the sky. Colors: your own.")]
    public AmbientType Ambient = AmbientType.Sky;

    [VisibleIf(nameof(Ambient), AmbientType.Colors), Tooltip("Lights what faces up.")]
    public Color AmbientSky = new(0.42f, 0.47f, 0.56f);

    [VisibleIf(nameof(Ambient), AmbientType.Colors), Tooltip("Lights what faces down.")]
    public Color AmbientGround = new(0.2f, 0.18f, 0.16f);

    [Range(0, 4), Tooltip("Strength of the soft light. 0 = the shade is black.")]
    public float AmbientIntensity = 1f;

    [VisibleIf(nameof(Sky), SkyType.Gradient, SkyType.Panorama), Tooltip("Metal and smooth surfaces reflect the sky. Inside rooms, add a Reflection Probe. Only materials with PBR shading.")]
    public bool Reflections;

    [VisibleIf(nameof(Sky), SkyType.Gradient, SkyType.Panorama), VisibleIf(nameof(Reflections), true), Range(0, 4)]
    public float ReflectionIntensity = 1f;

    [Tooltip("Hides what is far away. Linear: between two distances. Exponential: thicker and thicker.")]
    public FogMode Fog = FogMode.None;

    [VisibleIf(nameof(Fog), FogMode.Linear, FogMode.Exponential), Tooltip("Looks best close to the color of the horizon.")]
    public Color FogColor = new(0.66f, 0.77f, 0.87f);

    [VisibleIf(nameof(Fog), FogMode.Linear), Tooltip("Distance from the camera where the fog begins, in world units.")]
    public float FogStart = 20f;

    [VisibleIf(nameof(Fog), FogMode.Linear), Tooltip("Distance from the camera where there is nothing but fog.")]
    public float FogEnd = 120f;

    [VisibleIf(nameof(Fog), FogMode.Exponential), Range(0, 0.2f), Tooltip("0.02: most of what is 50 units away is hidden. 0.01: 100 units.")]
    public float FogDensity = 0.015f;

    [VisibleIf(nameof(Fog), FogMode.Linear, FogMode.Exponential), Range(0, 1), Tooltip("How much of the sky near the horizon the fog covers, so that far things fade into it. 0 = none.")]
    public float FogOnSky = 1f;

    /// <summary>Adds an entity with a blue sky and its light, and without fog.</summary>
    public static SceneEnvironment Create(Scene scene) => scene.CreateEntity("Environment").AddComponent<SceneEnvironment>();
}
