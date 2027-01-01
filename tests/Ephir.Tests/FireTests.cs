using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>Turbulence, built-in particle images, flickering lights and the ready fire effects.</summary>
public sealed class FireTests
{
    [Fact]
    public void The_swirl_only_stirs_it_never_gathers_or_thins_out()
    {
        // Divergence free: the sum of each part's change along its own axis is zero everywhere.
        const float h = 1e-3f;
        foreach (var p in new[] { Vector3.Zero, new Vector3(1.3f, -0.7f, 2.9f), new Vector3(-5f, 3f, 0.4f) })
        {
            float div = (ParticleSystem.Swirl(p + Vector3.UnitX * h, 0.8f).X - ParticleSystem.Swirl(p - Vector3.UnitX * h, 0.8f).X
                       + ParticleSystem.Swirl(p + Vector3.UnitY * h, 0.8f).Y - ParticleSystem.Swirl(p - Vector3.UnitY * h, 0.8f).Y
                       + ParticleSystem.Swirl(p + Vector3.UnitZ * h, 0.8f).Z - ParticleSystem.Swirl(p - Vector3.UnitZ * h, 0.8f).Z) / (2 * h);
            Assert.Equal(0f, div, 2);
            Assert.True(ParticleSystem.Swirl(p, 0.8f).Length() <= MathF.Sqrt(3f));
        }
        Assert.NotEqual(ParticleSystem.Swirl(Vector3.One, 0f), ParticleSystem.Swirl(Vector3.One, 1f)); // it changes over time
    }

    [Fact]
    public void Turbulence_pushes_particles_off_their_straight_path()
    {
        ParticleSystem Run(float turbulence)
        {
            var e = new Scene("s").CreateEntity("fx");
            var ps = e.AddComponent<ParticleSystem>();
            (ps.Seed, ps.RateOverTime, ps.Shape, ps.ConeAngle, ps.Radius, ps.Lifetime) = (7, 0, ParticleShape.Cone, 0, 0, new(10, 10));
            ps.Turbulence = turbulence;
            ps.Emit(20);
            for (int i = 0; i < 30; i++) ps.Simulate(1 / 30f);
            return ps;
        }
        foreach (var p in Run(0).Particles) Assert.Equal(0f, p.Position.X, 4);
        Assert.Contains(Run(3).Particles.ToArray(), p => MathF.Abs(p.Position.X) > 0.01f);
    }

    [Fact]
    public void Built_in_images_have_their_shape_in_alpha()
    {
        int n = ParticleImages.Size;
        byte Alpha(ParticleImage image, int x, int y) => ParticleImages.Make(image, n)[(y * n + x) * 4 + 3];
        foreach (var image in Enum.GetValues<ParticleImage>())
        {
            Assert.Equal(0, Alpha(image, 0, 0)); // corners are clear
            Assert.True(ParticleImages.Make(image, n).Where((_, i) => i % 4 != 3).All(b => b == 255)); // white, tinted by the colors
        }
        // A flame is fuller low than high, and empty at the very top.
        Assert.True(Alpha(ParticleImage.Flame, n / 2, n * 3 / 4) > Alpha(ParticleImage.Flame, n / 2, n / 5));
        Assert.Equal(0, Alpha(ParticleImage.Flame, n / 2, 0));
        Assert.True(Alpha(ParticleImage.Spark, n / 2, n / 2) > 200);
    }

    [Fact]
    public void A_flicker_wavers_around_the_light_s_own_brightness()
    {
        float min = float.MaxValue, max = float.MinValue, sum = 0;
        const int samples = 4000;
        for (int i = 0; i < samples; i++)
        {
            float b = LightFlicker.Brightness(i * 0.05f, 0.3f);
            (min, max, sum) = (MathF.Min(min, b), MathF.Max(max, b), sum + b);
        }
        Assert.InRange(min, 0.7f, 0.95f);
        Assert.InRange(max, 1.05f, 1.3f);
        Assert.Equal(1f, sum / samples, 1);
        Assert.Equal(1f, LightFlicker.Brightness(3.3f, 0f));
        // Smooth: a small step in time is a small step in brightness.
        Assert.True(MathF.Abs(LightFlicker.Brightness(1f, 0.3f) - LightFlicker.Brightness(1.001f, 0.3f)) < 0.01f);
    }

    [Fact]
    public void Presets_replace_all_settings_and_keep_links()
    {
        var scene = new Scene("s");
        var e = scene.CreateEntity("fx");
        var ps = e.AddComponent<ParticleSystem>();
        var sparks = scene.CreateEntity("sparks");
        ps.Collide = true;
        ps.EmitOnDeath = sparks;
        Assert.True(ParticlePresets.Apply(ps, "torch flame"));
        Assert.Equal(ParticleImage.Flame, ps.Image);
        Assert.Equal(ParticleBlend.Additive, ps.Blend);
        Assert.False(ps.Collide); // not left over from before
        Assert.Same(sparks, ps.EmitOnDeath);
        Assert.False(ParticlePresets.Apply(ps, "nope"));
        Assert.Equal(ParticlePresets.All.Count, ParticlePresets.All.Select(p => p.Name).Distinct().Count());
    }

    [Fact]
    public void A_torch_fire_has_flames_smoke_embers_and_a_flickering_light_and_survives_saving()
    {
        var scene = new Scene("s");
        var torch = scene.CreateEntity("Torch");
        var fire = ParticlePresets.CreateFire(scene, FireKind.Torch, torch);
        Assert.Same(torch, fire.Parent);
        Assert.NotNull(fire.GetComponent<ParticleSystem>());
        Assert.Equal(["Smoke", "Embers", "Light"], fire.Children.Select(c => c.Name));
        var light = fire.Children.Single(c => c.Name == "Light");
        Assert.NotNull(light.GetComponent<LightFlicker>());
        Assert.Equal(LightBaking.Realtime, light.GetComponent<Light>()!.Baking);
        Assert.DoesNotContain(ParticlePresets.CreateFire(scene, FireKind.Candle).Children, c => c.Name == "Smoke");

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var flames = loaded.Find("Torch Fire")!.GetComponent<ParticleSystem>()!;
        var original = fire.GetComponent<ParticleSystem>()!;
        Assert.Equal(ParticleImage.Flame, flames.Image);
        Assert.Equal(original.Turbulence, flames.Turbulence);
        Assert.Equal(original.TurbulenceScale, flames.TurbulenceScale);
        Assert.Equal(original.ColorOverLife, flames.ColorOverLife);
    }
}
