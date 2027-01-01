using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>What a scene's environment makes of its settings: soft light, sky and fog.</summary>
[Collection("ComponentTypes")]
public sealed class EnvironmentTests
{
    static readonly Color Background = new(0.1f, 0.2f, 0.4f);

    static EnvironmentState State(Scene scene, bool perspective = true)
    {
        var state = new EnvironmentState();
        state.Collect(scene, Background, perspective, null);
        return state;
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.01f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void A_scene_without_an_environment_looks_as_before()
    {
        var scene = new Scene("s");
        SceneEnvironment.Create(scene).Enabled = false;
        var state = State(scene);
        Assert.Equal(new Vector3(0.42f, 0.47f, 0.56f), state.AmbientSky);
        Assert.Equal(new Vector3(0.2f, 0.18f, 0.16f), state.AmbientGround);
        Assert.False(state.DrawsSky);
        Assert.Equal(0, state.Fog.At(1000));
    }

    [Fact]
    public void The_sky_lights_the_scene()
    {
        var scene = new Scene("s");
        var e = SceneEnvironment.Create(scene);
        e.SkyColor = e.HorizonColor = new Color(0.3f, 0.5f, 0.8f);
        var even = State(scene);
        Assert.True(even.DrawsSky);
        Near(new Vector3(0.3f, 0.5f, 0.8f), even.AmbientSky);
        Assert.True(Vector3.Distance(even.AmbientGround, new Vector3(0.22f, 0.2f, 0.18f)) < 0.05f);

        (e.SkyBrightness, e.AmbientIntensity) = (2, 0.5f);
        Near(even.AmbientSky, State(scene).AmbientSky);

        (e.Ambient, e.AmbientSky, e.AmbientIntensity) = (AmbientType.Colors, new Color(1f, 0f, 0f), 0.25f);
        Near(new Vector3(0.25f, 0, 0), State(scene).AmbientSky); // the sky's brightness doesn't matter

        (e.Ambient, e.Sky, e.AmbientIntensity) = (AmbientType.Sky, SkyType.Background, 1);
        var plain = State(scene);
        Near(new Vector3(0.1f, 0.2f, 0.4f), plain.AmbientSky);
        Assert.False(plain.DrawsSky);
    }

    [Fact]
    public void The_gradient_goes_from_above_over_the_horizon_to_the_ground()
    {
        var sky = new SkyGradient(Vector3.UnitZ, Vector3.One, Vector3.UnitX);
        Assert.Equal(Vector3.UnitZ, sky.At(1));
        Assert.Equal(Vector3.One, sky.At(0));
        Assert.Equal(Vector3.UnitX, sky.At(-1));
        Near(sky.At(0), sky.At(-0.001f));
    }

    [Fact]
    public void Orthographic_cameras_keep_their_background_and_have_no_fog()
    {
        var scene = new Scene("s");
        SceneEnvironment.Create(scene).Fog = FogMode.Exponential;
        var state = State(scene, perspective: false);
        Assert.False(state.DrawsSky);
        Assert.Equal(0, state.Fog.At(1000));
        Assert.Equal(State(scene).AmbientSky, state.AmbientSky); // but the soft light
    }

    [Fact]
    public void Fog_thickens_with_the_distance()
    {
        var linear = FogSettings.Linear(Color.White, 10, 30);
        Assert.Equal([0f, 0f, 0.5f, 1f, 1f], new[] { 0f, 10f, 20f, 30f, 500f }.Select(linear.At));
        var natural = FogSettings.Exponential(Color.White, 0.02f);
        Assert.Equal(0, natural.At(0));
        Assert.Equal(0.632f, natural.At(50), 3);
        Assert.True(natural.At(20) < natural.At(21));
        Assert.Equal(1, FogSettings.Linear(Color.White, 10, 5).At(11)); // the end before the start: a wall, not an error
        Assert.Equal(0, default(FogSettings).At(1e6f));
    }

    [Fact]
    public void Fog_covers_the_background_too()
    {
        var scene = new Scene("s");
        var e = SceneEnvironment.Create(scene);
        (e.Sky, e.Fog) = (SkyType.Background, FogMode.Linear);
        var state = State(scene);
        Assert.True(state.DrawsSky);
        Near(new Vector3(0.1f, 0.2f, 0.4f), state.Gradient.At(0.5f));
        e.FogOnSky = 0;
        Assert.False(State(scene).DrawsSky);
    }

    [Fact]
    public void A_panorama_lights_from_above_and_below()
    {
        // Top half blue, bottom half red.
        var rgba = new byte[16 * 8 * 4];
        for (int i = 0; i < 16 * 8; i++) (rgba[i * 4 + (i < 64 ? 2 : 0)], rgba[i * 4 + 3]) = (255, 255);
        var (sky, ground) = EnvironmentState.LightOf(rgba, 16, 8);
        Near(Vector3.UnitZ, sky);
        Near(Vector3.UnitX, ground);
    }

    [Fact]
    public void The_sun_in_the_sky_is_the_brightest_directional_light()
    {
        var scene = new Scene("s");
        Light.CreateSun(scene).Intensity = 0.3f;
        var bright = Light.CreateSun(scene);
        bright.Transform.LocalEulerAngles = new Vector3(-20, 100, 0);
        var lamp = scene.CreateEntity("lamp").AddComponent<Light>();
        lamp.Intensity = 50;
        var lights = new LightSet();
        lights.Collect(scene, default);
        var d = lights.Sun!.Value.Direction;
        Near(bright.Transform.Forward, new Vector3(d.X, d.Y, d.Z));
        foreach (var l in scene.ComponentsOf<Light>()) if (l != lamp) l.Enabled = false;
        lights.Collect(scene, default);
        Assert.Null(lights.Sun);
    }

    [Fact]
    public void Settings_are_saved_and_shown_when_they_apply()
    {
        var scene = new Scene("s");
        var e = SceneEnvironment.Create(scene);
        (e.Sky, e.Panorama, e.SkyRotation, e.Fog, e.FogEnd) = (SkyType.Panorama, "sky.png", 90, FogMode.Linear, 77);
        var read = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).Find("Environment")!.GetComponent<SceneEnvironment>()!;
        Assert.Equal((SkyType.Panorama, "sky.png", 90f, FogMode.Linear, 77f), (read.Sky, read.Panorama, read.SkyRotation, read.Fog, read.FogEnd));

        string[] Shown() => Members.Of(typeof(SceneEnvironment)).Where(m => m.IsVisible(e)).Select(m => m.Name).ToArray();
        Assert.Equal(["Sky", "Panorama", "SkyRotation", "SkyBrightness", "Ambient", "AmbientIntensity", "Reflections", "Fog", "FogColor", "FogStart", "FogEnd", "FogOnSky"], Shown());
        (e.Sky, e.Fog) = (SkyType.Background, FogMode.None);
        Assert.Equal(["Sky", "Ambient", "AmbientIntensity", "Fog"], Shown());
    }
}
