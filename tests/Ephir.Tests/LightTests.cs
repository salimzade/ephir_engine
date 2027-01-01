using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>Lights, and the material settings that decide how surfaces answer to them.</summary>
[Collection("ComponentTypes")]
public sealed class LightTests
{
    static Light Add(Scene scene, LightType type, Vector3 position = default)
    {
        var e = scene.CreateEntity(type.ToString());
        e.Transform.Position = position;
        var light = e.AddComponent<Light>();
        light.Type = type;
        return light;
    }

    static LightSet Collect(Scene scene, Vector3 focus = default)
    {
        var set = new LightSet();
        set.Collect(scene, focus);
        return set;
    }

    static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);

    static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"{expected} / {actual}");

    [Fact]
    public void A_scene_without_lights_has_a_sun_until_one_is_added()
    {
        var scene = new Scene("s");
        var sun = Collect(scene);
        Assert.Equal(1, sun.Count);
        Near(new Vector3(0.95f, 0.9f, 0.8f), Xyz(sun.Lights[0].Color));
        Assert.True(sun.Lights[0].Direction.Y < -0.5f);

        var created = Light.CreateSun(scene); // looks the same
        var same = Collect(scene);
        Assert.Equal(1, same.Count);
        Near(Xyz(sun.Lights[0].Direction), Xyz(same.Lights[0].Direction));
        Near(Xyz(sun.Lights[0].Color), Xyz(same.Lights[0].Color));

        created.Enabled = false; // night, not the built-in sun again
        Assert.Equal(0, Collect(scene).Count);
    }

    [Fact]
    public void Only_lights_that_light_something_are_taken()
    {
        var scene = new Scene("s");
        Add(scene, LightType.Point).Intensity = 0;
        Add(scene, LightType.Spot).Range = 0;
        Add(scene, LightType.Point).Entity.Active = false;
        Assert.Equal(0, Collect(scene).Count);

        var lamp = Add(scene, LightType.Point, new Vector3(1, 2, 3));
        (lamp.Color, lamp.Intensity, lamp.Range) = (new Color(1f, 0.5f, 0f), 3f, 4f);
        var set = Collect(scene);
        Assert.Equal(1, set.Count);
        Assert.Equal(new Vector4(1, 2, 3, 4), set.Lights[0].Position);
        Near(new Vector3(3, 1.5f, 0), Xyz(set.Lights[0].Color));
        Assert.Equal((float)LightType.Point, set.Lights[0].Direction.W);
    }

    [Fact]
    public void A_spot_shines_along_its_entity_and_ends_at_its_angle()
    {
        var scene = new Scene("s");
        var spot = Add(scene, LightType.Spot);
        spot.Transform.LocalEulerAngles = new Vector3(-90, 0, 0);
        (spot.SpotAngle, spot.Softness) = (60f, 0.5f);
        var gpu = Collect(scene).Lights[0];
        Near(-Vector3.UnitY, Xyz(gpu.Direction));
        float At(float degrees) => Math.Clamp(MathF.Cos(degrees * MathF.PI / 180f) * gpu.Cone.X + gpu.Cone.Y, 0f, 1f);
        Assert.Equal(1f, At(0));
        Assert.Equal(1f, At(14.9f), 2);
        Assert.InRange(At(22), 0.2f, 0.8f);
        Assert.Equal(0f, At(30), 3);
        Assert.Equal(0f, At(80));

        spot.Softness = 0; // a sharp edge, not a division by zero
        gpu = Collect(scene).Lights[0];
        Assert.Equal(1f, At(29));
        Assert.Equal(0f, At(31));
    }

    [Fact]
    public void Too_many_lights_keep_the_sun_and_the_nearest()
    {
        var scene = new Scene("s");
        for (int i = 0; i < LightSet.Max + 20; i++) Add(scene, LightType.Point, new Vector3(i * 10, 0, 0));
        Light.CreateSun(scene);
        var set = Collect(scene);
        Assert.Equal(LightSet.Max, set.Count);
        Assert.Equal((float)LightType.Directional, set.Lights[0].Direction.W);
        Assert.Equal(0f, set.Lights[1].Position.X);
        Assert.Equal((LightSet.Max - 2) * 10f, set.Lights[LightSet.Max - 1].Position.X);

        var far = Collect(scene, new Vector3((LightSet.Max + 19) * 10, 0, 0));
        Assert.Equal((LightSet.Max + 19) * 10f, far.Lights[1].Position.X);
    }

    [Fact]
    public void Lights_are_saved_and_show_only_the_settings_of_their_type()
    {
        var scene = new Scene("s");
        var light = Add(scene, LightType.Spot);
        (light.SpotAngle, light.Softness, light.Range, light.Intensity) = (33f, 0.1f, 12f, 2.5f);
        var read = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).Find("Spot")!.GetComponent<Light>()!;
        Assert.Equal((LightType.Spot, 33f, 0.1f, 12f, 2.5f), (read.Type, read.SpotAngle, read.Softness, read.Range, read.Intensity));

        string[] Shown() => Members.Of(typeof(Light)).Where(m => m.IsVisible(read)).Select(m => m.Name).ToArray();
        Assert.Contains("SpotAngle", Shown());
        read.Type = LightType.Point;
        Assert.DoesNotContain("SpotAngle", Shown());
        Assert.Contains("Range", Shown());
        read.Type = LightType.Directional;
        Assert.DoesNotContain("Range", Shown());
        Assert.Contains("Intensity", Shown());
    }

    [Fact]
    public void Materials_save_how_they_are_lit()
    {
        var m = new Material { Shading = MaterialShading.Toon, Metallic = 0.5f, Roughness = 0.25f, ToonSteps = 4 };
        foreach (var read in (Material[])[Material.Parse(m.ToJson()), m.Clone()])
            Assert.Equal((MaterialShading.Toon, 0.5f, 0.25f, 4), (read.Shading, read.Metallic, read.Roughness, read.ToonSteps));
        m = new Material { NormalMap = "n.png", NormalStrength = 0.5f, SurfaceMap = "s.png", OcclusionMap = "o.png", OcclusionStrength = 0.75f };
        foreach (var read in (Material[])[Material.Parse(m.ToJson()), m.Clone()])
            Assert.Equal(("n.png", 0.5f, "s.png", "o.png", 0.75f), (read.NormalMap, read.NormalStrength, read.SurfaceMap, read.OcclusionMap, read.OcclusionStrength));
        Assert.True(m.Rename("s.png", "t.png"));
        Assert.Equal("t.png", m.SurfaceMap);
        Assert.Equal(1, new Material().ToJson().Count(c => c == ':')); // only the format version
        Assert.Equal(MaterialShading.Unlit, Material.Parse("""{ "ephirMaterial": 1, "unlit": true }""").Shading); // before Shading
    }

    static ModelMaterial Load(JsonObject material)
    {
        var json = new JsonObject { ["asset"] = new JsonObject { ["version"] = "2.0" }, ["materials"] = new JsonArray(material) };
        return GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString())).Materials[0];
    }

    [Fact]
    public void Images_of_numbers_are_averaged_as_they_are()
    {
        byte[] pixels = [0, 100, 255, 0, 255, 200, 255, 0]; // alpha has no say
        var settings = new TextureImportSettings { Mipmaps = true, Compress = true, Linear = true };
        var image = TextureImporter.Import(2, 1, pixels, settings);
        Assert.Equal(TexturePixelFormat.Rgba8, image.Format);
        Assert.Equal([128, 150, 255, 0], image.Levels[1]);
        Assert.NotEqual(TextureImporter.EmbeddedKey([], settings, true), TextureImporter.EmbeddedKey([], settings with { Linear = false }, true));
        var flat = Enumerable.Repeat((byte[])[128, 128, 255, 255], 15).SelectMany(p => p).ToArray();
        Assert.Equal(flat[..8], TextureImporter.Import(5, 3, flat, new TextureImportSettings { MaxSize = 2, Linear = true }).Levels[0]);
    }

    [Fact]
    public void Models_bring_roughness_and_normal_textures()
    {
        var m = Load(new JsonObject
        {
            ["pbrMetallicRoughness"] = new JsonObject { ["metallicRoughnessTexture"] = new JsonObject { ["index"] = 2, ["texCoord"] = 1 } },
            ["normalTexture"] = new JsonObject { ["index"] = 1, ["texCoord"] = 1, ["scale"] = 0.5 },
        });
        Assert.Equal((-1, 2, 1, 0.5f, 1), (m.BaseColorTexture, m.MetallicRoughnessTexture, m.NormalTexture, m.NormalScale, m.UvSet));
        Assert.Equal((-1, 1f), (m.OcclusionTexture, m.OcclusionStrength));
        var shaded = Load(new JsonObject { ["occlusionTexture"] = new JsonObject { ["index"] = 3, ["strength"] = 0.25 } });
        Assert.Equal((3, 0.25f), (shaded.OcclusionTexture, shaded.OcclusionStrength));

        // Coordinates that differ from the base color's can't be used.
        var other = Load(new JsonObject
        {
            ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = 0 } },
            ["normalTexture"] = new JsonObject { ["index"] = 1, ["texCoord"] = 1 },
        });
        Assert.Equal((0, -1, 0), (other.BaseColorTexture, other.NormalTexture, other.UvSet));
    }
}
