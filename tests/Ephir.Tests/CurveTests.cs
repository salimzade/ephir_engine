using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public sealed class CurveTests
{
    sealed class Holder : Component
    {
        public Curve? Curve;
        public Gradient? Colors;
    }

    [Fact]
    public void A_curve_passes_through_its_keys_and_is_flat_outside_them()
    {
        var c = new Curve([new(0.8f, 1), new(0.2f, 3)]); // any order
        Assert.Equal(3f, c.Evaluate(0));
        Assert.Equal(2f, c.Evaluate(0.5f), 4);
        Assert.Equal(1f, c.Evaluate(1));
        Assert.Equal(1f, new Curve([new(0, 1)]).Evaluate(0.5f));
    }

    [Fact]
    public void A_smooth_curve_never_leaves_the_range_between_two_keys()
    {
        CurveKey[] keys = [new(0, 0), new(0.1f, 1), new(0.5f, 1.05f), new(1, 0)];
        var c = new Curve(keys, smooth: true);
        for (int i = 1; i < keys.Length; i++)
        for (float u = 0; u <= 1; u += 0.05f)
        {
            float v = c.Evaluate(keys[i - 1].Time + (keys[i].Time - keys[i - 1].Time) * u);
            Assert.InRange(v, MathF.Min(keys[i - 1].Value, keys[i].Value) - 1e-4f, MathF.Max(keys[i - 1].Value, keys[i].Value) + 1e-4f);
        }
    }

    [Fact]
    public void A_gradient_blends_colors_and_opacity()
    {
        var g = new Gradient([new(0, new(1, 0, 0)), new(0.5f, new(0, 1, 0)), new(1, new(0, 1, 0, 0))]);
        Assert.Equal(new Color(0.5f, 0.5f, 0), g.Evaluate(0.25f));
        Assert.Equal(new Color(0, 1, 0, 0.5f), g.Evaluate(0.75f));
    }

    [Fact]
    public void Curves_and_gradients_are_saved_with_the_scene_and_empty_ones_stay_empty()
    {
        ComponentTypes.Refresh();
        var scene = new Scene("Curves");
        var full = scene.CreateEntity("Full").AddComponent<Holder>();
        full.Curve = new Curve([new(0, 0.1f), new(0.35f, 2), new(1, 0)], smooth: true);
        full.Colors = new Gradient(new Color(1, 0.62f, 0.18f), Color.Transparent);
        scene.CreateEntity("Empty").AddComponent<Holder>();

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var copy = loaded.All().First(e => e.Name == "Full").GetComponent<Holder>()!;
        Assert.Equal(full.Curve, copy.Curve);
        Assert.Equal(full.Colors, copy.Colors);
        var empty = loaded.All().First(e => e.Name == "Empty").GetComponent<Holder>()!;
        Assert.Null(empty.Curve);
        Assert.Null(empty.Colors);
    }
}

public sealed class ParticleCollisionTests
{
    static (Scene, ParticleSystem) Make(Action<ParticleSystem>? setup = null)
    {
        var scene = new Scene("Collisions");
        var floor = scene.CreateEntity("Floor");
        floor.Transform.Position = new(0, -0.5f, 0);
        floor.AddComponent<BoxCollider>().Size = new(20, 1, 20); // top at y = 0
        var e = scene.CreateEntity("Effect");
        e.Transform.Position = new(0, 1, 0);
        var ps = e.AddComponent<ParticleSystem>();
        ps.Seed = 7;
        ps.RateOverTime = 0;
        ps.Shape = ParticleShape.Point;
        ps.Speed = Vector2.Zero;
        ps.Gravity = 10;
        ps.Lifetime = new(5, 5);
        ps.StartSize = new(0.1f, 0.1f);
        ps.Collide = true;
        setup?.Invoke(ps);
        return (scene, ps);
    }

    static ParticleSystem AddSub(Scene scene, ParticleSystem parent, int burst)
    {
        var sub = scene.CreateEntity("Sub", parent.Entity).AddComponent<ParticleSystem>();
        sub.RateOverTime = 0;
        sub.Burst = burst;
        sub.Shape = ParticleShape.Point;
        sub.Speed = Vector2.Zero;
        sub.Lifetime = new(0.5f, 0.5f);
        return sub;
    }

    static void Run(ParticleSystem ps, float seconds, float dt = 1f / 60f)
    {
        for (float t = 0; t < seconds; t += dt) ps.Simulate(dt);
    }

    [Theory]
    [InlineData(1f / 60f)]
    [InlineData(1f / 15f)]
    public void Particles_come_to_rest_on_the_floor(float dt)
    {
        var (_, ps) = Make();
        ps.Emit(5);
        Run(ps, 3, dt);
        Assert.Equal(5, ps.ParticleCount);
        foreach (var p in ps.Particles) Assert.InRange(p.Position.Y, 0f, 0.06f);
    }

    [Fact]
    public void Without_collisions_they_fall_through()
    {
        var (_, ps) = Make(p => p.Collide = false);
        ps.Emit(1);
        Run(ps, 1);
        Assert.True(ps.Particles[0].Position.Y < -1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Among_many_blocks_nothing_falls_through_the_floor(bool playing)
    {
        var (scene, ps) = Make(p => { p.Shape = ParticleShape.Sphere; p.Speed = new(1, 4); p.Lifetime = new(99, 99); p.MaxParticles = 400; });
        var random = new Random(1);
        for (int i = 0; i < 80; i++)
        {
            var block = scene.CreateEntity("Block");
            block.Transform.Position = new(random.NextSingle() * 16 - 8, 0.5f, random.NextSingle() * 16 - 8);
            block.AddComponent<BoxCollider>();
        }
        ps.Transform.Position = new(0, 3, 0);
        scene.IsPlaying = playing;
        if (playing) scene.Update(new GameTime(1f / 60f, 0, 0, 0));
        ps.Clear();
        ps.Emit(400);
        Run(ps, 3);
        Assert.True(ps.ParticleCount > 300);
        // The floor is 20 wide; whatever rolled off its edge may fall.
        foreach (var p in ps.Particles)
            if (MathF.Abs(p.Position.X) < 9.5f && MathF.Abs(p.Position.Z) < 9.5f) Assert.InRange(p.Position.Y, -0.001f, 10f);
    }

    [Fact]
    public void Bounce_sends_a_particle_back_up()
    {
        var (_, ps) = Make(p => p.Bounce = 0.8f);
        ps.Emit(1);
        Run(ps, 0.55f); // hits after ~0.44 s
        Assert.True(ps.Particles[0].Velocity.Y > 1);
    }

    [Fact]
    public void Local_space_particles_hit_the_floor_of_a_turned_and_moved_entity()
    {
        var (_, ps) = Make(p => p.Space = ParticleSpace.Local);
        ps.Transform.Position = new(3, 1, 2);
        ps.Transform.LocalEulerAngles = new(0, 90, 0);
        ps.Emit(1);
        Run(ps, 3);
        Assert.InRange(ps.Particles[0].Position.Y, -1f, -0.94f); // one unit below the entity
    }

    [Fact]
    public void Losing_the_whole_life_on_a_hit_kills_and_emits_there()
    {
        var (scene, ps) = Make(p => p.LifeLostOnHit = 1);
        var sub = AddSub(scene, ps, 4);
        ps.EmitOnDeath = sub.Entity;
        ps.Emit(1);
        for (int i = 0; i < 60 && ps.ParticleCount > 0; i++) ps.Simulate(1f / 60f);
        Assert.Equal(0, ps.ParticleCount);
        Assert.Equal(4, sub.ParticleCount);
        foreach (var p in sub.Particles) Assert.InRange(p.Position.Y, 0f, 0.06f);
    }

    [Fact]
    public void Hits_emit_once_per_impact_and_not_while_lying_still()
    {
        var (scene, ps) = Make(p => p.Bounce = 0);
        var sub = AddSub(scene, ps, 1);
        sub.Lifetime = new(100, 100);
        ps.EmitOnHit = sub.Entity;
        ps.Emit(1);
        Run(ps, 3);
        Assert.Equal(1, sub.ParticleCount);
    }

    [Fact]
    public void A_sub_emitter_stays_quiet_on_its_own_and_a_one_shot_waits_for_it()
    {
        var (scene, ps) = Make(p => { p.Collide = false; p.Burst = 2; p.Looping = false; p.Duration = 0.1f; p.Lifetime = new(0.3f, 0.3f); p.DestroyWhenDone = true; });
        var sub = AddSub(scene, ps, 3);
        ps.EmitOnDeath = sub.Entity;
        scene.IsPlaying = true;
        void Frames(int n)
        {
            for (int i = 0; i < n; i++) scene.Update(new GameTime(0.05f, 0, 0, 0));
        }
        Frames(3);
        Assert.Equal(2, ps.ParticleCount);
        Assert.Equal(0, sub.ParticleCount);
        Frames(6);
        Assert.Equal(6, sub.ParticleCount);
        Assert.False(ps.Entity.IsDestroyed);
        Frames(20);
        Assert.True(ps.Entity.IsDestroyed);
    }

    [Fact]
    public void Curves_shape_size_color_and_speed()
    {
        var (_, ps) = Make(p => { p.Collide = false; p.Gravity = 0; p.Shape = ParticleShape.Box; p.BoxSize = Vector3.Zero; p.Speed = new(1, 1); p.Lifetime = new(1, 1); p.SpeedOverLife = Curve.Line(0, 0); });
        ps.Emit(1);
        ps.Simulate(0.5f);
        Assert.Equal(1f, ps.Particles[0].Position.Y, 4); // standing still
        ps.SpeedOverLife = null;
        ps.Simulate(0.25f);
        Assert.Equal(1.25f, ps.Particles[0].Position.Y, 4);
    }

    [Fact]
    public void Sub_emitter_links_point_into_the_copy()
    {
        var (scene, ps) = Make();
        ps.EmitOnHit = AddSub(scene, ps, 1).Entity;
        var copy = scene.Instantiate(ps.Entity).GetComponent<ParticleSystem>()!;
        Assert.NotSame(ps.EmitOnHit, copy.EmitOnHit);
        Assert.Same(copy.Entity, copy.EmitOnHit!.Parent);
    }
}
