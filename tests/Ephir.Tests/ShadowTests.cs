using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>Which shadow maps a frame gets and what they see.</summary>
[Collection("ComponentTypes")]
public sealed class ShadowTests
{
    const float Aspect = 16f / 9f;
    static readonly Bounds Ground = new(new Vector3(-200, -0.1f, -200), new Vector3(200, 0, 200));

    static Camera Camera3D(float pitch = 30) => new() { Pitch = pitch, Distance = 12, FieldOfView = 60 };

    static (ShadowPlan Plan, LightSet Lights) Plan(Scene scene, Camera camera, params Bounds[] objects)
    {
        var lights = new LightSet();
        lights.Collect(scene, camera.Target);
        var plan = new ShadowPlan();
        plan.Build(lights, camera, Aspect, objects);
        return (plan, lights);
    }

    static Light Add(Scene scene, LightType type, Vector3 position, float range = 8)
    {
        var e = scene.CreateEntity(type.ToString());
        e.Transform.Position = position;
        var light = e.AddComponent<Light>();
        (light.Type, light.Range, light.Shadows) = (type, range, true);
        return light;
    }

    /// <summary>Where a point is in a view: x and y from -1 to 1, depth from 0 to 1 when it is inside.</summary>
    static Vector3 In(ShadowPlan plan, int view, Vector3 point)
    {
        var c = Vector4.Transform(new Vector4(point, 1), plan.Views[view].ViewProjection);
        return new Vector3(c.X, c.Y, c.Z) / c.W;
    }

    static bool Inside(Vector3 p) => MathF.Abs(p.X) <= 1.001f && MathF.Abs(p.Y) <= 1.001f && p.Z is >= -0.001f and <= 1.001f;

    [Fact]
    public void Everything_on_the_ground_in_sight_is_in_a_map_of_the_sun()
    {
        foreach (var camera in (Camera[])[Camera3D(), Camera3D(70), Camera.Isometric(new Vector3(5, 0, 3), 12)])
        {
            var scene = new Scene("s");
            Light.CreateSun(scene);
            var (plan, lights) = Plan(scene, camera, Ground);
            Assert.Equal(camera.Projection == CameraProjection.Perspective ? 4 : 1, plan.Cascades);
            Assert.Equal(new Vector4(0, plan.Cascades, 1, 0), lights.Lights[0].Shadow);
            for (int x = 0; x <= 10; x++)
            for (int y = 0; y <= 10; y++)
            {
                if (camera.ScreenPointToRay(new Vector2(x * 160, y * 90), 1600, 900).IntersectPlaneY(0) is not { } p) continue;
                if (Vector3.Dot(p - camera.Position, camera.Forward) > 79 && camera.Projection == CameraProjection.Perspective) continue;
                Assert.Contains(Enumerable.Range(0, plan.Cascades), v => Inside(In(plan, v, p)));
            }
        }
    }

    [Fact]
    public void Shadows_reach_to_the_horizon_from_below_the_tallest_thing()
    {
        // The upper edge of the view looks over the horizon, the lower one at the ground.
        var scene = new Scene("s");
        Light.CreateSun(scene);
        foreach (float pitch in (float[])[2, 14, 28])
        {
            var camera = Camera3D(pitch);
            var tower = new Bounds(new Vector3(-1, 0, -1), new Vector3(1, camera.Position.Y + 0.3f, 1)); // just above the camera
            var (plan, _) = Plan(scene, camera, Ground, tower);
            var ahead = Vector3.Normalize(new Vector3(camera.Forward.X, 0, camera.Forward.Z));
            foreach (float distance in (float[])[0, 10, 30, 50])
                Assert.Contains(Enumerable.Range(0, plan.Cascades), v => Inside(In(plan, v, ahead * distance)));
        }
    }

    [Fact]
    public void Near_shadows_are_finer_and_a_big_ground_does_not_blur_an_isometric_view()
    {
        var scene = new Scene("s");
        Light.CreateSun(scene);
        var (plan, _) = Plan(scene, Camera3D(), Ground);
        for (int i = 1; i < plan.Cascades; i++) Assert.True(plan.Views[i].Texel.X > plan.Views[i - 1].Texel.X);
        Assert.True(plan.Views[0].Texel.X < 0.02f, $"{plan.Views[0].Texel.X}");

        var (iso, _) = Plan(scene, Camera.Isometric(Vector3.Zero, 12), Ground);
        Assert.True(iso.Views[0].Texel.X < 0.025f, $"{iso.Views[0].Texel.X}"); // about two pixels of a 1080p window
    }

    [Fact]
    public void The_maps_move_by_whole_texels_with_the_camera()
    {
        var scene = new Scene("s");
        Light.CreateSun(scene);
        var camera = Camera.Isometric(Vector3.Zero, 12);
        var point = new Vector3(0.3f, 0, 0.2f);
        var (before, _) = Plan(scene, camera, Ground);
        var a = In(before, 0, point);
        camera.Target = new Vector3(0.137f, 0, -0.411f);
        var (after, _) = Plan(scene, camera, Ground);
        var b = In(after, 0, point);
        Assert.Equal(before.Views[0].Texel.X, after.Views[0].Texel.X);
        float dx = (b.X - a.X) * ShadowPlan.SunSize / 2, dy = (b.Y - a.Y) * ShadowPlan.SunSize / 2;
        Assert.True(MathF.Abs(dx) + MathF.Abs(dy) > 1);
        Assert.Equal(MathF.Round(dx), dx, 1);
        Assert.Equal(MathF.Round(dy), dy, 1);
    }

    [Fact]
    public void What_is_out_of_sight_still_throws_its_shadow_into_view()
    {
        var scene = new Scene("s");
        var sun = Light.CreateSun(scene);
        var tower = Bounds.FromCenter(-sun.Transform.Forward * 300, new Vector3(4)); // far up towards the sun
        var (plan, _) = Plan(scene, Camera3D(), Ground, tower);
        Assert.Contains(Enumerable.Range(0, plan.Cascades), v => In(plan, v, tower.Center).Z is >= 0 and < 0.1f);
        Assert.Contains(Enumerable.Range(0, plan.Cascades), v => new Frustum(plan.Views[v].ViewProjection).Intersects(tower));
    }

    [Fact]
    public void A_point_light_sees_every_direction_in_the_order_the_shader_expects()
    {
        var scene = new Scene("s");
        var at = new Vector3(1, 2, 3);
        Add(scene, LightType.Point, at);
        var (plan, lights) = Plan(scene, Camera3D(), Ground);
        Assert.Equal((0, 6), (plan.Cascades, plan.Local));
        Assert.Equal(new Vector4(ShadowPlan.MaxCascades, 6, 1, 0), lights.Lights[0].Shadow);
        Vector3[] sides = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        for (int i = 0; i < 6; i++)
        {
            var p = In(plan, ShadowPlan.MaxCascades + i, at + sides[i] * 4);
            Assert.True(Inside(p) && MathF.Abs(p.X) + MathF.Abs(p.Y) < 1e-3f, $"{i}: {p}");
            Assert.True(Inside(In(plan, ShadowPlan.MaxCascades + i, at + sides[i] * 7.9f)));
            Assert.True(In(plan, ShadowPlan.MaxCascades + i, at + sides[i] * 8.1f).Z > 1);
        }
    }

    [Fact]
    public void A_spot_sees_its_cone()
    {
        var scene = new Scene("s");
        var spot = Add(scene, LightType.Spot, new Vector3(0, 5, 0));
        (spot.Transform.LocalEulerAngles, spot.SpotAngle) = (new Vector3(-90, 0, 0), 60);
        var (plan, _) = Plan(scene, Camera3D(), Ground);
        Assert.Equal(1, plan.Local);
        float edge = 5 * MathF.Tan(MathF.PI / 6);
        Assert.True(Inside(In(plan, ShadowPlan.MaxCascades, new Vector3(edge * 0.99f, 0, 0))));
        Assert.False(Inside(In(plan, ShadowPlan.MaxCascades, new Vector3(edge * 1.1f, 0, 0))));
    }

    [Fact]
    public void Maps_go_to_the_lights_that_matter()
    {
        var scene = new Scene("s");
        Light.CreateSun(scene).Intensity = 0.2f;
        Light.CreateSun(scene);
        for (int i = 0; i < 6; i++) Add(scene, LightType.Point, new Vector3(5 - i, 1, 0)); // the last is the nearest
        Add(scene, LightType.Spot, new Vector3(0, 1, 500)); // out of sight
        Add(scene, LightType.Spot, new Vector3(1, 1, 0)).ShadowStrength = 0;
        var (plan, lights) = Plan(scene, Camera3D(), Ground);
        float First(int light) => lights.Lights[light].Shadow.X;
        Assert.Equal((-1f, 0f), (First(0), First(1))); // the brighter sun
        Assert.Equal(ShadowPlan.MaxLocal, plan.Local);
        Assert.Equal(ShadowPlan.MaxCascades, First(7));
        Assert.Equal(4, Enumerable.Range(2, 6).Count(i => First(i) >= 0));
        Assert.Equal((-1f, -1f), (First(8), First(9)));

        var (none, without) = Plan(scene, Camera3D()); // nothing solid
        Assert.Equal((0, 0), (none.Cascades, none.Local));
        Assert.True(without.Lights[1].Shadow.X < 0);
    }

    [Fact]
    public void Shadow_settings_are_saved_and_shown_when_they_apply()
    {
        var scene = new Scene("s");
        var sun = Light.CreateSun(scene);
        (sun.ShadowStrength, sun.ShadowDistance) = (0.6f, 33);
        scene.CreateEntity("m").AddComponent<MeshRenderer>().CastShadows = false;
        var read = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var light = read.Find("Sun")!.GetComponent<Light>()!;
        Assert.Equal((true, 0.6f, 33f), (light.Shadows, light.ShadowStrength, light.ShadowDistance));
        Assert.False(read.Find("m")!.GetComponent<MeshRenderer>()!.CastShadows);

        string[] Shown() => Members.Of(typeof(Light)).Where(m => m.IsVisible(light) && m.Name.StartsWith("Shadow")).Select(m => m.Name).ToArray();
        Assert.Equal(["Shadows", "ShadowStrength", "ShadowDistance"], Shown());
        light.Type = LightType.Point;
        Assert.Equal(["Shadows", "ShadowStrength"], Shown());
        light.Shadows = false;
        Assert.Equal(["Shadows"], Shown());
    }

    [Theory]
    [InlineData("@fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { if (i.uv.x < 0.5) { discard; } return base_color(i); }", true)]
    [InlineData("@fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { clip_alpha(0.1); return base_color(i); }", true)]
    [InlineData("@fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { /* no discard */ return base_color(i); }", false)]
    [InlineData("@vertex fn vs_main(v: VsIn) -> VsOut { return project(v); } // discard", false)]
    public void Shaders_that_leave_out_pixels_are_recognized(string wgsl, bool discards) => Assert.Equal(discards, SpriteShader.Discards(wgsl));

    [Fact]
    public void A_frustum_keeps_what_is_inside_or_touches_it()
    {
        var camera = Camera3D(0);
        var frustum = new Frustum(camera.ViewProjection(Aspect));
        Assert.True(frustum.Intersects(Bounds.FromCenter(camera.Target, Vector3.One)));
        Assert.True(frustum.Intersects(Ground));
        Assert.False(frustum.Intersects(Bounds.FromCenter(camera.Position - camera.Forward * 3, Vector3.One)));
        Assert.False(frustum.Intersects(camera.Target + camera.Right * 30, 5));
        Assert.True(frustum.Intersects(camera.Target + camera.Right * 15, 8));
    }
}
