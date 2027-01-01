using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Baking;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>Light that is worked out beforehand: what the baker finds, and how it is kept.</summary>
[Collection("ComponentTypes")]
public sealed class BakedLightTests
{
    static MeshRenderer Add(Scene scene, string mesh, Vector3 at, Vector3 size, Color? tint = null, bool still = true)
    {
        var e = scene.CreateEntity(mesh);
        (e.Transform.LocalPosition, e.Transform.LocalScale) = (at, size);
        var r = e.AddComponent<MeshRenderer>();
        (r.Mesh, r.Static, r.Tint) = (mesh, still, tint ?? Color.White);
        return r;
    }

    /// <summary>Even light of 1 from all sides.</summary>
    static Scene WhiteSky()
    {
        var scene = new Scene();
        var env = scene.CreateEntity("Sky").AddComponent<SceneEnvironment>();
        (env.Ambient, env.AmbientSky, env.AmbientGround, env.AmbientIntensity) = (AmbientType.Colors, Color.White, Color.White, 1);
        return scene;
    }

    static Light Lamp(Scene scene, LightType type, LightBaking baking, Vector3 at = default)
    {
        var e = scene.CreateEntity("Lamp");
        e.Transform.LocalPosition = at;
        var light = e.AddComponent<Light>();
        (light.Type, light.Baking) = (type, baking);
        return light;
    }

    static BakedLightData Bake(Scene scene, float detail = 4, int samples = 64, float spacing = 1)
    {
        var settings = scene.CreateEntity("Baked").AddComponent<BakedLight>();
        (settings.Detail, settings.Samples, settings.ProbeSpacing) = (detail, samples, spacing);
        return LightBaker.Prepare(scene, settings).Run();
    }

    /// <summary>The light on the surface of an object at a point, as the shader would read it.</summary>
    static Vector3 LightAt(BakedLightData data, MeshRenderer r, Vector3 point, Vector3 normal)
    {
        var o = data.Objects.Single(x => x.Entity == r.Entity.Id);
        var mesh = r.Source!.Value.Mesh;
        for (int p = 0; p < o.Parts.Length; p++)
        {
            var part = o.Parts[p]!;
            for (int i = 0; i < part.Indices!.Length; i += 3)
            {
                var w = new Vector3[3];
                var uv = new Vector2[3];
                int page = 0;
                for (int k = 0; k < 3; k++)
                {
                    uint v = part.Indices[i + k];
                    w[k] = Vector3.Transform(mesh.Parts[p].Vertices[part.Sources![v]].Position, o.World);
                    uint place = part.Values[v];
                    (uv[k], page) = (new Vector2(place & 16383, place >> 14 & 16383) / 16383f * data.PageSize, (int)(place >> 28));
                }
                var n = Vector3.Normalize(Vector3.Cross(w[1] - w[0], w[2] - w[0]));
                if (Vector3.Dot(n, normal) < 0.99f || MathF.Abs(Vector3.Dot(point - w[0], n)) > 0.01f) continue;
                var right = Vector3.Normalize(w[1] - w[0]);
                var up = Vector3.Cross(n, right);
                Vector2 Flat(Vector3 q) => new(Vector3.Dot(q - w[0], right), Vector3.Dot(q - w[0], up));
                var s = LightmapCharts.Shares(Flat(point), Flat(w[0]), Flat(w[1]), Flat(w[2]));
                if (s.X < -1e-4f || s.Y < -1e-4f || s.Z < -1e-4f) continue;
                var at = uv[0] * s.X + uv[1] * s.Y + uv[2] * s.Z;
                return BakedLightData.Unpack(data.Pages[page][(int)at.Y * data.PageSize + (int)at.X]);
            }
        }
        throw new InvalidOperationException("no surface there");
    }

    [Fact]
    public void Light_survives_being_packed()
    {
        foreach (var light in (Vector3[])[new(1), new(0.2f, 0.5f, 0.01f), new(30, 2, 7), new(511.6f, 1, 1), new(0.001f, 0.0005f, 0)])
        {
            float most = MathF.Max(light.X, MathF.Max(light.Y, light.Z));
            Assert.True(Vector3.Distance(light, BakedLightData.Unpack(BakedLightData.Pack(light))) < most * 0.005f, $"{light}");
        }
        Assert.Equal(Vector3.Zero, BakedLightData.Unpack(BakedLightData.Pack(new Vector3(-1, float.NaN, 0))));
    }

    [Fact]
    public void Rays_meet_the_same_triangle_as_when_each_is_tried()
    {
        var random = new Random(5);
        Vector3 Point(float size) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
        var corners = new Vector3[3000];
        for (int i = 0; i < corners.Length; i += 3)
        {
            var at = Point(20);
            for (int k = 0; k < 3; k++) corners[i + k] = at + Point(3);
        }
        var bvh = new TriangleBvh(corners);
        int hits = 0;
        for (int r = 0; r < 300; r++)
        {
            Vector3 from = Point(30), way = Vector3.Normalize(Point(1));
            float nearest = float.MaxValue;
            for (int i = 0; i < corners.Length; i += 3)
                if (new TriangleBvh(corners[i..(i + 3)]).Trace(from, way, 1000, out var one)) nearest = MathF.Min(nearest, one.Distance);
            bool found = bvh.Trace(from, way, 1000, out var hit);
            Assert.Equal(nearest < 1000, found);
            Assert.Equal(found, bvh.Trace(from, way, 1000, out _, any: true));
            if (!found) continue;
            hits++;
            Assert.Equal(nearest, hit.Distance, 0.001f);
        }
        Assert.InRange(hits, 50, 299);
    }

    [Fact]
    public void An_open_floor_gets_the_light_of_the_sky()
    {
        var scene = WhiteSky();
        Lamp(scene, LightType.Directional, LightBaking.Realtime);
        var floor = Add(scene, "Plane", Vector3.Zero, new(10, 1, 10));
        var light = LightAt(Bake(scene), floor, new(1, 0, 1), Vector3.UnitY);
        Assert.Equal(1, light.X, 0.02f);
        Assert.Equal(1, light.Z, 0.02f);
    }

    [Fact]
    public void Corners_are_darker_and_walls_color_what_is_near()
    {
        var scene = WhiteSky();
        Lamp(scene, LightType.Directional, LightBaking.Realtime);
        var floor = Add(scene, "Plane", Vector3.Zero, new(10, 1, 10));
        Add(scene, "Cube", new(-3, 2, 0), new(1, 4, 10), new Color(0.8f, 0.05f, 0.05f));
        var data = Bake(scene, samples: 256);
        var near = LightAt(data, floor, new(-2.3f, 0, 0), Vector3.UnitY);
        var far = LightAt(data, floor, new(4, 0, 0), Vector3.UnitY);
        Assert.True(near.Y < far.Y * 0.75f, $"{near} {far}");
        Assert.True(near.X > near.Y * 1.1f, $"{near}");
        // Something that stands by the wall: red from its side.
        var (r, g, _) = data.Probes!.At(new(-2, 1, 0));
        Assert.True(g.X > 0.2f, $"the open side is brighter: {g}");
        Assert.True(r.X < g.X - 0.1f, $"but the wall sends red back: {r} {g}");
    }

    [Fact]
    public void A_baked_lamp_lights_and_throws_shadows_but_a_realtime_one_does_not()
    {
        foreach (var baking in Enum.GetValues<LightBaking>())
        {
            var scene = new Scene();
            var env = scene.CreateEntity("Sky").AddComponent<SceneEnvironment>();
            (env.Ambient, env.AmbientIntensity) = (AmbientType.Colors, 0);
            var floor = Add(scene, "Plane", Vector3.Zero, new(10, 1, 10));
            Add(scene, "Cube", new(0, 1, 0), new(2, 0.2f, 2));
            var lamp = Lamp(scene, LightType.Point, baking, new(0, 3, 0));
            (lamp.Range, lamp.Intensity) = (20, 2);
            var data = Bake(scene, spacing: 0.5f);
            var open = LightAt(data, floor, new(3.5f, 0, 0), Vector3.UnitY);
            var shaded = LightAt(data, floor, new(0.3f, 0, 0), Vector3.UnitY);
            Assert.Equal(baking == LightBaking.Baked, open.X > 0.2f);
            Assert.True(shaded.X < 0.15f, $"{baking}: {shaded}");
            Assert.Equal(baking != LightBaking.Realtime, data.Probes!.At(new(2, 0.5f, 0)).R.W > 0.01f); // the floor sends some on
        }
    }

    [Fact]
    public void The_sun_of_a_panorama_becomes_a_light_that_gives_as_much()
    {
        const int width = 256, height = 128;
        var pixels = new Vector3[width * height];
        Array.Fill(pixels, new Vector3(0.5f));
        for (int y = 30; y < 33; y++)
        for (int x = 190; x < 193; x++) pixels[y * width + x] = new Vector3(900, 800, 600);
        float turn = 0.1f;
        Vector3 Total(Vector3 normal)
        {
            Vector3 sum = default;
            for (int i = 0; i < pixels.Length; i++)
            {
                var (sin, cos) = MathF.SinCos((i / width + 0.5f) / height * MathF.PI);
                var (east, north) = MathF.SinCos(((i % width + 0.5f) / width - 0.5f - turn) * MathF.Tau);
                sum += pixels[i] * (MathF.Max(Vector3.Dot(new(east * sin, cos, -north * sin), normal), 0) * sin * MathF.Tau / (width * height));
            }
            return sum;
        }
        var before = Total(Vector3.UnitY);
        var sun = LightBaker.TakeSun(pixels, width, height, turn)!.Value;
        var way = new Vector3(sun.Direction.X, sun.Direction.Y, sun.Direction.Z);
        var after = Total(Vector3.UnitY) + new Vector3(sun.Color.X, sun.Color.Y, sun.Color.Z) * -way.Y;
        Assert.Equal(before.X, after.X, before.X * 0.01f);
        Assert.Equal(before.Z, after.Z, before.Z * 0.01f);
        Assert.Equal(MathF.Cos(31.5f / height * MathF.PI), -way.Y, 0.01f);
        Assert.True(pixels.Max(p => p.X) < 10);
        Assert.Null(LightBaker.TakeSun(pixels[..width], width, 1, 0)); // an even sky has none
    }

    [Fact]
    public void Baked_lamps_shine_no_more_themselves_once_there_is_baked_light()
    {
        var scene = new Scene();
        Lamp(scene, LightType.Point, LightBaking.Baked);
        Lamp(scene, LightType.Point, LightBaking.Mixed);
        var lights = new LightSet();
        lights.Collect(scene, default);
        Assert.Equal(2, lights.Count);
        lights.Collect(scene, default, baked: true);
        Assert.Equal(1, lights.Count);
    }

    [Fact]
    public void Dense_meshes_keep_light_on_their_vertices()
    {
        var scene = WhiteSky();
        Lamp(scene, LightType.Directional, LightBaking.Realtime);
        var ball = Add(scene, "Sphere", new(0, 1, 0), new(3, 3, 3)).Entity;
        Add(scene, "Plane", new(0, -0.5f, 0), new(10, 1, 10), Color.Black);
        var vertices = ball.GetComponent<MeshRenderer>()!.Source!.Value.Mesh.Parts[0].Vertices;
        var part = Bake(scene, detail: 4).Objects.Single(o => o.Entity == ball.Id).Parts[0]!;
        Assert.Null(part.Sources);
        Assert.Equal(vertices.Length, part.Values.Length);
        float Light(float height) => vertices.Index().Where(v => MathF.Abs(v.Item.Normal.Y - height) < 0.1f).Average(v => BakedLightData.Unpack(part.Values[v.Index]).X);
        Assert.Equal(1, Light(1), 0.05f);
        Assert.InRange(Light(0), 0.4f, 0.75f); // half of what it sees is the black floor, up to its edge
        Assert.True(Light(-0.9f) < 0.25f);
        Assert.NotNull(Bake(scene, detail: 16).Objects.Single(o => o.Entity == ball.Id).Parts[0]!.Sources);
    }

    [Fact]
    public void Files_come_back_as_they_were()
    {
        var scene = WhiteSky();
        var floor = Add(scene, "Plane", Vector3.Zero, new(6, 1, 6));
        Add(scene, "Cube", new(0, 0.1f, 0), new(0.2f, 0.2f, 0.2f));
        var data = Bake(scene, samples: 4);
        Assert.Equal(2, data.Objects.Length);
        Assert.All(data.Objects[1].Parts, Assert.Null); // small: the probes light it
        var bytes = data.ToBytes();
        var back = BakedLightData.Read(bytes);
        Assert.Equal(data.Pages.Length, back.Pages.Length);
        Assert.Equal(data.Pages[0], back.Pages[0]);
        Assert.Equal(data.Objects[0].World, back.Objects[0].World);
        Assert.Equal(data.Objects[0].Parts[0]!.Values, back.Objects[0].Parts[0]!.Values);
        Assert.Equal(data.Objects[0].Parts[0]!.Indices, back.Objects[0].Parts[0]!.Indices);
        Assert.Equal(data.Probes!.Values, back.Probes!.Values);
        Assert.Equal(LightAt(data, floor, default, Vector3.UnitY), LightAt(back, floor, default, Vector3.UnitY));

        Assert.Throws<InvalidDataException>(() => BakedLightData.Read([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => BakedLightData.Read(bytes[..(bytes.Length / 2)]));
        bytes[4]++;
        Assert.Contains("bake again", Assert.Throws<InvalidDataException>(() => BakedLightData.Read(bytes)).Message);
    }

    [Fact]
    public void Nothing_to_bake_is_said_and_baking_can_be_cancelled()
    {
        var scene = WhiteSky();
        Add(scene, "Plane", Vector3.Zero, new(6, 1, 6), still: false);
        var settings = scene.CreateEntity("Baked").AddComponent<BakedLight>();
        Assert.Contains("Static", Assert.Throws<InvalidOperationException>(() => LightBaker.Prepare(scene, settings)).Message);
        Add(scene, "Plane", Vector3.Zero, new(6, 1, 6));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => LightBaker.Prepare(scene, settings).Bake(cancel: cancel.Token));
    }

    sealed class Mover : Component;

    [Fact]
    public void What_something_could_move_does_not_stand_still()
    {
        var scene = new Scene();
        var wall = Add(scene, "Cube", default, Vector3.One);
        wall.Entity.AddComponent<Ephir.Physics.BoxCollider>();
        Assert.True(LightBaker.StandsStill(wall));
        var crate = Add(scene, "Cube", default, Vector3.One);
        crate.Entity.AddComponent<Ephir.Physics.Rigidbody>();
        Assert.False(LightBaker.StandsStill(crate));
        var door = scene.CreateEntity("Door");
        door.AddComponent<Mover>();
        var panel = scene.CreateEntity("Panel", door).AddComponent<MeshRenderer>();
        Assert.False(LightBaker.StandsStill(panel));
    }

    [Fact]
    public void Charts_cover_every_triangle_and_lie_apart()
    {
        // A spiral ramp lies over itself when seen from above.
        var corners = new List<Vector3>();
        const int steps = 40;
        static Vector3 At(int i, float r) => new(MathF.Cos(i * 0.4f) * r, i * 0.1f, -MathF.Sin(i * 0.4f) * r);
        for (int i = 0; i < steps; i++) corners.AddRange([At(i, 1), At(i, 3), At(i + 1, 3), At(i, 1), At(i + 1, 3), At(i + 1, 1)]);
        var charts = LightmapCharts.Cut([.. corners], 8, 256);
        Assert.Equal(Enumerable.Range(0, steps * 2), charts.SelectMany(c => c.Triangles).Order());
        Assert.True(charts.Count > 1);

        const int size = 128;
        int pages = LightmapCharts.Pack(charts, size);
        var used = new HashSet<(int, int, int)>();
        foreach (var c in charts)
        {
            Assert.InRange(c.Page, 0, pages - 1);
            for (int y = 0; y < c.Height; y++)
            for (int x = 0; x < c.Width; x++)
            {
                Assert.True(used.Add((c.Page, c.X + x, c.Y + y)));
                Assert.True(c.X + x < size && c.Y + y < size);
            }
            // No pixel belongs to two triangles of one chart.
            var inside = new HashSet<(int, int)>();
            for (int t = 0; t < c.Triangles.Length; t++)
                foreach (var (x, y) in LightmapCharts.Pixels(c, t, 0))
                    if (LightmapCharts.Shares(new(x + 0.5f, y + 0.5f), c.Corners[t * 3], c.Corners[t * 3 + 1], c.Corners[t * 3 + 2]) is { X: > 0.01f, Y: > 0.01f, Z: > 0.01f })
                        Assert.True(inside.Add((x, y)));
        }
    }
}
