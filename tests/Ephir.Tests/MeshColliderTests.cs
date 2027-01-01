using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Navigation;
using Xunit;

namespace Ephir.Tests;

/// <summary>Colliders made from models. The models are written to a temporary Assets folder.</summary>
[Collection("ComponentTypes")]
public sealed class MeshColliderTests : IDisposable
{
    const float Dt = 1f / 60f;
    readonly string _root = Directory.CreateTempSubdirectory("ephir-meshcol-").FullName;
    readonly string _previousRoot = Assets.Root;

    public MeshColliderTests()
    {
        Assets.Root = _root;
        Models.Forget();
    }

    public void Dispose()
    {
        Models.Forget();
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Writes a model with one mesh made of boxes (corner to corner), and returns its asset path.</summary>
    string Model(string name, params (Vector3 Min, Vector3 Max)[] boxes)
    {
        var bin = new List<byte>();
        foreach (var (min, max) in boxes)
        {
            Vector3 C(int i) => new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            // Two counter-clockwise triangles per side.
            foreach (var i in (int[])[0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5])
                foreach (var f in (float[])[C(i).X, C(i).Y, C(i).Z]) bin.AddRange(BitConverter.GetBytes(f));
        }
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = name,
                ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = 0 } }),
            }),
            ["accessors"] = new JsonArray(new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = bin.Count / 12, ["type"] = "VEC3" }),
            ["bufferViews"] = new JsonArray(new JsonObject { ["buffer"] = 0, ["byteLength"] = bin.Count }),
            ["buffers"] = new JsonArray(new JsonObject
            {
                ["byteLength"] = bin.Count,
                ["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bin.ToArray()),
            }),
        };
        File.WriteAllBytes(Path.Combine(_root, name + ".gltf"), Encoding.UTF8.GetBytes(json.ToJsonString()));
        return name + ".gltf";
    }

    /// <summary>A gate across X: posts at x = ±1.5, a beam from y = 2 to 3, and an opening 2 wide and 2 high.</summary>
    string Gate() => Model("Gate",
        (new(-2, 0, -0.5f), new(-1, 3, 0.5f)), (new(1, 0, -0.5f), new(2, 3, 0.5f)), (new(-1, 2, -0.5f), new(1, 3, 0.5f)));

    static Scene Playing() => new("Meshes") { IsPlaying = true };

    static MeshCollider Collider(Scene scene, string model, Vector3 position = default, string name = "Mesh")
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = position;
        var c = e.AddComponent<MeshCollider>();
        c.Model = model;
        return c;
    }

    static MeshCollider Shape(Scene scene, string shape, Vector3 position = default, string name = "Shape")
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = position;
        e.AddComponent<MeshRenderer>().Mesh = shape;
        return e.AddComponent<MeshCollider>();
    }

    static void Ground(Scene scene)
    {
        var box = scene.CreateEntity("Ground").AddComponent<BoxCollider>();
        box.Size = new Vector3(40, 1, 40);
        box.Center = new Vector3(0, -0.5f, 0);
    }

    static void Run(Scene scene, float seconds)
    {
        for (int i = 0; i < (int)(seconds / Dt); i++) scene.FixedUpdate(Dt);
    }

    [Fact]
    public void Standing_meshes_keep_their_openings_and_hulls_close_them()
    {
        var scene = Playing();
        var gate = Collider(scene, Gate());
        Assert.False(scene.Physics.Raycast(new Vector3(0, 1, 5), -Vector3.UnitZ, out _), "through the opening");
        Assert.True(scene.Physics.Raycast(new Vector3(1.5f, 1, 5), -Vector3.UnitZ, out var post));
        Assert.Same(gate, post.Collider);
        Assert.Equal(0.5f, post.Point.Z, 3);
        Assert.True(post.Normal.Z > 0.99f, $"{post.Normal}");

        gate.Convex = true;
        scene.FixedUpdate(Dt);
        Assert.True(scene.Physics.Raycast(new Vector3(0, 1, 5), -Vector3.UnitZ, out var hull));
        Assert.Equal(0.5f, hull.Point.Z, 3);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(-1, 1, 1)]
    [InlineData(-2, 1, -1)]
    [InlineData(-1, -1, -1)]
    public void Mirrored_meshes_are_solid_from_the_outside(float x, float y, float z)
    {
        var scene = Playing();
        var c = Collider(scene, Model("Block", (new(1, -1, -1), new(3, 1, 1))));
        c.Transform.LocalScale = new Vector3(x, y, z);
        float middle = 2 * x;
        foreach (var d in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
        {
            Assert.True(scene.Physics.Raycast(new Vector3(middle, 0, 0) - d * 10, d, out var hit), $"from {-d}");
            Assert.True(Vector3.Dot(hit.Normal, d) < -0.99f, $"{d}: {hit.Normal}");
            Assert.Equal(d.X != 0 ? 10 - MathF.Abs(x) : 9, hit.Distance, 3);
        }
    }

    [Theory]
    [InlineData("Cube")]
    [InlineData("Sphere")]
    [InlineData("Cylinder")]
    public void Bodies_land_on_standing_meshes_and_report_one_contact(string dropped)
    {
        var scene = Playing();
        var floor = Shape(scene, "Plane", name: "Floor"); // two triangles: the contact spans both
        floor.Transform.LocalScale = new Vector3(20, 1, 20);
        var body = Shape(scene, dropped, new Vector3(0, 2, 0), "Body");
        body.Entity.AddComponent<Rigidbody>();
        var log = body.Entity.AddComponent<ContactLog>();
        Run(scene, 3);
        Assert.InRange(body.Transform.Position.Y, 0.46f, 0.52f);
        Assert.Equal(["enter Floor"], log.Events);
        Assert.True(log.LastCollision!.Normal.Y > 0.9f, $"{log.LastCollision.Normal}");
    }

    [Fact]
    public void A_mesh_away_from_its_origin_falls_where_it_is_drawn()
    {
        // The hull is centered by the physics engine; the entity must not shift by that.
        var scene = Playing();
        Ground(scene);
        var c = Collider(scene, Model("Offset", (new(4, 1, 0), new(6, 2, 2))), new Vector3(0, 1, 0));
        c.Entity.AddComponent<Rigidbody>();
        Assert.True(scene.Physics.Raycast(new Vector3(5, 10, 1), -Vector3.UnitY, out var before));
        Assert.Equal(3f, before.Point.Y, 3);
        Run(scene, 2);
        Assert.InRange(c.Transform.Position.Y, -1.04f, -0.96f); // its bottom, 1 above the origin, is on the ground
        Assert.InRange(c.Transform.Position.X, -0.05f, 0.05f);
        Assert.True(scene.Physics.Raycast(new Vector3(5, 10, 1), -Vector3.UnitY, out var after));
        Assert.Same(c, after.Collider);
    }

    [Fact]
    public void Hulls_join_other_colliders_in_one_body()
    {
        var scene = Playing();
        Ground(scene);
        var body = scene.CreateEntity("Table");
        body.Transform.Position = new Vector3(0, 1.5f, 0);
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>().Size = new Vector3(2, 0.2f, 2);
        var leg = scene.CreateEntity("Leg", body);
        var c = leg.AddComponent<MeshCollider>();
        c.Model = Model("Leg", (new(-0.9f, -1, -0.9f), new(0.9f, 0, 0.9f)));
        var log = body.AddComponent<ContactLog>();
        Run(scene, 2);
        Assert.InRange(body.Transform.Position.Y, 0.96f, 1.03f);
        Assert.Equal(["enter Ground"], log.Events);
        Assert.Same(c, log.LastCollision!.Collider);
        Assert.InRange(log.LastCollision.Point.Y, -0.1f, 0.1f);
    }

    [Fact]
    public void Flat_meshes_can_be_bodies()
    {
        var scene = Playing();
        Ground(scene);
        var c = Shape(scene, "Plane", new Vector3(0, 1, 0));
        c.Entity.AddComponent<Rigidbody>();
        Run(scene, 2);
        Assert.InRange(c.Transform.Position.Y, -0.05f, 0.05f);
    }

    [Fact]
    public void Triggers_are_solid_inside()
    {
        var scene = Playing();
        var zone = Collider(scene, Model("Zone", (new(-5, -5, -5), new(5, 5, 5))));
        zone.IsTrigger = true;
        var ball = scene.CreateEntity("Ball"); // starts in the middle, far from every wall
        ball.AddComponent<SphereCollider>().Radius = 0.2f;
        ball.AddComponent<Rigidbody>();
        var log = ball.AddComponent<ContactLog>();
        Run(scene, 0.1f);
        Assert.Equal(["trigger enter Mesh"], log.Events);
        Run(scene, 2);
        Assert.Equal(["trigger enter Mesh", "trigger exit Mesh"], log.Events);
    }

    [Fact]
    public void Characters_walk_through_a_gate_and_stop_at_its_post()
    {
        var scene = Playing();
        Ground(scene);
        Collider(scene, Gate());
        CharacterController Walker(float x)
        {
            var e = scene.CreateEntity("Walker");
            e.Transform.Position = new Vector3(x, 0.55f, 3);
            e.AddComponent<CapsuleCollider>();
            return e.AddComponent<CharacterController>();
        }
        var through = Walker(0);
        var blocked = Walker(1.5f);
        for (int i = 0; i < 180; i++)
        {
            through.Move(new Vector3(0, -0.05f, -0.035f));
            blocked.Move(new Vector3(0, -0.05f, -0.035f));
            scene.FixedUpdate(Dt);
        }
        Assert.True(through.Transform.Position.Z < -2, $"{through.Transform.Position}");
        Assert.InRange(blocked.Transform.Position.Z, 0.7f, 0.85f); // the post's face at 0.5 plus the radius
    }

    [Fact]
    public void Sweeps_against_a_mesh_cube_match_a_box()
    {
        // Bepu misses triangles at the end of short sweeps unless they go further than asked (see SweepReserve).
        Scene mesh = Playing(), box = Playing();
        Shape(mesh, "Cube");
        box.CreateEntity("Box").AddComponent<BoxCollider>();
        mesh.FixedUpdate(Dt);
        box.FixedUpdate(Dt);
        var rng = new Random(1);
        float R() => rng.NextSingle() * 2 - 1;
        int hits = 0;
        for (int i = 0; i < 3000; i++)
        {
            var from = new Vector3(R(), R(), R()) * 1.6f;
            if (box.Physics.OverlapBox(from, new Vector3(0.51f, 1.01f, 0.51f)).Count > 0) continue; // starts touching
            var motion = Vector3.Normalize(new Vector3(R(), R(), R())) * MathF.Pow(10, R() * 1.5f - 0.5f);
            bool expected = box.Physics.SweepCapsule(from, 0.25f, 1, motion, out var b, 0, null);
            bool actual = mesh.Physics.SweepCapsule(from, 0.25f, 1, motion, out var m, 0, null);
            if (expected) hits++;
            if (expected && actual) Assert.True(MathF.Abs(b.Distance - m.Distance) < 0.005f, $"{from} {motion}: {b.Distance} / {m.Distance}");
            else if (expected != actual) Assert.True((expected ? b : m).Distance > motion.Length() - 0.005f, $"{from} {motion}: box {expected}, mesh {actual}");
        }
        Assert.True(hits > 50, $"{hits}");
    }

    [Fact]
    public void Changing_the_scale_or_the_mesh_changes_the_collider()
    {
        var scene = Playing();
        var c = Shape(scene, "Cube");
        float Top()
        {
            scene.FixedUpdate(Dt);
            return scene.Physics.Raycast(new Vector3(0.45f, 10, 0.45f), -Vector3.UnitY, out var hit) ? hit.Point.Y : float.NaN;
        }
        Assert.Equal(0.5f, Top(), 3);
        c.Transform.LocalScale = new Vector3(1, 4, 1);
        Assert.Equal(2f, Top(), 3);
        c.Entity.GetComponent<MeshRenderer>()!.Mesh = "Sphere"; // round: nothing at the corner
        Assert.Equal(float.NaN, Top());
        c.Mesh = "Cube"; // its own choice wins over the renderer's
        Assert.Equal(2f, Top(), 3);
    }

    [Fact]
    public void Without_a_mesh_there_is_no_collider()
    {
        var scene = Playing();
        var c = scene.CreateEntity("Empty").AddComponent<MeshCollider>();
        var missing = Collider(scene, "Nope.glb");
        scene.FixedUpdate(Dt);
        Assert.Equal(0, scene.Physics.StaticCount);
        c.DrawOutline((_, _) => Assert.Fail("nothing to draw"));
        missing.Entity.AddComponent<Rigidbody>();
        scene.FixedUpdate(Dt);
        Assert.Equal(0, scene.Physics.BodyCount);
    }

    [Fact]
    public void Outlines_show_what_collides()
    {
        var scene = Playing();
        var c = Collider(scene, Gate(), new Vector3(10, 0, 0));
        List<(Vector3 A, Vector3 B)> Lines()
        {
            var lines = new List<(Vector3, Vector3)>();
            c.DrawOutline((a, b) => lines.Add((a, b)));
            return lines;
        }
        bool Diagonal((Vector3 A, Vector3 B) l)
        {
            var d = Vector3.Abs(l.B - l.A);
            return (d.X > 1e-3f ? 1 : 0) + (d.Y > 1e-3f ? 1 : 0) + (d.Z > 1e-3f ? 1 : 0) > 1;
        }
        var surface = Lines();
        Assert.Equal(34, surface.Count); // three boxes of 12 edges, two of them shared; no diagonals inside the faces
        Assert.DoesNotContain(surface, Diagonal);
        c.Convex = true;
        var hull = Lines();
        Assert.Equal(12, hull.Count); // one box
        Assert.Equal(8, hull.Min(l => MathF.Min(l.A.X, l.B.X)), 3);
        Assert.Equal(12, hull.Max(l => MathF.Max(l.A.X, l.B.X)), 3);
    }

    [Fact]
    public void Navigation_goes_around_meshes()
    {
        var scene = Playing();
        Ground(scene);
        var grid = scene.CreateEntity("Nav").AddComponent<NavGrid>();
        grid.Transform.Position = new Vector3(-5, 0, -5);
        grid.Size = new Vector2(10, 10);
        // Off-center in its own space, so that the changed area has to follow the mesh and not the entity.
        var wall = Collider(scene, Model("Wall", (new(2, 0, -2), new(3, 2, 2))));
        // The wall's top can be stood on but not got to.
        var start = new Vector3(0, 0, -4);
        Assert.False(grid.IsReachable(start, new Vector3(2.5f, 0, 0)));
        Assert.True(grid.IsReachable(start, new Vector3(-2.5f, 0, 0)));
        wall.Transform.Position = new Vector3(-5, 0, 0);
        scene.Update(new GameTime(10, 10, 1, 60));
        Assert.True(grid.IsReachable(start, new Vector3(2.5f, 0, 0)));
        Assert.False(grid.IsReachable(start, new Vector3(-2.5f, 0, 0)));
    }
}
