using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes;
using Xunit;

namespace Ephir.Tests;

public sealed class ContactLog : Component
{
    public readonly List<string> Events = [];
    public Collision? LastCollision;

    protected internal override void OnCollisionEnter(Collision collision)
    {
        Events.Add($"enter {collision.OtherEntity.Name}");
        LastCollision = collision;
    }

    protected internal override void OnCollisionExit(Collision collision) => Events.Add($"exit {collision.OtherEntity.Name}");
    protected internal override void OnTriggerEnter(Collider other) => Events.Add($"trigger enter {other.Owner.Name}");
    protected internal override void OnTriggerExit(Collider other) => Events.Add($"trigger exit {other.Owner.Name}");
}

public class PhysicsTests
{
    const float Dt = 1f / 60f;

    static Scene PlayingScene()
    {
        var scene = new Scene("Physics") { IsPlaying = true };
        var ground = scene.CreateEntity("Ground");
        var box = ground.AddComponent<BoxCollider>();
        box.Size = new Vector3(20, 1, 20);
        box.Center = new Vector3(0, -0.5f, 0); // top surface at y = 0
        return scene;
    }

    static Entity Crate(Scene scene, Vector3 position, string name = "Crate")
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = position;
        e.AddComponent<BoxCollider>();
        e.AddComponent<Rigidbody>();
        return e;
    }

    static void Run(Scene scene, float seconds)
    {
        for (int i = 0; i < (int)(seconds / Dt); i++) scene.FixedUpdate(Dt);
    }

    [Fact]
    public void Moving_a_body_from_a_script_is_not_undone_by_interpolation()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 0.5f, 0));
        Run(scene, 0.5f);
        crate.Transform.Position = new Vector3(5, 0.5f, 5); // a teleport between fixed steps
        scene.Update(new GameTime(Dt, 1, 1, 60));
        Assert.Equal(new Vector3(5, 0.5f, 5), crate.Transform.Position);
        Run(scene, 0.2f);
        scene.Update(new GameTime(Dt, 2, 2, 60));
        Assert.True(Vector3.Distance(new Vector3(5, 0.5f, 5), crate.Transform.Position) < 0.05f, $"{crate.Transform.Position}");
    }

    [Fact]
    public void A_crate_falls_lands_on_the_ground_and_reports_the_collision()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 3, 0));
        var log = crate.AddComponent<ContactLog>();

        Run(scene, 0.3f);
        Assert.True(crate.Transform.Position.Y < 3f, "gravity pulls it down");
        Run(scene, 2.5f);

        Assert.InRange(crate.Transform.Position.Y, 0.47f, 0.53f); // a 1 m box resting on y = 0
        Assert.Equal(["enter Ground"], log.Events);
        Assert.True(log.LastCollision!.Normal.Y > 0.9f, $"normal points from the ground to the crate: {log.LastCollision.Normal}");
        Assert.True(log.LastCollision.RelativeVelocity.Y < -1f, "it was falling when it hit");
        Assert.True(crate.GetComponent<Rigidbody>()!.IsSleeping, "resting bodies go to sleep");
    }

    [Fact]
    public void Triggers_report_enter_and_exit_without_blocking()
    {
        var scene = PlayingScene();
        var zone = scene.CreateEntity("Zone");
        zone.Transform.Position = new Vector3(0, 4, 0);
        var trigger = zone.AddComponent<BoxCollider>();
        trigger.Size = new Vector3(2, 0.5f, 2);
        trigger.IsTrigger = true;
        var zoneLog = zone.AddComponent<ContactLog>();

        var ball = scene.CreateEntity("Ball");
        ball.Transform.Position = new Vector3(0, 6, 0);
        ball.AddComponent<SphereCollider>().Radius = 0.25f;
        ball.AddComponent<Rigidbody>();
        var ballLog = ball.AddComponent<ContactLog>();

        Run(scene, 3f);

        Assert.InRange(ball.Transform.Position.Y, 0.2f, 0.3f); // passed through the trigger, landed on the ground
        Assert.Equal(["trigger enter Ball", "trigger exit Ball"], zoneLog.Events);
        Assert.Equal(["trigger enter Zone", "trigger exit Zone", "enter Ground"], ballLog.Events);
    }

    [Fact]
    public void Raycasts_hit_the_nearest_collider_and_respect_layers_and_triggers()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(3, 0.5f, 0));
        crate.GetComponent<BoxCollider>()!.Layer = 2;
        var fog = scene.CreateEntity("Fog");
        fog.Transform.Position = new Vector3(0, 5, 0);
        fog.AddComponent<SphereCollider>().IsTrigger = true;

        Assert.True(scene.Physics.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, out var hit));
        Assert.Equal("Ground", hit.Entity.Name);
        Assert.Equal(10f, hit.Distance, 2);
        Assert.Equal(Vector3.UnitY, hit.Normal);

        Assert.True(scene.Physics.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, out hit, hitTriggers: true));
        Assert.Equal("Fog", hit.Entity.Name);
        Assert.Equal(4.5f, hit.Distance, 2);

        Assert.True(scene.Physics.Raycast(new Vector3(-5, 0.5f, 0), Vector3.UnitX, out hit));
        Assert.Equal("Crate", hit.Entity.Name);
        Assert.Equal(7.5f, hit.Distance, 2);
        Assert.False(scene.Physics.Raycast(new Vector3(-5, 0.5f, 0), Vector3.UnitX, out _, layerMask: Layers.Mask(0, 1)));

        var all = scene.Physics.RaycastAll(new Vector3(3, 10, 0), -Vector3.UnitY);
        Assert.Equal(["Crate", "Ground"], all.Select(h => h.Entity.Name));
    }

    [Fact]
    public void Overlap_queries_find_colliders_in_range()
    {
        var scene = PlayingScene();
        Crate(scene, new Vector3(2, 0.5f, 0), "Near");
        Crate(scene, new Vector3(8, 0.5f, 0), "Far");

        var found = scene.Physics.OverlapSphere(new Vector3(0, 0.5f, 0), 2f).Select(c => c.Owner.Name).ToList();
        Assert.Contains("Near", found);
        Assert.Contains("Ground", found);
        Assert.DoesNotContain("Far", found);

        var inBox = scene.Physics.OverlapBox(new Vector3(8, 1, 0), new Vector3(1, 1, 1)).Select(c => c.Owner.Name);
        Assert.Equal(["Far"], inBox);
    }

    [Fact]
    public void Kinematic_bodies_follow_their_transform_and_push_dynamic_ones()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 0.5f, 0));
        var pusher = scene.CreateEntity("Pusher");
        pusher.Transform.Position = new Vector3(-2, 0.5f, 0);
        pusher.AddComponent<BoxCollider>();
        pusher.AddComponent<Rigidbody>().Type = RigidbodyType.Kinematic;
        Run(scene, 0.5f);

        for (int i = 0; i < 90; i++)
        {
            pusher.Transform.Position += new Vector3(2f * Dt, 0, 0);
            scene.FixedUpdate(Dt);
        }
        Assert.Equal(1f, pusher.Transform.Position.X, 2); // only our code moves it
        Assert.True(crate.Transform.Position.X > 1.8f, $"the crate was pushed ahead: {crate.Transform.Position}");
    }

    [Fact]
    public void Moving_a_dynamic_body_by_hand_teleports_it_and_velocity_set_early_applies()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 0.5f, 0));
        var body = crate.GetComponent<Rigidbody>()!;
        body.Velocity = new Vector3(0, 5, 0); // before the body exists in the simulation
        scene.FixedUpdate(Dt);
        Assert.True(body.Velocity.Y > 4.5f);

        crate.Transform.Position = new Vector3(5, 10, 5);
        scene.FixedUpdate(Dt);
        Assert.Equal(5f, crate.Transform.Position.X, 3);
        Assert.True(crate.Transform.Position.Y > 9.8f);
    }

    [Fact]
    public void Colliders_on_children_form_one_body_that_rests_on_its_lowest_part()
    {
        var scene = PlayingScene();
        var cart = scene.CreateEntity("Cart");
        cart.Transform.Position = new Vector3(0, 4, 0);
        cart.AddComponent<Rigidbody>().FreezeRotation = true;
        var top = cart.AddComponent<BoxCollider>();
        top.Size = new Vector3(2, 0.2f, 1);
        var wheel = scene.CreateEntity("Wheel", cart);
        wheel.Transform.LocalPosition = new Vector3(0, -0.6f, 0);
        wheel.AddComponent<SphereCollider>().Radius = 0.3f;
        var log = cart.AddComponent<ContactLog>();

        Run(scene, 3f);
        // The wheel (radius 0.3, 0.6 below the cart's origin) touches the ground: origin at 0.9.
        Assert.InRange(cart.Transform.Position.Y, 0.86f, 0.94f);
        Assert.Equal(["enter Ground"], log.Events);
        Assert.Equal(1, scene.Physics.BodyCount);
    }

    [Fact]
    public void Destroying_or_resizing_things_updates_the_world()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 0.6f, 0));
        var log = crate.AddComponent<ContactLog>();
        Run(scene, 1f);
        Assert.Equal(["enter Ground"], log.Events);

        var groundLog = scene.Find("Ground")!.AddComponent<ContactLog>();
        scene.Destroy(crate);
        scene.FixedUpdate(Dt);
        Assert.Equal(0, scene.Physics.BodyCount);
        Assert.Equal(["exit Crate"], groundLog.Events);

        // Edit mode: queries see a resized collider at once.
        scene.IsPlaying = false;
        scene.Find("Ground")!.GetComponent<BoxCollider>()!.Size = new Vector3(20, 3, 20);
        Assert.True(scene.Physics.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, out var hit));
        Assert.Equal(9f, hit.Distance, 2); // top now at y = 1
    }

    [Fact]
    public void Freeze_rotation_keeps_a_body_upright_and_ignored_layers_pass_through()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(0, 0.5f, 0));
        var body = crate.GetComponent<Rigidbody>()!;
        body.FreezeRotation = true;
        body.AddTorque(new Vector3(0, 0, 500));
        body.AngularVelocity = new Vector3(3, 0, 0);
        Run(scene, 1f);
        Assert.Equal(Quaternion.Identity, crate.Transform.Rotation);

        var ghost = Crate(scene, new Vector3(4, 2, 0), "Ghost");
        ghost.GetComponent<BoxCollider>()!.Layer = 5;
        scene.Physics.IgnoreLayerCollision(0, 5);
        Run(scene, 1.5f);
        Assert.True(ghost.Transform.Position.Y < -1f, "falls through the ground it ignores");
    }

    [Fact]
    public void Colliders_and_bodies_are_saved_with_the_scene()
    {
        var scene = PlayingScene();
        var crate = Crate(scene, new Vector3(1, 2, 3));
        crate.GetComponent<Rigidbody>()!.Mass = 12;
        crate.GetComponent<BoxCollider>()!.IsTrigger = true;
        var capsule = crate.AddComponent<CapsuleCollider>();
        capsule.Height = 1.8f;

        var copy = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).Find("Crate")!;
        Assert.Equal(12, copy.GetComponent<Rigidbody>()!.Mass);
        Assert.True(copy.GetComponent<BoxCollider>()!.IsTrigger);
        Assert.Equal(1.8f, copy.GetComponent<CapsuleCollider>()!.Height);
    }
}
