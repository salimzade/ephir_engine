using Ephir.Graphics;

namespace Ephir.Scenes.Components;

public enum ToneMapping
{
    /// <summary>What is brighter than white becomes white.</summary>
    None,
    /// <summary>Colors stay as they are, only very bright light is rolled off softly.</summary>
    Neutral,
    /// <summary>Like film: more contrast, and bright colors fade to white.</summary>
    Filmic,
}

/// <summary>
/// What happens to the whole picture once the scene is drawn: glow around bright things, exposure and colors, dark
/// corners, smooth edges. The first active one in the scene counts. UI, text that is always on top and scene fades are
/// drawn afterwards and keep their colors. Shaders of your own join in with <see cref="ScreenEffect"/>.
/// </summary>
[ComponentMenu("Rendering/Post-Processing")]
public sealed class PostProcessing : Component
{
    [Tooltip("How light brighter than white fits on the screen. None: it is cut off. Neutral: colors stay, only bright light is softened. Filmic: more contrast, bright colors fade to white.")]
    public ToneMapping ToneMapping = ToneMapping.Neutral;

    [Range(-5, 5), Tooltip("Brightness in steps, as on a camera: +1 is twice as bright, -1 half.")]
    public float Exposure;

    [Tooltip("A glow around what is bright.")]
    public bool Bloom = true;

    [VisibleIf(nameof(Bloom), true), Range(0, 2), Tooltip("Strength of the glow.")]
    public float BloomIntensity = 0.5f;

    [VisibleIf(nameof(Bloom), true), Range(0, 4), Tooltip("How bright something must be to glow. 1: only what is brighter than white, such as lamps, highlights and strong Emissive colors. 0: everything glows a little.")]
    public float BloomThreshold = 1f;

    [VisibleIf(nameof(Bloom), true), Range(0, 1), Tooltip("How far the glow reaches.")]
    public float BloomSpread = 0.7f;

    [Range(-100, 100), Tooltip("Below 0: cooler, bluer. Above 0: warmer, more orange.")]
    public float Temperature;

    [Range(-100, 100), Tooltip("Below 0: greener. Above 0: more magenta.")]
    public float Tint;

    [Tooltip("Multiplies every color, like a colored glass in front of the camera.")]
    public Color Filter = Color.White;

    [Range(0, 2), Tooltip("1: as it is. Less: flatter. More: darker shadows and brighter light.")]
    public float Contrast = 1f;

    [Range(0, 2), Tooltip("1: as it is. 0: black and white.")]
    public float Saturation = 1f;

    [Tooltip("Shades the corners of the picture.")]
    public bool Vignette;

    [VisibleIf(nameof(Vignette), true), Range(0, 1), Tooltip("How much of the picture is covered in the very corners.")]
    public float VignetteIntensity = 0.4f;

    [VisibleIf(nameof(Vignette), true), Range(0, 1), Tooltip("How far it reaches from the corners towards the middle.")]
    public float VignetteSoftness = 0.7f;

    [VisibleIf(nameof(Vignette), true)]
    public Color VignetteColor = Color.Black;

    [Label("FXAA"), Tooltip("Smooths jagged edges. Turn it off for crisp pixel art.")]
    public bool Fxaa = true;

    /// <summary>Adds an entity with soft bright light, a light glow and smooth edges.</summary>
    public static PostProcessing Create(Scene scene) => scene.CreateEntity("Post-Processing").AddComponent<PostProcessing>();
}

public enum ScreenEffectStage
{
    /// <summary>On the light of the scene, which can be brighter than white. What the effect makes bright glows.</summary>
    BeforeBloom,
    /// <summary>On the finished colors, from 0 to 1.</summary>
    AfterColors,
}

/// <summary>
/// Draws the whole picture through a material's shader: outlines, a hit flash, heat haze, an old monitor. Several in a
/// scene run one after another, in the order of the hierarchy, before or after the steps of <see cref="PostProcessing"/>.
/// It also works without one.
/// </summary>
[ComponentMenu("Rendering/Screen Effect")]
public sealed class ScreenEffect : Component
{
    [Asset(Scenes.Material.Extension), Tooltip("A material whose shader draws the picture (Assets › New › Screen Effect makes one). Of its settings only the shader, its parameters and Color count.")]
    public string Material = "";

    [Tooltip("Before Bloom: on the light of the scene; what the effect makes brighter than white glows. After Colors: on the finished picture.")]
    public ScreenEffectStage Stage = ScreenEffectStage.AfterColors;

    Material? _own;

    /// <summary>A copy of the material for this effect alone, made on the first call. It isn't saved with the scene.</summary>
    public Material OwnMaterial() => _own ??= (Materials.Get(Material) ?? new Material()).Clone();

    internal Material? Look => Materials.Pick(_own, Material);
}
