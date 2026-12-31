using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public enum Mood { Calm, Angry }

public sealed class TestScript : Component
{
    public float Speed = 2.5f;
    public int Lives = 3;
    public string Title = "hello";
    public Mood Mood = Mood.Calm;
    public Vector3 Offset = new(1, 2, 3);
    public Color Tint = new(0.1f, 0.2f, 0.3f, 0.4f);
    public Entity? Target;
    [Serialize] float _secret = 7f;
    [NotSerialized] public float Ignored = 1f;
    public float Secret => _secret;

    public int Starts, Updates;
    public bool DestroySelfOnUpdate, Throw;

    // "protected internal" only because this test assembly can see Ephir.Scenes internals; games write "protected override".
    protected internal override void Start() => Starts++;

    protected internal override void Update(GameTime time)
    {
        Updates++;
        if (Throw) throw new InvalidOperationException("boom");
        if (DestroySelfOnUpdate) Destroy(Entity);
    }
}

[Collection("ComponentTypes")]
public class SceneTests
{
    static GameTime Frame => new(1f / 60f, 0, 0, 60);

    static void AssertNear(Vector3 expected, Vector3 actual, float eps = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) < eps, $"expected {expected}, got {actual}");

    [Fact]
    public void Euler_angles_round_trip_through_quaternions()
    {
        var rng = new Random(1);
        for (int i = 0; i < 200; i++)
        {
            var e = new Vector3(rng.NextSingle() * 170 - 85, rng.NextSingle() * 340 - 170, rng.NextSingle() * 340 - 170);
            var back = Transform.QuaternionToEuler(Transform.EulerToQuaternion(e));
            AssertNear(e, back, 0.01f);
        }
    }

    [Fact]
    public void Child_transforms_follow_their_parent()
    {
        var scene = new Scene();
        var parent = scene.CreateEntity("Parent");
        parent.Transform.LocalPosition = new Vector3(10, 0, 0);
        parent.Transform.LocalEulerAngles = new Vector3(0, 90, 0);
        parent.Transform.LocalScale = new Vector3(2);
        var child = scene.CreateEntity("Child", parent);
        child.Transform.LocalPosition = new Vector3(1, 0, 0);

        // Yaw 90° turns +X toward -Z; scale 2 doubles the offset.
        AssertNear(new Vector3(10, 0, -2), child.Transform.Position);
        AssertNear(Vector3.Transform(Vector3.UnitX, child.Transform.Rotation), Vector3.TransformNormal(Vector3.UnitX, child.Transform.WorldMatrix) / 2);

        child.Transform.Position = new Vector3(10, 4, 0);
        AssertNear(new Vector3(10, 4, 0), child.Transform.Position);
    }

    [Fact]
    public void Reparenting_keeps_world_position()
    {
        var scene = new Scene();
        var a = scene.CreateEntity("A");
        a.Transform.LocalPosition = new Vector3(5, 0, 5);
        a.Transform.LocalEulerAngles = new Vector3(0, 45, 0);
        var b = scene.CreateEntity("B");
        b.Transform.Position = new Vector3(1, 2, 3);

        b.SetParent(a);
        Assert.Equal(a, b.Parent);
        Assert.Single(scene.Roots);
        AssertNear(new Vector3(1, 2, 3), b.Transform.Position);

        b.SetParent(null);
        Assert.Equal(2, scene.Roots.Count);
        AssertNear(new Vector3(1, 2, 3), b.Transform.Position);
        Assert.Throws<InvalidOperationException>(() => a.SetParent(a));
    }

    [Fact]
    public void Scenes_round_trip_through_json()
    {
        var scene = new Scene("Level");
        var hero = scene.CreateEntity("Hero");
        hero.Transform.LocalPosition = new Vector3(1.5f, 0, -2);
        var script = hero.AddComponent<TestScript>();
        script.Speed = 9;
        script.Lives = 1;
        script.Title = "quoted \"text\"";
        script.Mood = Mood.Angry;
        script.Offset = new Vector3(-1, 0.25f, 8);
        script.Tint = new Color(1, 0.5f, 0, 1);
        script.Ignored = 99;
        var sword = scene.CreateEntity("Sword", hero);
        sword.Active = false;
        script.Target = sword;
        hero.AddComponent<SpriteRenderer>().Texture = "Sprites/hero.png";

        var json = SceneSerializer.ToJson(scene);
        var loaded = SceneSerializer.FromJson(json);

        Assert.Equal("Level", loaded.Name);
        Assert.Equal(2, loaded.EntityCount);
        var hero2 = loaded.Find("Hero")!;
        var s2 = hero2.GetComponent<TestScript>()!;
        Assert.Equal(hero.Id, hero2.Id);
        Assert.Equal(9, s2.Speed);
        Assert.Equal(1, s2.Lives);
        Assert.Equal("quoted \"text\"", s2.Title);
        Assert.Equal(Mood.Angry, s2.Mood);
        Assert.Equal(new Vector3(-1, 0.25f, 8), s2.Offset);
        Assert.Equal(new Color(1, 0.5f, 0, 1), s2.Tint);
        Assert.Equal(7f, s2.Secret);
        Assert.Equal(1f, s2.Ignored);
        Assert.Same(loaded.Find("Sword"), s2.Target);
        Assert.False(loaded.Find("Sword")!.Active);
        Assert.Equal(hero2, loaded.Find("Sword")!.Parent);
        Assert.Equal("Sprites/hero.png", hero2.GetComponent<SpriteRenderer>()!.Texture);
        AssertNear(new Vector3(1.5f, 0, -2), hero2.Transform.Position);

        // Saving again gives the same text: stable diffs in git.
        Assert.Equal(json, SceneSerializer.ToJson(loaded));
    }

    [Fact]
    public void Instantiate_copies_with_new_ids_and_remaps_internal_references()
    {
        var scene = new Scene();
        var outsider = scene.CreateEntity("Outsider");
        var root = scene.CreateEntity("Root");
        var child = scene.CreateEntity("Child", root);
        var script = root.AddComponent<TestScript>();
        script.Target = child;
        script.Speed = 4.25f;
        script.Offset = new Vector3(0.5f, -1, 2);
        root.Transform.LocalPosition = new Vector3(1.25f, 0, 3);
        var childScript = child.AddComponent<TestScript>();
        childScript.Target = outsider;

        var copy = scene.Instantiate(root);

        Assert.NotEqual(root.Id, copy.Id);
        Assert.Equal(5, scene.EntityCount);
        var copiedChild = copy.Children.Single();
        Assert.NotSame(child, copiedChild);
        Assert.Same(copiedChild, copy.GetComponent<TestScript>()!.Target);
        Assert.Same(outsider, copiedChild.GetComponent<TestScript>()!.Target);
        // Copies go through in-memory JSON nodes (not text): values must survive that too.
        Assert.Equal(4.25f, copy.GetComponent<TestScript>()!.Speed);
        Assert.Equal(new Vector3(0.5f, -1, 2), copy.GetComponent<TestScript>()!.Offset);
        AssertNear(new Vector3(1.25f, 0, 3), copy.Transform.Position);
    }

    [Fact]
    public void Unknown_component_types_are_kept_when_saving_again()
    {
        const string json = """
            { "ephirScene": 1, "name": "Old", "entities": [
              { "id": "0b8e2c4c7d2e4d1f9a7e3c1b2a4d5e6f", "name": "Thing", "components": [
                { "type": "Ephir.Scenes.Transform", "data": { "LocalPosition": [1, 2, 3] } },
                { "type": "Game.RemovedScript", "data": { "Power": 42, "Name": "x" } } ] } ] }
            """;
        var scene = SceneSerializer.FromJson(json);
        var missing = scene.Find("Thing")!.GetComponent<MissingComponent>()!;
        Assert.Equal("Game.RemovedScript", missing.TypeName);

        var again = SceneSerializer.ToJson(scene);
        Assert.Contains("Game.RemovedScript", again);
        Assert.Contains("\"Power\": 42", again);
        AssertNear(new Vector3(1, 2, 3), scene.Find("Thing")!.Transform.Position);
    }

    [Fact]
    public void Play_mode_calls_start_once_and_only_updates_while_playing()
    {
        var scene = new Scene();
        var script = scene.CreateEntity("A").AddComponent<TestScript>();
        var inactive = scene.CreateEntity("B");
        var sleeping = inactive.AddComponent<TestScript>();
        inactive.Active = false;

        scene.Update(Frame);
        Assert.Equal(0, script.Updates); // edit mode

        scene.IsPlaying = true;
        scene.Update(Frame);
        scene.Update(Frame);
        Assert.Equal(1, script.Starts);
        Assert.Equal(2, script.Updates);
        Assert.Equal(0, sleeping.Updates);
    }

    [Fact]
    public void Destroying_during_update_is_deferred_and_errors_do_not_stop_the_scene()
    {
        var scene = new Scene { IsPlaying = true };
        var doomed = scene.CreateEntity("Doomed");
        doomed.AddComponent<TestScript>().DestroySelfOnUpdate = true;
        scene.CreateEntity("Doomed child", doomed);
        var broken = scene.CreateEntity("Broken").AddComponent<TestScript>();
        broken.Throw = true;
        var fine = scene.CreateEntity("Fine").AddComponent<TestScript>();

        scene.Update(Frame);
        scene.Update(Frame);

        Assert.True(doomed.IsDestroyed);
        Assert.Equal(2, scene.EntityCount);
        Assert.Equal(2, broken.Updates);
        Assert.Equal(2, fine.Updates);
    }

    [Fact]
    public void Raycast_finds_the_nearest_entity_with_bounds()
    {
        var scene = new Scene();
        var near = scene.CreateEntity("Near");
        near.AddComponent<SpriteRenderer>();
        near.Transform.Position = new Vector3(0, 0, 0);
        var far = scene.CreateEntity("Far");
        far.AddComponent<SpriteRenderer>();
        far.Transform.Position = new Vector3(0, 0, -5);

        var hit = scene.Raycast(new Ray(new Vector3(0, 0.5f, 10), -Vector3.UnitZ));
        Assert.Equal(near, hit?.Entity);
        near.Active = false;
        Assert.Equal(far, scene.Raycast(new Ray(new Vector3(0, 0.5f, 10), -Vector3.UnitZ))?.Entity);
    }

    [Theory]
    [InlineData("LocalPosition", "Local Position")]
    [InlineData("_maxHP", "Max HP")]
    [InlineData("speed", "Speed")]
    [InlineData("UIScale2", "UI Scale2")]
    public void Member_names_are_made_readable(string name, string label) => Assert.Equal(label, Members.Nicify(name));

    [Fact]
    public void Camera_component_builds_a_camera_looking_at_its_entity()
    {
        var scene = new Scene();
        var e = scene.CreateEntity("Cam");
        e.Transform.Position = new Vector3(3, 0, 4);
        var cam = e.AddComponent<SceneCamera>();
        cam.Yaw = 45;
        Assert.Same(cam, scene.MainCamera);
        Assert.Equal(new Vector3(3, 0, 4), cam.Camera.Target);
        Assert.Equal(CameraProjection.Orthographic, cam.Camera.Projection);
        cam.Enabled = false;
        Assert.Null(scene.MainCamera);
    }

    [Fact]
    public void A_new_camera_is_flat_and_takes_a_style()
    {
        var cam = new Scene().CreateEntity("Cam").AddComponent<SceneCamera>();
        Assert.Equal((CameraProjection.Orthographic, 0f, 0f), (cam.Projection, cam.Yaw, cam.Pitch)); // 2D: the XY plane

        cam.ApplyStyle(GameStyle.Isometric);
        Assert.Equal((CameraProjection.Orthographic, 45f, Camera.TwoToOnePitch), (cam.Projection, cam.Yaw, cam.Pitch));
        cam.ApplyStyle(GameStyle.ThreeD);
        Assert.Equal(CameraProjection.Perspective, cam.Projection);
        Assert.True(cam.Pitch > 0);
        cam.ApplyStyle(GameStyle.TopDown);
        Assert.Equal((CameraProjection.Orthographic, 0f, 0f), (cam.Projection, cam.Yaw, cam.Pitch));
    }
}
