using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes;
using Xunit;

namespace Ephir.Tests;

public class PhysicsJointTests
{
    const float Dt = 1f / 60f;

    static Scene NewScene() => new("Joints") { IsPlaying = true };

    static Entity Body(Scene scene, Vector3 position, RigidbodyType type = RigidbodyType.Dynamic)
    {
        var e = scene.CreateEntity("Body");
        e.Transform.Position = position;
        e.AddComponent<BoxCollider>().Size = new Vector3(0.5f);
        e.AddComponent<Rigidbody>().Type = type;
        return e;
    }

    static void Run(Scene scene, float seconds)
    {
        for (int i = 0; i < (int)(seconds / Dt); i++) scene.FixedUpdate(Dt);
    }

    static Entity Ground(Scene scene, float bounciness = 0)
    {
        var ground = scene.CreateEntity("Ground");
        var box = ground.AddComponent<BoxCollider>();
        (box.Size, box.Center, box.Bounciness) = (new Vector3(40, 1, 40), new Vector3(0, -0.5f, 0), bounciness);
        return ground;
    }

    [Theory]
    [InlineData(0f, 0f, 0.15f)]
    [InlineData(0.5f, 0.4f, 0.65f)] // rises to about bounciness² of the drop
    [InlineData(1f, 1.6f, 2.1f)]
    public void Bouncy_balls_rise_again_and_report_the_hit(float bounciness, float min, float max)
    {
        var scene = NewScene();
        Ground(scene);
        var ball = scene.CreateEntity("Ball");
        ball.Transform.Position = new Vector3(0, 2.5f, 0);
        var sphere = ball.AddComponent<SphereCollider>();
        (sphere.Radius, sphere.Bounciness) = (0.5f, bounciness);
        ball.AddComponent<Rigidbody>().LinearDamping = 0;
        var log = ball.AddComponent<ContactLog>();

        while (log.Events.Count == 0 && ball.Transform.Position.Y > -1) scene.FixedUpdate(Dt);
        Assert.Equal("enter Ground", log.Events[0]);
        float top = 0;
        for (int i = 0; i < 50; i++)
        {
            scene.FixedUpdate(Dt);
            top = MathF.Max(top, ball.Transform.Position.Y - 0.5f);
        }
        Assert.InRange(top, min, max);
    }

    [Fact]
    public void A_bouncy_box_landing_flat_does_not_spin_and_comes_to_rest()
    {
        var scene = NewScene();
        Ground(scene, bounciness: 0.4f);
        var box = Body(scene, new Vector3(0, 3, 0));
        Run(scene, 1f);
        var spin = box.GetComponent<Rigidbody>()!.AngularVelocity;
        Assert.True(spin.Length() < 0.5f, $"{spin} at {box.Transform.Position}");
        Run(scene, 5f);
        Assert.InRange(box.Transform.Position.Y, 0.22f, 0.27f);
        Assert.True(box.GetComponent<Rigidbody>()!.IsSleeping);
    }

    [Fact]
    public void Ball_joint_hangs_from_a_point_in_the_world_until_removed()
    {
        var scene = NewScene();
        var lamp = Body(scene, new Vector3(1, 5, 0));
        var joint = lamp.AddComponent<BallJoint>();
        joint.Anchor = new Vector3(-1, 0, 0); // hangs from (0, 5, 0)
        for (int i = 0; i < 240; i++)
        {
            scene.FixedUpdate(Dt);
            Assert.InRange(Vector3.Distance(joint.WorldAnchor, new Vector3(0, 5, 0)), 0, 0.05f);
        }
        Assert.True(lamp.Transform.Position.Y < 4.9f, "it swings");
        Assert.Equal(1, scene.Physics.JointCount);
        lamp.RemoveComponent(joint);
        Run(scene, 1f);
        Assert.Equal(0, scene.Physics.JointCount);
        Assert.True(lamp.Transform.Position.Y < 1f, "it fell");
    }

    [Fact]
    public void Fixed_joint_keeps_the_arrangement_even_when_a_body_is_rebuilt()
    {
        var scene = NewScene();
        var shelf = Body(scene, new Vector3(0, 5, 0), RigidbodyType.Kinematic);
        shelf.Transform.LocalEulerAngles = new Vector3(0, 90, 0);
        var box = Body(scene, new Vector3(0.8f, 5, 0));
        box.AddComponent<FixedJoint>().ConnectedTo = shelf;
        Run(scene, 1f);
        Assert.InRange(Vector3.Distance(box.Transform.Position, new Vector3(0.8f, 5, 0)), 0, 0.03f);
        box.GetComponent<Rigidbody>()!.Mass = 3; // rebuilds the body in the simulation
        Run(scene, 1f);
        Assert.InRange(Vector3.Distance(box.Transform.Position, new Vector3(0.8f, 5, 0)), 0, 0.05f);
        Assert.True(MathF.Abs(Quaternion.Dot(box.Transform.Rotation, Quaternion.Identity)) > 0.999f);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void Hinge_turns_only_around_its_axis_and_stops_at_its_limits(float direction)
    {
        var scene = NewScene();
        scene.Physics.Gravity = Vector3.Zero;
        var door = Body(scene, new Vector3(0.5f, 1, 0));
        var hinge = door.AddComponent<HingeJoint>();
        hinge.Anchor = new Vector3(-0.5f, 0, 0);
        (hinge.UseLimits, hinge.MinAngle, hinge.MaxAngle) = (true, -30, 80);
        (hinge.MotorSpeed, hinge.MotorTorque) = (90 * direction, 50);
        Run(scene, 3f);
        var euler = door.Transform.LocalEulerAngles;
        Assert.InRange(euler.Y, direction > 0 ? 76 : -34, direction > 0 ? 84 : -26);
        Assert.InRange(MathF.Abs(euler.X) + MathF.Abs(euler.Z), 0, 1f);
        Assert.InRange(Vector3.Distance(hinge.WorldAnchor, new Vector3(0, 1, 0)), 0, 0.03f);
    }

    [Fact]
    public void Slider_moves_along_its_axis_between_its_limits()
    {
        var scene = NewScene();
        var drawer = Body(scene, new Vector3(0, 2, 0));
        var slider = drawer.AddComponent<SliderJoint>();
        (slider.UseLimits, slider.MinDistance, slider.MaxDistance) = (true, 0, 1.5f);
        (slider.MotorSpeed, slider.MotorForce) = (2, 200);
        Run(scene, 0.5f);
        Assert.InRange(drawer.Transform.Position.X, 0.7f, 1.1f);
        Run(scene, 2f);
        Assert.InRange(drawer.Transform.Position.X, 1.45f, 1.55f);
        Assert.InRange(drawer.Transform.Position.Y, 1.95f, 2.05f);
        Assert.True(MathF.Abs(drawer.Transform.Rotation.W) > 0.999f);
    }

    [Fact]
    public void Joints_on_bodies_that_never_rotate_stay_stable()
    {
        var scene = NewScene();
        foreach (var type in new[] { typeof(FixedJoint), typeof(HingeJoint), typeof(SliderJoint), typeof(BallJoint) })
        {
            var e = Body(scene, new Vector3(0, 3, scene.EntityCount * 2));
            e.GetComponent<Rigidbody>()!.FreezeRotation = true;
            var start = e.Transform.Position;
            e.AddComponent(type);
            Run(scene, 1f);
            Assert.InRange(Vector3.Distance(e.Transform.Position, start), 0, 0.05f);
        }
    }

    [Fact]
    public void Rope_only_pulls_and_connected_bodies_pass_through_each_other()
    {
        var scene = NewScene();
        var hook = Body(scene, new Vector3(0, 5, 0), RigidbodyType.Kinematic);
        var weight = Body(scene, new Vector3(0, 5.3f, 0)); // starts inside the hook
        var rope = weight.AddComponent<DistanceJoint>();
        (rope.ConnectedTo, rope.Rope, rope.Distance) = (hook, true, 2);
        Run(scene, 0.3f);
        Assert.True(weight.Transform.Position.Y < 5.1f, "falls freely through the hook while the rope is slack");
        Run(scene, 4f);
        Assert.InRange(weight.Transform.Position.Y, 2.9f, 3.1f);
        scene.Destroy(hook);
        Run(scene, 1f);
        Assert.True(weight.Transform.Position.Y < 1f, "the rope is gone with the hook");
    }

    [Fact]
    public void Layer_settings_round_trip_and_apply_to_a_world()
    {
        var settings = new PhysicsSettings { Gravity = new Vector3(0, -20, 0) };
        settings.Rename(5, "Ghosts");
        settings.SetCollide(0, 5, false);
        var copy = PhysicsSettings.Parse(settings.ToJson());
        Assert.Equal(settings.ToJson(), copy.ToJson());
        Assert.Equal(5, copy.LayerOf("ghosts"));
        var world = NewScene().Physics;
        copy.ApplyTo(world);
        Assert.False(world.LayersCollide(5, 0));
        Assert.True(world.LayersCollide(5, 5));
        Assert.Equal(-20, world.Gravity.Y);
    }
}

public class CharacterControllerTests
{
    const float Dt = 1f / 60f;

    static (Scene, Entity, CharacterController) Make(Vector3 position)
    {
        var scene = new Scene("Character") { IsPlaying = true };
        Block(scene, new Vector3(0, -0.5f, 0), new Vector3(60, 1, 60), "Ground");
        var hero = scene.CreateEntity("Hero");
        hero.Transform.Position = position;
        var capsule = hero.AddComponent<CapsuleCollider>();
        (capsule.Radius, capsule.Height, capsule.Center) = (0.3f, 1.6f, new Vector3(0, 0.8f, 0));
        return (scene, hero, hero.AddComponent<CharacterController>());
    }

    static Entity Block(Scene scene, Vector3 position, Vector3 size, string name = "Block", float tilt = 0)
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = position;
        e.Transform.LocalEulerAngles = new Vector3(0, 0, tilt);
        e.AddComponent<BoxCollider>().Size = size;
        return e;
    }

    static void Walk(Scene scene, CharacterController c, Vector3 speed, float seconds, Action? each = null)
    {
        float fall = 0;
        for (int i = 0; i < (int)(seconds / Dt); i++)
        {
            each?.Invoke();
            fall = c.IsGrounded ? -1 : fall - 9.81f * Dt;
            c.Move((speed + new Vector3(0, fall, 0)) * Dt);
            scene.FixedUpdate(Dt);
        }
    }

    [Fact]
    public void Falls_lands_and_slides_along_walls()
    {
        var (scene, hero, c) = Make(new Vector3(0, 1, 0));
        Block(scene, new Vector3(2, 1, 0), new Vector3(1, 2, 30), "Wall");
        Assert.False(c.IsGrounded);
        Walk(scene, c, Vector3.Zero, 1);
        Assert.True(c.IsGrounded);
        Assert.Equal("Ground", c.Ground!.Entity.Name);
        Assert.InRange(hero.Transform.Position.Y, 0, 0.03f);
        Walk(scene, c, new Vector3(2, 0, 2), 2);
        Assert.InRange(hero.Transform.Position.X, 1.15f, 1.2f); // stopped by the wall
        Assert.InRange(hero.Transform.Position.Z, 3.8f, 4.1f); // and slid along it
        Assert.True(c.HitWall);
    }

    [Theory]
    [InlineData(0.25f, true)]
    [InlineData(0.6f, false)]
    public void Climbs_low_steps_only(float height, bool climbs)
    {
        var (scene, hero, c) = Make(Vector3.Zero);
        Block(scene, new Vector3(6, height / 2, 0), new Vector3(10, height, 10)); // starts at x = 1
        Walk(scene, c, new Vector3(2, 0, 0), 2);
        if (climbs)
        {
            Assert.InRange(hero.Transform.Position.Y, height, height + 0.03f);
            Assert.True(hero.Transform.Position.X > 3.5f, $"{hero.Transform.Position}");
        }
        else Assert.InRange(hero.Transform.Position.X, 0.6f, 0.72f);
    }

    [Theory]
    [InlineData(30f, true)]
    [InlineData(60f, false)]
    public void Walks_up_gentle_slopes_only(float angle, bool climbs)
    {
        var (scene, hero, c) = Make(Vector3.Zero);
        Block(scene, new Vector3(4, 0, 0), new Vector3(12, 0.5f, 10), tilt: angle);
        hero.Transform.Position = new Vector3(-4, 0, 0);
        Walk(scene, c, new Vector3(2, 0, 0), 5);
        if (climbs) Assert.True(hero.Transform.Position.Y > 1f && c.IsGrounded, $"{hero.Transform.Position}");
        else Assert.True(hero.Transform.Position.Y < 0.5f, $"{hero.Transform.Position}");
    }

    [Fact]
    public void Stays_on_the_ground_walking_downhill()
    {
        var (scene, hero, c) = Make(Vector3.Zero);
        Block(scene, new Vector3(0, 2, 0), new Vector3(16, 0.5f, 10), tilt: -20);
        hero.Transform.Position = new Vector3(-3, 3.6f, 0);
        Walk(scene, c, Vector3.Zero, 1);
        Assert.True(c.IsGrounded);
        Walk(scene, c, new Vector3(3, 0, 0), 1.5f, () => Assert.True(c.IsGrounded));
    }

    [Fact]
    public void Rides_a_moving_platform()
    {
        var (scene, hero, c) = Make(new Vector3(0, 0.6f, 0));
        var lift = Block(scene, new Vector3(0, 0.25f, 0), new Vector3(3, 0.5f, 3), "Lift");
        lift.AddComponent<Rigidbody>().Type = RigidbodyType.Kinematic;
        Walk(scene, c, Vector3.Zero, 0.5f);
        Walk(scene, c, Vector3.Zero, 2, () => lift.Transform.Position += new Vector3(1, 1, 0) * Dt);
        Walk(scene, c, Vector3.Zero, 0.1f);
        Assert.InRange(hero.Transform.Position.Y - lift.Transform.Position.Y, 0.24f, 0.3f);
        Assert.InRange(hero.Transform.Position.X, 1.9f, 2.05f);
    }

    [Fact]
    public void Pushes_crates_and_enters_triggers()
    {
        var (scene, hero, c) = Make(Vector3.Zero);
        var crate = Block(scene, new Vector3(1.5f, 0.5f, 0), Vector3.One, "Crate");
        crate.AddComponent<Rigidbody>();
        c.PushForce = 60;
        var zone = Block(scene, new Vector3(0, 0.5f, -3), Vector3.One, "Zone");
        zone.GetComponent<BoxCollider>()!.IsTrigger = true;
        var log = zone.AddComponent<ContactLog>();
        Walk(scene, c, new Vector3(2, 0, 0), 2);
        Assert.True(crate.Transform.Position.X > 1.8f, $"{crate.Transform.Position}");
        hero.Transform.Position = Vector3.Zero;
        Walk(scene, c, new Vector3(0, 0, -2), 3);
        Assert.Equal(["trigger enter Hero", "trigger exit Hero"], log.Events);
    }

    [Fact]
    public void A_ceiling_stops_a_jump()
    {
        var (scene, hero, c) = Make(Vector3.Zero);
        Block(scene, new Vector3(0, 2.5f, 0), new Vector3(4, 1, 4), "Ceiling"); // underside at y = 2
        c.Move(new Vector3(0, 3, 0));
        Assert.True(c.HitCeiling);
        Assert.InRange(hero.Transform.Position.Y, 0.35f, 0.4f);
    }
}
