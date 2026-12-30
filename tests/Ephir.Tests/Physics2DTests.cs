using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes;
using Xunit;

namespace Ephir.Tests;

public sealed class ContactLog2D : Component
{
    public readonly List<string> Events = [];
    public Collision2D? Last;

    protected internal override void OnCollisionEnter2D(Collision2D c)
    {
        Events.Add($"enter {c.OtherEntity.Name}");
        Last = c;
    }

    protected internal override void OnCollisionExit2D(Collision2D c) => Events.Add($"exit {c.OtherEntity.Name}");
    protected internal override void OnTriggerEnter2D(Collider2D other) => Events.Add($"trigger enter {other.Owner.Name}");
    protected internal override void OnTriggerExit2D(Collider2D other) => Events.Add($"trigger exit {other.Owner.Name}");
}

public sealed class Physics2DTests : IDisposable
{
    const float Dt = 1f / 60f;
    readonly Scene _scene = new("2D") { IsPlaying = true };

    public void Dispose() => _scene.Unload();

    Entity Make<T>(string name, Vector3 position, bool body = true) where T : Collider2D, new()
    {
        var e = _scene.CreateEntity(name);
        e.Transform.Position = position;
        e.AddComponent<T>();
        if (body) e.AddComponent<Rigidbody2D>();
        return e;
    }

    Entity Ground()
    {
        var g = Make<BoxCollider2D>("Ground", new Vector3(0, -0.5f, 0), body: false);
        g.GetComponent<BoxCollider2D>()!.Size = new Vector2(40, 1);
        return g;
    }

    void Run(float seconds, Action? each = null)
    {
        for (int i = 0; i < (int)(seconds / Dt); i++)
        {
            each?.Invoke();
            _scene.FixedUpdate(Dt);
        }
    }

    [Fact]
    public void A_crate_lands_sleeps_reports_the_hit_and_keeps_its_depth()
    {
        Ground();
        var crate = Make<BoxCollider2D>("Crate", new Vector3(1, 3, 7));
        var log = crate.AddComponent<ContactLog2D>();
        Run(4);
        Assert.InRange(crate.Transform.Position.Y, 0.47f, 0.53f);
        Assert.Equal(7, crate.Transform.Position.Z);
        Assert.Equal(["enter Ground"], log.Events);
        Assert.True(log.Last!.Normal.Y > 0.9f, $"{log.Last.Normal}");
        Assert.True(log.Last.RelativeVelocity.Y < -3, $"{log.Last.RelativeVelocity}");
        Assert.InRange(log.Last.Point.Y, -0.3f, 0.3f);
        Assert.True(crate.GetComponent<Rigidbody2D>()!.IsSleeping);
        crate.GetComponent<Rigidbody2D>()!.Mass = 5; // rebuilt, still on the ground
        Run(0.2f);
        Assert.Equal(["enter Ground"], log.Events);
        _scene.Destroy(_scene.Find("Ground")!);
        Run(0.5f);
        Assert.Equal(["enter Ground", "exit Ground"], log.Events);
        Assert.True(crate.Transform.Position.Y < 0);
    }

    [Fact]
    public void Triggers_report_without_blocking_and_circles_bounce()
    {
        Ground();
        var zone = Make<BoxCollider2D>("Zone", new Vector3(0, 3, 0), body: false);
        zone.GetComponent<BoxCollider2D>()!.IsTrigger = true;
        var zoneLog = zone.AddComponent<ContactLog2D>();
        var ball = Make<CircleCollider2D>("Ball", new Vector3(0, 5.5f, 0));
        ball.GetComponent<CircleCollider2D>()!.Bounciness = 0.5f;
        var ballLog = ball.AddComponent<ContactLog2D>();
        while (ballLog.Events.Count < 3 && ball.Transform.Position.Y > -1) _scene.FixedUpdate(Dt);
        Assert.Equal(["trigger enter Ball", "trigger exit Ball"], zoneLog.Events);
        Assert.Equal(["trigger enter Zone", "trigger exit Zone", "enter Ground"], ballLog.Events);
        float top = 0;
        Run(0.6f, () => top = MathF.Max(top, ball.Transform.Position.Y));
        Assert.InRange(top, 1.3f, 2f); // 5 m drop, half the speed: about 1.25 m above the resting height
    }

    [Fact]
    public void Children_form_one_body_with_the_given_mass_and_impulses_move_it()
    {
        _scene.Physics2D.Gravity = Vector2.Zero;
        var cart = Make<BoxCollider2D>("Cart", Vector3.Zero);
        var wheel = _scene.CreateEntity("Wheel", cart);
        wheel.Transform.LocalPosition = new Vector3(0, -1, 0);
        wheel.AddComponent<CircleCollider2D>();
        var body = cart.GetComponent<Rigidbody2D>()!;
        (body.Mass, body.FreezeRotation) = (4, true);
        body.AddImpulse(new Vector2(8, 0));
        Run(1);
        Assert.Equal(1, _scene.Physics2D.BodyCount);
        Assert.InRange(body.Velocity.X, 1.98f, 2.02f);
        Assert.InRange(cart.Transform.Position.X, 1.9f, 2.1f);
        Assert.Equal(0, cart.Transform.LocalEulerAngles.Z);
    }

    [Fact]
    public void Kinematic_bodies_push_and_teleports_are_kept()
    {
        Ground();
        var crate = Make<BoxCollider2D>("Crate", new Vector3(0, 0.5f, 0));
        var pusher = Make<CapsuleCollider2D>("Pusher", new Vector3(-2, 0.5f, 0));
        pusher.GetComponent<Rigidbody2D>()!.Type = RigidbodyType.Kinematic;
        Run(1.5f, () => pusher.Transform.Position += new Vector3(2 * Dt, 0, 0));
        Assert.InRange(pusher.Transform.Position.X, 0.95f, 1.01f);
        Assert.True(crate.Transform.Position.X > 1.6f, $"{crate.Transform.Position}");
        crate.Transform.Position = new Vector3(9, 0.5f, 0);
        _scene.Update(new GameTime(Dt, 1, 1, 60));
        Assert.Equal(9, crate.Transform.Position.X);
        Run(0.1f);
        Assert.InRange(crate.Transform.Position.X, 8.9f, 9.4f); // still sliding a little from the push
    }

    [Fact]
    public void Rays_and_overlaps_respect_layers_and_skip_triggers()
    {
        Ground();
        var crate = Make<BoxCollider2D>("Crate", new Vector3(3, 0.5f, 0));
        crate.Transform.LocalEulerAngles = new Vector3(0, 0, 90);
        crate.GetComponent<BoxCollider2D>()!.Layer = 2;
        Make<CircleCollider2D>("Fog", new Vector3(1, 0.5f, 0), body: false).GetComponent<CircleCollider2D>()!.IsTrigger = true;
        var physics = _scene.Physics2D;
        Assert.True(physics.Raycast(new Vector2(-2, 0.5f), Vector2.UnitX, out var hit));
        Assert.Equal("Crate", hit.Entity.Name);
        Assert.Equal(4.5f, hit.Distance, 2);
        Assert.Equal(-1, hit.Normal.X, 3);
        Assert.False(physics.Raycast(new Vector2(-2, 0.5f), Vector2.UnitX, out _, layerMask: Layers.Mask(0)));
        Assert.Equal(["Crate", "Ground"], physics.RaycastAll(new Vector2(3, 5), -Vector2.UnitY).Select(h => h.Entity.Name));
        Assert.Equal(["Crate"], physics.OverlapPoint(new Vector2(3.2f, 0.7f)).Select(c => c.Owner.Name));
        Assert.Equal(2, physics.OverlapCircle(new Vector2(3, 0), 0.4f).Count);
        Assert.Empty(physics.OverlapBox(new Vector2(0, 3), new Vector2(2, 2), 45));
    }

    [Fact]
    public void Ignored_layers_pass_through()
    {
        Ground();
        var ghost = Make<CircleCollider2D>("Ghost", new Vector3(0, 1, 0));
        ghost.GetComponent<CircleCollider2D>()!.Layer = 4;
        _scene.Physics2D.IgnoreLayerCollision(0, 4);
        Run(1);
        Assert.True(ghost.Transform.Position.Y < -2);
    }
}
