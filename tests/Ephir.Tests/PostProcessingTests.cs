using System.Numerics;
using Ephir.Editor.Panels;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using Ephir.Scenes.Ui;

namespace Ephir.Tests;

/// <summary>What a frame's picture goes through after the scene is drawn, and with which numbers.</summary>
[Collection("ComponentTypes")]
public sealed class PostProcessingTests
{
    static PostState State(Scene scene, bool enabled = true)
    {
        var state = new PostState();
        state.Collect(scene, enabled);
        return state;
    }

    static PostStepKind[] Steps(Scene scene) => State(scene).Steps.Select(s => s.Kind).ToArray();

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.002f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    static Vector3 Graded(Vector3 color, float exposure = 0, float temperature = 0, float tint = 0, Color? filter = null) =>
        Vector3.Transform(color, PostState.Grade(exposure, temperature, tint, filter ?? Color.White));

    static ScreenEffect Effect(Scene scene, ScreenEffectStage stage)
    {
        var effect = scene.CreateEntity("effect").AddComponent<ScreenEffect>();
        effect.Stage = stage;
        effect.OwnMaterial();
        return effect;
    }

    [Fact]
    public void A_scene_without_post_processing_is_drawn_straight_to_its_target()
    {
        var scene = new Scene("s");
        Assert.False(State(scene).IsActive);
        var post = PostProcessing.Create(scene);
        Assert.True(State(scene).IsActive);
        Assert.False(State(scene, enabled: false).IsActive); // the editor's switch
        post.Enabled = false;
        Assert.False(State(scene).IsActive);
        scene.CreateEntity("effect").AddComponent<ScreenEffect>(); // without a material
        Assert.False(State(scene).IsActive);
    }

    [Fact]
    public void The_steps_run_in_order_and_only_those_that_are_on()
    {
        var scene = new Scene("s");
        var post = PostProcessing.Create(scene);
        Assert.Equal([PostStepKind.Bloom, PostStepKind.Colors, PostStepKind.Fxaa], Steps(scene));
        post.Fxaa = false;
        post.BloomIntensity = 0;
        Assert.Equal([PostStepKind.Colors], Steps(scene));
    }

    [Fact]
    public void Screen_effects_join_the_chain_in_the_order_of_the_scene()
    {
        var scene = new Scene("s");
        var last = Effect(scene, ScreenEffectStage.AfterColors);
        var first = Effect(scene, ScreenEffectStage.BeforeBloom);
        var second = Effect(scene, ScreenEffectStage.BeforeBloom);
        Assert.Equal([PostStepKind.Effect, PostStepKind.Effect, PostStepKind.Colors, PostStepKind.Effect], Steps(scene)); // also without the component
        PostProcessing.Create(scene);
        var steps = State(scene).Steps;
        Assert.Equal([PostStepKind.Effect, PostStepKind.Effect, PostStepKind.Bloom, PostStepKind.Colors, PostStepKind.Effect, PostStepKind.Fxaa], steps.Select(s => s.Kind));
        Assert.Equal([first.OwnMaterial(), second.OwnMaterial(), last.OwnMaterial()], steps.Where(s => s.Material is not null).Select(s => s.Material));
        first.Enabled = false;
        Assert.Equal(5, State(scene).Steps.Count);
    }

    [Fact]
    public void Screen_effects_alone_leave_the_colors_as_they_are()
    {
        var scene = new Scene("s");
        Effect(scene, ScreenEffectStage.AfterColors);
        var state = State(scene);
        Assert.Equal((ToneMapping.None, Matrix4x4.Identity, 1f, 1f, 0f, 0f),
            (state.ToneMapping, state.ColorMatrix, state.Contrast, state.Saturation, state.BloomIntensity, state.Vignette.W));
    }

    [Fact]
    public void Settings_of_an_earlier_frame_are_forgotten()
    {
        var scene = new Scene("s");
        var post = PostProcessing.Create(scene);
        (post.Vignette, post.Exposure) = (true, 2);
        var state = State(scene);
        Assert.Equal(0.4f, state.Vignette.W);
        (post.Vignette, post.Bloom, post.Exposure) = (false, false, 0);
        state.Collect(scene);
        Assert.Equal((0f, 0f, Matrix4x4.Identity), (state.Vignette.W, state.BloomIntensity, state.ColorMatrix));
    }

    [Fact]
    public void Lens_effects_run_on_the_light_before_the_glow_and_only_when_asked_for()
    {
        var scene = new Scene("s");
        var post = PostProcessing.Create(scene);
        (post.AmbientOcclusion, post.Taa, post.DepthOfField, post.AutoExposure) = (true, true, true, true);
        PostStepKind[] all = [PostStepKind.Occlusion, PostStepKind.Taa, PostStepKind.Adapt, PostStepKind.DepthOfField, PostStepKind.Bloom, PostStepKind.Colors];
        Assert.Equal(all, Steps(scene)); // TAA takes FXAA's place
        post.AutoExposure = false;
        Assert.Equal(all, Steps(scene)); // the focus needs to look too
        post.AutoFocus = false;
        Assert.Equal(all.Where(k => k != PostStepKind.Adapt), Steps(scene));
        var state = new PostState();
        state.Collect(scene, perspective: false);
        Assert.False(state.Has(PostStepKind.DepthOfField));
        (post.OcclusionIntensity, post.BlurSize) = (0, 0);
        Assert.Equal([PostStepKind.Taa, PostStepKind.Bloom, PostStepKind.Colors], Steps(scene));
    }

    [Theory]
    [InlineData(CameraProjection.Perspective)]
    [InlineData(CameraProjection.Orthographic)]
    public void A_shift_moves_the_whole_picture_the_same(CameraProjection projection)
    {
        var camera = new Camera { Projection = projection };
        Vector2 Seen(Vector3 p)
        {
            var c = Vector4.Transform(new Vector4(p, 1), camera.ViewProjection(1.5f));
            return new Vector2(c.X, c.Y) / c.W;
        }
        Vector3[] points = [camera.Target, camera.Target + new Vector3(1, 0.5f, -2), camera.Target + new Vector3(-1, 0, 1.5f)];
        var before = points.Select(Seen).ToArray();
        camera.Shift = new Vector2(0.1f, -0.05f);
        for (int i = 0; i < points.Length; i++) Assert.True((Seen(points[i]) - before[i] - camera.Shift).Length() < 1e-4f);
        var mean = Enumerable.Range(0, 8).Aggregate(Vector2.Zero, (sum, k) => sum + LensEffects.Shift(k)) / 8;
        Assert.True(mean.Length() < 0.1f);
    }

    [Fact]
    public void Tables_of_colors_are_read_from_cube_files()
    {
        static ColorTable Read(string text) => ColorTable.Parse(System.Text.Encoding.UTF8.GetBytes(text), "a.CUBE");
        // Red goes fastest, then green, then blue.
        var table = Read("# made by hand\r\nTITLE \"x\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1.0 1.0 1.0\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n.5 1 2\n");
        Assert.Equal(2, table.Size);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 0, 0, 255, 0, 0, 255, 255, 255, 0, 255, 255, 0, 255, 0, 255, 255, 255, 0, 255, 0, 255, 255, 255, 128, 255, 255, 255 }, table.Pixels);
        foreach (var broken in (string[])["", "0 0 0", "LUT_3D_SIZE 2\n0 0 0", "LUT_3D_SIZE 1", "LUT_1D_SIZE 4", "LUT_3D_SIZE 2\n0 x 0", "LUT_3D_SIZE 2\n0 0", "LUT_3D_SIZE 2\nDOMAIN_MAX 2 2 2"])
            Assert.Throws<FormatException>(() => Read(broken));
    }

    [Fact]
    public void Exposure_counts_in_steps_and_the_filter_multiplies()
    {
        var color = new Vector3(0.2f, 0.4f, 0.1f);
        Assert.Equal(Matrix4x4.Identity, PostState.Grade(0, 0, 0, Color.White));
        Near(color * 4, Graded(color, exposure: 2));
        Near(color / 2, Graded(color, exposure: -1));
        Near(new Vector3(0.2f, 0.2f, 0), Graded(color, filter: new Color(1, 0.5f, 0)));
    }

    [Fact]
    public void White_balance_moves_gray_towards_warm_cool_magenta_and_green()
    {
        var gray = new Vector3(0.5f);
        var warm = Graded(gray, temperature: 50);
        Assert.True(warm.X > 0.5f && warm.Z < 0.5f, $"{warm}");
        var cool = Graded(gray, temperature: -50);
        Assert.True(cool.X < 0.5f && cool.Z > 0.5f, $"{cool}");
        var magenta = Graded(gray, tint: 50);
        Assert.True(magenta.Y < magenta.X && magenta.Y < magenta.Z, $"{magenta}");
        var green = Graded(gray, tint: -50);
        Assert.True(green.Y > green.X && green.Y > green.Z, $"{green}");
        Near(gray, Graded(gray, temperature: 0.01f), 0.01f); // no jump where it starts
    }

    [Theory]
    [InlineData(1920, 1080, 7)]
    [InlineData(3840, 2160, 8)]
    [InlineData(1, 1, 1)]
    [InlineData(5000, 3, 1)]
    public void The_glow_is_blurred_in_halves_down_to_a_few_pixels(int width, int height, int count)
    {
        var sizes = PostState.BloomSizes(width, height);
        Assert.Equal(count, sizes.Count);
        Assert.Equal((Math.Max(1, width / 2), Math.Max(1, height / 2)), sizes[0]);
        Assert.All(sizes, s => Assert.True(s.Width >= 1 && s.Height >= 1));
    }

    [Fact]
    public void Settings_are_saved_and_shown_when_they_apply()
    {
        var scene = new Scene("s");
        var post = PostProcessing.Create(scene);
        (post.ToneMapping, post.Exposure, post.Vignette, post.Fxaa) = (ToneMapping.Filmic, 1.5f, true, false);
        var effect = Effect(scene, ScreenEffectStage.BeforeBloom);
        effect.Material = "Materials/Ink.mat";
        var copy = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var read = copy.Find("Post-Processing")!.GetComponent<PostProcessing>()!;
        Assert.Equal((ToneMapping.Filmic, 1.5f, true, false), (read.ToneMapping, read.Exposure, read.Vignette, read.Fxaa));
        var readEffect = copy.Find("effect")!.GetComponent<ScreenEffect>()!;
        Assert.Equal(("Materials/Ink.mat", ScreenEffectStage.BeforeBloom), (readEffect.Material, readEffect.Stage));

        string[] Shown() => Members.Of(typeof(PostProcessing)).Where(m => m.IsVisible(post)).Select(m => m.Name).ToArray();
        Assert.Contains("VignetteColor", Shown());
        Assert.Contains("BloomThreshold", Shown());
        (post.Vignette, post.Bloom) = (false, false);
        Assert.Equal(["ToneMapping", "Exposure", "Bloom", "Temperature", "Tint", "Filter", "Contrast", "Saturation", "Vignette", "Fxaa", "Taa", "AmbientOcclusion",
            "AutoExposure", "DepthOfField", "Lut", "LutStrength"], Shown());
        (post.Taa, post.DepthOfField, post.AutoFocus) = (true, true, false);
        Assert.DoesNotContain("Fxaa", Shown());
        Assert.Contains("FocusDistance", Shown());
    }

    [Fact]
    public void Overlays_come_after_the_effects_and_the_world_before()
    {
        RenderFeature[] world = [new MeshFeature(), new SpriteFeature(), new SkyFeature(), new ParticleFeature(), new WorldTextFeature(), new LineFeature()];
        RenderFeature[] overlays = [new OverlayTextFeature(), new OverlayLineFeature(), new UiFeature(), new FadeFeature()];
        Assert.All(world, f => Assert.True(f.Order < RenderFeature.Overlays));
        Assert.All(overlays, f => Assert.True(f.Order >= RenderFeature.Overlays));
    }

    [Fact]
    public void The_template_of_a_screen_effect_offers_its_parameter()
    {
        var shader = MaterialShader.Parse(AssetBrowser.ScreenEffectTemplate("Haze"));
        var strength = Assert.Single(shader.Parameters);
        Assert.Equal(("strength", 0.3f), (strength.Name, strength.Default[0]));
        Assert.Equal([new GroupBinding(0, BindingKind.Uniform)], shader.Bindings);
    }
}
