using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public sealed class ParticleTests
{
    static ParticleSystem Make(Action<ParticleSystem>? setup = null, Vector3 position = default)
    {
        var scene = new Scene("Particles");
        var e = scene.CreateEntity("Effect");
        e.Transform.Position = position;
        var ps = e.AddComponent<ParticleSystem>();
        ps.Seed = 42;
        ps.RateOverTime = 0;
        setup?.Invoke(ps);
        return ps;
    }

    [Fact]
    public void A_burst_emits_once_at_the_start_of_a_cycle()
    {
        var ps = Make(p => { p.Burst = 12; p.Looping = false; p.Duration = 1; p.Lifetime = new(5, 5); });
        ps.Play();
        ps.Simulate(0.1f);
        Assert.Equal(12, ps.ParticleCount);
        ps.Simulate(0.1f);
        Assert.Equal(12, ps.ParticleCount);
    }

    [Fact]
    public void Looping_bursts_again_each_cycle()
    {
        var ps = Make(p => { p.Burst = 5; p.Looping = true; p.Duration = 0.5f; p.Lifetime = new(10, 10); });
        ps.Play();
        for (int i = 0; i < 13; i++) ps.Simulate(0.1f); // 1.3 s: bursts at 0, ~0.5, ~1.0
        Assert.Equal(15, ps.ParticleCount);
    }

    [Fact]
    public void Rate_over_time_emits_about_rate_times_seconds()
    {
        var ps = Make(p => { p.RateOverTime = 20; p.Duration = 10; p.Lifetime = new(10, 10); });
        ps.Play();
        for (int i = 0; i < 60; i++) ps.Simulate(1f / 60f);
        Assert.InRange(ps.ParticleCount, 19, 20);
    }

    [Fact]
    public void Max_particles_caps_emission()
    {
        var ps = Make(p => { p.Burst = 1000; p.MaxParticles = 50; p.Lifetime = new(10, 10); });
        ps.Play();
        ps.Simulate(0.1f);
        Assert.Equal(50, ps.ParticleCount);
    }

    [Fact]
    public void Particles_die_after_their_lifetime_and_a_one_shot_effect_ends()
    {
        var ps = Make(p => { p.Burst = 8; p.Looping = false; p.Duration = 0.2f; p.Lifetime = new(0.5f, 0.5f); });
        ps.Play();
        ps.Simulate(0.1f);
        Assert.True(ps.IsAlive);
        for (int i = 0; i < 10; i++) ps.Simulate(0.1f);
        Assert.Equal(0, ps.ParticleCount);
        Assert.False(ps.IsEmitting);
        Assert.False(ps.IsAlive);
    }

    [Fact]
    public void Gravity_pulls_particles_down_and_negative_gravity_lifts_them()
    {
        var falling = Make(p => { p.Shape = ParticleShape.Point; p.Speed = Vector2.Zero; p.Gravity = 10; p.Lifetime = new(5, 5); });
        falling.Emit(1);
        falling.Simulate(0.5f);
        Assert.True(falling.Particles[0].Position.Y < 0);

        var rising = Make(p => { p.Shape = ParticleShape.Point; p.Speed = Vector2.Zero; p.Gravity = -2; p.Lifetime = new(5, 5); });
        rising.Emit(1);
        rising.Simulate(0.5f);
        Assert.True(rising.Particles[0].Position.Y > 0);
    }

    [Fact]
    public void Cone_particles_fly_up_within_the_cone_angle()
    {
        var ps = Make(p => { p.Shape = ParticleShape.Cone; p.ConeAngle = 20; p.Radius = 0; p.Speed = new(1, 1); p.Lifetime = new(5, 5); });
        ps.Emit(200);
        float cosLimit = MathF.Cos(20f * MathF.PI / 180f) - 1e-4f;
        foreach (var p in ps.Particles)
            Assert.True(Vector3.Normalize(p.Velocity).Y >= cosLimit);
    }

    [Fact]
    public void Circle_particles_start_on_the_ground_disc_and_fly_flat()
    {
        var ps = Make(p => { p.Shape = ParticleShape.Circle; p.Radius = 2; p.Lifetime = new(5, 5); }, new Vector3(10, 1, 10));
        ps.Emit(100);
        foreach (var p in ps.Particles)
        {
            Assert.Equal(1f, p.Position.Y, 4);
            Assert.True(Vector2.Distance(new(p.Position.X, p.Position.Z), new(10, 10)) <= 2.0001f);
            Assert.Equal(0f, p.Velocity.Y, 4);
        }
    }

    [Fact]
    public void World_space_particles_stay_behind_while_local_ones_follow_the_entity()
    {
        var world = Make(p => { p.Shape = ParticleShape.Point; p.Speed = Vector2.Zero; p.Lifetime = new(5, 5); });
        world.Emit(1);
        world.Transform.Position = new Vector3(5, 0, 0);
        world.Simulate(0.1f);
        Assert.Equal(Vector3.Zero, world.Particles[0].Position);

        var local = Make(p => { p.Shape = ParticleShape.Point; p.Speed = Vector2.Zero; p.Lifetime = new(5, 5); p.Space = ParticleSpace.Local; });
        local.Emit(1);
        local.Transform.Position = new Vector3(5, 0, 0);
        local.Simulate(0.1f);
        Assert.Equal(Vector3.Zero, local.Particles[0].Position); // stored relative to the entity, drawn at its position
    }

    [Fact]
    public void Rate_over_distance_emits_as_the_entity_moves()
    {
        var ps = Make(p => { p.RateOverDistance = 4; p.Duration = 10; p.Lifetime = new(10, 10); });
        ps.Play();
        ps.Simulate(0.1f);
        for (int i = 1; i <= 10; i++)
        {
            ps.Transform.Position = new Vector3(i * 0.5f, 0, 0);
            ps.Simulate(0.1f);
        }
        Assert.Equal(20, ps.ParticleCount); // 5 units × 4 per unit
    }

    [Fact]
    public void Stop_with_clear_removes_particles_and_preview_restarts_a_finished_effect()
    {
        var ps = Make(p => { p.Burst = 3; p.Looping = false; p.Duration = 0.1f; p.Lifetime = new(0.2f, 0.2f); });
        ps.Preview(0.05f);
        Assert.Equal(3, ps.ParticleCount);
        ps.Stop(clear: true);
        Assert.False(ps.IsAlive);

        for (int i = 0; i < 20; i++) ps.Preview(0.05f); // finishes, waits briefly, plays again
        Assert.True(ps.IsAlive);
    }

    [Fact]
    public void Settings_survive_a_copy()
    {
        var ps = Make(p => { p.Shape = ParticleShape.Hemisphere; p.Blend = ParticleBlend.Additive; p.Lifetime = new(0.3f, 0.7f); p.SheetColumns = 4; });
        var copy = ps.Scene.Instantiate(ps.Entity).GetComponent<ParticleSystem>()!;
        Assert.Equal(ParticleShape.Hemisphere, copy.Shape);
        Assert.Equal(ParticleBlend.Additive, copy.Blend);
        Assert.Equal(new Vector2(0.3f, 0.7f), copy.Lifetime);
        Assert.Equal(4, copy.SheetColumns);
    }
}
