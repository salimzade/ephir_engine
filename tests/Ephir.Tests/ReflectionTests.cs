using System.Numerics;
using System.Text;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>HDR panoramas, and where the pictures that surfaces reflect come from.</summary>
[Collection("ComponentTypes")]
public sealed class ReflectionTests
{
    /// <summary>Which way a cube texture looks up a place on a face (WebGPU's table); at: right and down, -1 to 1.</summary>
    static Vector3 CubeWay(int face, Vector2 at) => face switch
    {
        0 => new(1, -at.Y, -at.X),
        1 => new(-1, -at.Y, at.X),
        2 => new(at.X, 1, at.Y),
        3 => new(at.X, -1, -at.Y),
        4 => new(at.X, -at.Y, 1),
        _ => new(-at.X, -at.Y, -1),
    };

    [Fact]
    public void Each_face_is_taken_where_the_shader_looks_it_up()
    {
        for (int face = 0; face < 6; face++)
        {
            var (yaw, pitch) = CubeTextureArray.LookInto(face);
            var camera = new Camera { Yaw = yaw, Pitch = pitch, FieldOfView = 90, Distance = 1 };
            foreach (var at in (Vector2[])[new(0, 0), new(0.9f, 0.2f), new(-0.5f, 0.8f)])
            {
                var seen = Vector3.Normalize(camera.Forward + camera.Right * at.X - camera.Up * at.Y);
                var way = Vector3.Normalize(CubeWay(face, at));
                Assert.True(Vector3.Distance(seen, way with { Z = -way.Z }) < 0.01f, $"face {face} at {at}: {seen}, {way}");
            }
        }
    }

    [Fact]
    public void Hdr_files_keep_light_brighter_than_white()
    {
        // 2 × 2 pixels of red, green, blue and a shared exponent: value = byte / 256 * 2^(e - 128)
        byte[] pixels = [128, 64, 0, 129, 128, 128, 128, 136, 0, 0, 0, 0, 128, 0, 0, 128];
        var image = HdrImage.Parse([.. Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 2\n"), .. pixels], 4096);
        Assert.Equal((2, 2, 2), (image.Width, image.Height, image.Levels.Length));
        float[] top = image.Levels[0].Select(h => (float)h).ToArray();
        Assert.Equal(1, top[0], 0.02f);
        Assert.Equal(0.5f, top[1], 0.02f);
        Assert.Equal(128, top[4], 1f);
        Assert.Equal((top[0] + top[4] + top[8] + top[12]) / 4, (float)image.Levels[1][0], 0.1f);
        Assert.Equal((1, 1), (HdrImage.Parse([.. Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 2\n"), .. pixels], 1) is var s ? s.Width : 0, 1));
    }

    [Fact]
    public void Light_that_is_no_number_or_too_bright_is_caught()
    {
        var image = HdrImage.FromPixels(1, 1, [float.NaN, float.PositiveInfinity, -3], 64);
        Assert.Equal([0, 60000, 0, 1], image.Levels[0].Select(h => MathF.Round((float)h / 10) is var r && (float)h > 10 ? r * 10 : (float)h));
    }

    [Fact]
    public void A_panorama_lights_from_above_and_below()
    {
        const int w = 64, h = 32;
        var rgb = new float[w * h * 3];
        for (int y = 0; y < h / 2; y++) for (int x = 0; x < w * 3; x++) rgb[y * w * 3 + x] = 4;
        var (sky, ground) = EnvironmentState.LightOf(HdrImage.FromPixels(w, h, rgb, 4096));
        Assert.Equal(4, sky.X, 0.01f);
        Assert.Equal(0, ground.X, 0.01f);
    }

    [Fact]
    public void The_sky_is_reflected_only_when_asked_for_and_with_any_camera()
    {
        var scene = new Scene("s");
        var e = SceneEnvironment.Create(scene);
        EnvironmentState State(bool perspective)
        {
            var state = new EnvironmentState();
            state.Collect(scene, Color.Black, perspective, null);
            return state;
        }
        Assert.False(State(true).ReflectsSky);
        (e.Reflections, e.ReflectionIntensity) = (true, 0.5f);
        Assert.Equal((true, true, 0.5f), (State(true).ReflectsSky, State(false).ReflectsSky, State(true).ReflectionIntensity));
        e.Sky = SkyType.Background;
        Assert.False(State(true).ReflectsSky);
    }

    [Fact]
    public void Probes_are_saved()
    {
        var scene = new Scene("s");
        var probe = scene.CreateEntity("room").AddComponent<ReflectionProbe>();
        (probe.Size, probe.Offset, probe.BoxProjection, probe.Entity.Transform.Position) = (new(4, 2, 6), new(0, 1, 0), false, new(1, 1, 1));
        var read = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).Find("room")!.GetComponent<ReflectionProbe>()!;
        Assert.Equal((new Vector3(4, 2, 6), new Vector3(0, 1, 0), false), (read.Size, read.Offset, read.BoxProjection));
        Assert.Equal(new Bounds(new(-1, 0, -2), new(3, 2, 4)), read.Box);
    }
}
