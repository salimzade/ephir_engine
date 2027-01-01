using System.Numerics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

enum PostStepKind
{
    /// <summary>A <see cref="ScreenEffect"/>.</summary>
    Effect,
    /// <summary>Makes the glow, which <see cref="Colors"/> adds.</summary>
    Bloom,
    /// <summary>From light to the colors of a screen: glow, exposure, color correction, tone mapping, vignette.</summary>
    Colors,
    Fxaa,
    /// <summary>Soft shade in corners.</summary>
    Occlusion,
    /// <summary>Smooth edges from several frames.</summary>
    Taa,
    /// <summary>Looks how bright the picture is, for the exposure, and how far away its middle.</summary>
    Adapt,
    DepthOfField,
}

readonly record struct PostStep(PostStepKind Kind, Material? Material = null);

/// <summary>What a frame's picture goes through, from the scene's <see cref="PostProcessing"/> and <see cref="ScreenEffect"/>s.</summary>
sealed class PostState
{
    readonly List<PostStep> _steps = [];
    readonly List<Material> _after = [];

    /// <summary>In the order they run. Empty: the scene is drawn straight to its target.</summary>
    public IReadOnlyList<PostStep> Steps => _steps;
    public bool IsActive => _steps.Count > 0;

    public ToneMapping ToneMapping { get; private set; }
    /// <summary>Exposure, white balance and filter: linear RGB columns in, linear RGB out (row vectors).</summary>
    public Matrix4x4 ColorMatrix { get; private set; }
    public float Contrast { get; private set; }
    public float Saturation { get; private set; }
    public float BloomIntensity { get; private set; }
    public float BloomThreshold { get; private set; }
    public float BloomSpread { get; private set; }
    /// <summary>w: intensity.</summary>
    public Vector4 Vignette { get; private set; }
    public float VignetteSoftness { get; private set; }

    public float OcclusionRadius { get; private set; }
    public float OcclusionIntensity { get; private set; }
    public bool AutoExposure { get; private set; }
    /// <summary>How far the exposure may adapt, in stops.</summary>
    public float MinExposure { get; private set; }
    public float MaxExposure { get; private set; }
    public float AdaptationSpeed { get; private set; }
    public bool AutoFocus { get; private set; }
    public float FocusDistance { get; private set; }
    public float FocusRange { get; private set; }
    /// <summary>The widest blur, as a part of the picture's height.</summary>
    public float FocusBlur { get; private set; }
    /// <summary>A table of colors in Assets, or "".</summary>
    public string Lut { get; private set; } = "";
    public float LutStrength { get; private set; }

    public bool Has(PostStepKind kind)
    {
        foreach (var step in _steps) if (step.Kind == kind) return true;
        return false;
    }

    /// <param name="enabled">False leaves everything out (the editor's scene view with effects switched off).</param>
    /// <param name="perspective">The camera is a perspective one: others have no depth of field.</param>
    public void Collect(Scene scene, bool enabled = true, bool perspective = true)
    {
        _steps.Clear();
        _after.Clear();
        (ToneMapping, ColorMatrix, Contrast, Saturation) = (ToneMapping.None, Matrix4x4.Identity, 1, 1);
        (BloomIntensity, BloomThreshold, BloomSpread, Vignette, VignetteSoftness) = (0, 0, 0, default, 0);
        (AutoExposure, AutoFocus, Lut, LutStrength) = (false, false, "", 0);
        if (!enabled) return;

        PostProcessing? post = null;
        foreach (var found in scene.ComponentsOf<PostProcessing>())
            if (found.IsActive && !found.IsRemoved) { post = found; break; }
        if (post is { AmbientOcclusion: true, OcclusionIntensity: > 0, OcclusionRadius: > 0 })
        {
            (OcclusionRadius, OcclusionIntensity) = (post.OcclusionRadius, post.OcclusionIntensity);
            _steps.Add(new PostStep(PostStepKind.Occlusion));
        }
        if (post is { Taa: true }) _steps.Add(new PostStep(PostStepKind.Taa));
        bool focus = perspective && post is { DepthOfField: true, BlurSize: > 0 };
        if (post is not null && (post.AutoExposure || focus && post.AutoFocus))
        {
            (AutoExposure, AutoFocus) = (post.AutoExposure, focus && post.AutoFocus);
            (MinExposure, MaxExposure) = (MathF.Min(post.MinExposure, post.MaxExposure), post.MaxExposure);
            AdaptationSpeed = MathF.Max(post.AdaptationSpeed, 0);
            _steps.Add(new PostStep(PostStepKind.Adapt));
        }
        if (focus)
        {
            (FocusDistance, FocusRange) = (MathF.Max(post!.FocusDistance, 0.01f), MathF.Max(post.FocusRange, 0));
            FocusBlur = Math.Clamp(post.BlurSize, 0, 5) / 100f;
            _steps.Add(new PostStep(PostStepKind.DepthOfField));
        }
        foreach (var e in scene.ComponentsOf<ScreenEffect>())
        {
            if (!e.IsActive || e.IsRemoved || e.Look is not { } material) continue;
            if (e.Stage == ScreenEffectStage.BeforeBloom) _steps.Add(new PostStep(PostStepKind.Effect, material));
            else _after.Add(material);
        }
        if (post is null && _steps.Count + _after.Count == 0) return;

        if (post is not null)
        {
            ToneMapping = post.ToneMapping;
            ColorMatrix = Grade(post.Exposure, post.Temperature, post.Tint, post.Filter);
            Contrast = Math.Clamp(post.Contrast, 0, 4);
            Saturation = Math.Clamp(post.Saturation, 0, 4);
            if (post.Bloom && post.BloomIntensity > 0)
            {
                BloomIntensity = post.BloomIntensity;
                BloomThreshold = MathF.Max(post.BloomThreshold, 0);
                BloomSpread = Math.Clamp(post.BloomSpread, 0, 1);
                _steps.Add(new PostStep(PostStepKind.Bloom));
            }
            (Lut, LutStrength) = (post.Lut, Math.Clamp(post.LutStrength, 0, 1));
            if (post.Vignette)
            {
                var c = post.VignetteColor;
                Vignette = new Vector4(c.R, c.G, c.B, Math.Clamp(post.VignetteIntensity, 0, 1));
                VignetteSoftness = Math.Clamp(post.VignetteSoftness, 0, 1);
            }
        }
        _steps.Add(new PostStep(PostStepKind.Colors));
        foreach (var material in _after) _steps.Add(new PostStep(PostStepKind.Effect, material));
        if (post is { Fxaa: true, Taa: false }) _steps.Add(new PostStep(PostStepKind.Fxaa));
    }

    // Linear sRGB to the responses of the eye's cones (CIECAM02) and back, as matrices for row vectors.
    static readonly Matrix4x4 ToCones = new(
        0.390405f, 0.0708416f, 0.0231082f, 0,
        0.549941f, 0.963172f, 0.128021f, 0,
        0.00892632f, 0.00135775f, 0.936245f, 0,
        0, 0, 0, 1);
    static readonly Matrix4x4 FromCones = Matrix4x4.Invert(ToCones, out var inverse) ? inverse : default;

    /// <summary>A color times this is the color with exposure (in stops), white balance (-100..100) and filter.</summary>
    internal static Matrix4x4 Grade(float exposure, float temperature, float tint, Color filter)
    {
        // The white that the picture is seen as having, as a point near daylight (D65) in the CIE xy diagram: moving it
        // along the curve of daylight makes the picture warmer or cooler, across it greener or more magenta.
        static Vector3 Cones(float x, float y)
        {
            float bigX = x / y, bigZ = (1 - x - y) / y;
            return new Vector3(0.7328f * bigX + 0.4296f - 0.1624f * bigZ, -0.7036f * bigX + 1.6975f + 0.0061f * bigZ, 0.0030f * bigX + 0.0136f + 0.9834f * bigZ);
        }
        static float DaylightY(float x) => 2.87f * x - 3 * x * x - 0.27509507f;

        const float white = 0.31271f;
        float warm = Math.Clamp(temperature, -100, 100) / 60f, x = white - warm * (warm < 0 ? 0.1f : 0.05f);
        var scale = Cones(white, DaylightY(white)) / Cones(x, DaylightY(x) + Math.Clamp(tint, -100, 100) / 60f * 0.05f);
        var balance = warm == 0 && tint == 0 ? Matrix4x4.Identity : ToCones * Matrix4x4.CreateScale(scale) * FromCones;
        return balance * Matrix4x4.CreateScale(new Vector3(filter.R, filter.G, filter.B) * MathF.Pow(2, Math.Clamp(exposure, -20, 20)));
    }

    /// <summary>The sizes of the ever smaller images that the glow is blurred in, for a picture of this size.</summary>
    internal static List<(int Width, int Height)> BloomSizes(int width, int height)
    {
        var sizes = new List<(int, int)>();
        // Down to about 8 pixels, so that the glow reaches as far on a big screen as on a small one.
        while (sizes.Count < 9 && (sizes.Count == 0 || Math.Min(width, height) >= 16))
            sizes.Add((width = Math.Max(1, width / 2), height = Math.Max(1, height / 2)));
        return sizes;
    }
}
