using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>What is left out of a frame: shadow maps that are still right, and parts of meshes that are out of sight.</summary>
[Collection("ComponentTypes")]
public sealed class VisibilityTests
{
    static readonly Matrix4x4 Lamp = Matrix4x4.CreateTranslation(1, 2, 3);

    static ShadowContent Content(ulong still, ulong moving = 0, bool restless = false) => new()
    {
        Still = still, StillCount = still > 0 ? 1 : 0, StillTriangles = still > 0 ? 1000 : 0,
        Moving = moving, MovingCount = moving > 0 || restless ? 1 : 0, Restless = restless,
    };

    [Fact]
    public void A_shadow_map_is_drawn_again_only_when_something_changed()
    {
        var cache = new ShadowCache();
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp, Content(0, 5), 100));
        Assert.Equal(ShadowWork.Keep, cache.Update(4, Lamp, Content(0, 5), 100));
        Assert.Equal(ShadowWork.Keep, cache.Update(4, Lamp, Content(5), 100)); // the same thing, now known to be still
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp, Content(6), 100));
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp * 2, Content(6), 100)); // the lamp moved
        Assert.Equal(ShadowWork.All, cache.Update(5, Lamp * 2, Content(6), 100)); // another map
        Assert.Equal(ShadowWork.Keep, cache.Update(4, Lamp * 2, Content(6), 100));
        cache.Forget(4, 24);
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp * 2, Content(6), 100));
    }

    [Fact]
    public void What_moves_is_drawn_on_top_of_what_stands_still()
    {
        var cache = new ShadowCache();
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp, Content(7, 1), 100));
        Assert.Equal(ShadowWork.StillAndMoving, cache.Update(4, Lamp, Content(7, 2), 100));
        Assert.Equal(ShadowWork.Moving, cache.Update(4, Lamp, Content(7, 3), 100));
        Assert.Equal(ShadowWork.Keep, cache.Update(4, Lamp, Content(7, 3), 100));
        Assert.Equal(ShadowWork.Moving, cache.Update(4, Lamp, Content(7), 100)); // it left
        Assert.Equal(ShadowWork.Keep, cache.Update(4, Lamp, Content(7), 100));
        Assert.Equal(ShadowWork.All, cache.Update(4, Lamp, Content(8, 4), 100)); // a wall moved
        Assert.Equal(ShadowWork.StillAndMoving, cache.Update(4, Lamp, Content(8, 5), 100));
        for (int i = 0; i < 3; i++) Assert.Equal(ShadowWork.Moving, cache.Update(4, Lamp, Content(8, 5, restless: true), 100));
    }

    [Fact]
    public void A_few_triangles_or_a_light_that_moves_are_not_worth_a_second_map()
    {
        var cache = new ShadowCache();
        for (ulong i = 1; i < 5; i++) Assert.Equal(ShadowWork.All, cache.Update(4, Lamp, Content(7, i), 1001));
        for (ulong i = 1; i < 5; i++) Assert.Equal(ShadowWork.All, cache.Update(4, Lamp * (i + 1), Content(7, i), 100));
    }

    [Fact]
    public void Things_are_still_after_a_while_without_a_change()
    {
        var cache = new ShadowCache();
        for (int frame = 0; frame < ShadowCache.StillAfter + 5; frame++)
        {
            cache.Begin();
            Assert.Equal(frame >= ShadowCache.StillAfter, cache.IsStill(1));
            Assert.False(cache.IsStill(100 + (ulong)frame));
            Assert.False(cache.IsStill(0));
        }
        cache.Begin();
        cache.Begin(); // gone for a frame
        Assert.False(cache.IsStill(1));
    }

    [Fact]
    public void Lights_keep_their_maps_while_others_come_and_go()
    {
        var scene = new Scene("s");
        Light Add(LightType type, float x)
        {
            var e = scene.CreateEntity("light");
            e.Transform.Position = new Vector3(x, 1, 0);
            var light = e.AddComponent<Light>();
            (light.Type, light.Range, light.Shadows) = (type, 8, true);
            return light;
        }
        var camera = new Camera { Pitch = 30, Distance = 12, FieldOfView = 60 };
        var plan = new ShadowPlan();
        var ground = new Bounds(new Vector3(-50, -0.1f, -50), new Vector3(50, 0, 50));
        Dictionary<Light, int> Build()
        {
            var lights = new LightSet();
            lights.Collect(scene, camera.Target);
            plan.Build(lights, camera, 16f / 9f, [ground]);
            var used = new bool[ShadowPlan.MaxViews];
            var places = new Dictionary<Light, int>();
            for (int i = 0; i < lights.Count; i++)
            {
                var shadow = lights.Lights[i].Shadow;
                if (shadow.X < 0) continue;
                places[lights.Sources[i]!] = (int)shadow.X;
                for (int k = 0; k < (int)shadow.Y; k++)
                {
                    Assert.False(used[(int)shadow.X + k]); // no map has two lights
                    used[(int)shadow.X + k] = true;
                }
            }
            for (int v = 0; v < used.Length; v++) Assert.Equal(used[v], plan.Uses(v));
            return places;
        }
        Light a = Add(LightType.Spot, 0), b = Add(LightType.Point, 1), c = Add(LightType.Spot, 2);
        var before = Build();
        camera.Target = new Vector3(2, 0, 0); // now the last one is the nearest
        Assert.Equal(before, Build());
        a.Enabled = false;
        var without = Build();
        Assert.Equal((before[b], before[c]), (without[b], without[c]));
        a.Enabled = true;
        Assert.Equal(before, Build());

        // Only gaps that are too small for a point light: everything is placed anew.
        b.Enabled = false;
        var spots = Enumerable.Range(0, 22).Select(i => Add(LightType.Spot, i * 0.1f)).ToList();
        Assert.Equal(24, Build().Count);
        for (int i = 0; i < spots.Count; i += 2) spots[i].Enabled = false;
        b.Enabled = true;
        Assert.Equal(14, Build().Count);
    }

    static MeshPart Grid(int n)
    {
        var vertices = new MeshVertex[(n + 1) * (n + 1)];
        for (int y = 0; y <= n; y++)
        for (int x = 0; x <= n; x++) vertices[y * (n + 1) + x] = new MeshVertex { Position = new Vector3(x, MathF.Sin(x) * 2, y) };
        var indices = new List<uint>();
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            uint a = (uint)(y * (n + 1) + x), b = a + 1, c = a + (uint)n + 1, d = c + 1;
            indices.AddRange([a, c, b, b, c, d]);
        }
        return MeshPart.Create(vertices, [.. indices]);
    }

    static List<(uint, uint, uint)> Triangles(IEnumerable<uint> indices) =>
        indices.Chunk(3).Select(t => (t[0], t[1], t[2])).Order().ToList();

    [Fact]
    public void Blocks_hold_every_triangle_once_and_are_compact()
    {
        var part = Grid(200);
        var original = part.Indices.ToArray();
        var (indices, blocks) = MeshBlocks.Split(part)!.Value;
        Assert.Equal(original, part.Indices); // colliders and picking use them
        Assert.Equal(Triangles(original), Triangles(indices));
        uint next = 0;
        foreach (var block in blocks)
        {
            Assert.Equal(next, block.First);
            next += block.Count;
            Assert.InRange(block.Count, 3u, MeshBlocks.Triangles * 3u);
            for (uint i = block.First; i < next; i++)
            {
                var d = Vector3.Abs(part.Vertices[indices[i]].Position - block.Center) - block.HalfSize;
                Assert.True(MathF.Max(d.X, MathF.Max(d.Y, d.Z)) < 1e-3f);
            }
        }
        Assert.Equal((uint)indices.Length, next);
        Assert.True(blocks.Average(b => b.HalfSize.X * b.HalfSize.Z * 4) < 200 * 200 / 15f);
    }

    [Fact]
    public void Small_and_bent_meshes_stay_whole_and_triangles_in_one_spot_are_no_problem()
    {
        Assert.Null(MeshBlocks.Split(Grid(50)));
        var grid = Grid(100);
        Assert.Null(MeshBlocks.Split(MeshPart.Create(grid.Vertices, grid.Indices, skin: new SkinVertex[grid.Vertices.Length])));
        var spot = MeshPart.Create(new MeshVertex[3], [.. Enumerable.Range(0, MeshBlocks.Smallest * 3).Select(i => (uint)(i % 3))]);
        Assert.Equal(MeshBlocks.Smallest * 3, MeshBlocks.Split(spot)!.Value.Blocks.Sum(b => b.Count));
    }

    [Fact]
    public void Every_triangle_in_sight_is_in_the_pieces_that_are_drawn()
    {
        var part = Grid(200);
        var (indices, blocks) = MeshBlocks.Split(part)!.Value;
        var pieces = new List<(uint First, uint Count)>();
        var random = new Random(4);
        long drawn = 0;
        for (int round = 0; round < 20; round++)
        {
            var world = Matrix4x4.CreateScale(round % 2 == 0 ? 1 : -0.5f, 1, 2) * Matrix4x4.CreateRotationY(random.NextSingle() * 6) * Matrix4x4.CreateTranslation(-50, 0, 20);
            var camera = new Camera { Yaw = random.Next(360), Pitch = random.Next(-20, 80), Distance = 10, FieldOfView = 60 };
            var view = camera.ViewProjection(1.5f);
            MeshBlocks.Visible(blocks, world, new Frustum(view), pieces);
            for (int i = 0; i < indices.Length; i++)
            {
                var p = Vector4.Transform(Vector4.Transform(part.Vertices[indices[i]].Position, world), view);
                bool inside = MathF.Abs(p.X) < p.W && MathF.Abs(p.Y) < p.W && p.Z > 0 && p.Z < p.W;
                if (inside) Assert.Contains(pieces, x => i >= x.First && i < x.First + x.Count);
            }
            drawn += pieces.Sum(x => x.Count);
            for (int i = 1; i < pieces.Count; i++) Assert.True(pieces[i].First > pieces[i - 1].First + pieces[i - 1].Count); // neighbors are joined
        }
        Assert.InRange(drawn, 1, 20L * indices.Length / 2);
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("@fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { return base_color(i); } // no time() here", false, false)]
    [InlineData("@vertex fn vs_main(v: VsIn) -> VsOut { return project(v); }", true, false)]
    [InlineData("@vertex fn vs_main(v: VsIn) -> VsOut { let t = time (); return project(v); }", true, true)]
    [InlineData("@fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { let c = camera_position(); return base_color(i); }", false, true)]
    [InlineData("struct Params { lifetime: f32, timer: f32 };", false, false)]
    public void Shaders_that_move_or_change_by_themselves_are_recognized(string wgsl, bool moves, bool restless)
    {
        Assert.Equal(moves, SpriteShader.MovesVertices(wgsl));
        Assert.Equal(restless, SpriteShader.IsRestless(wgsl));
    }
}
