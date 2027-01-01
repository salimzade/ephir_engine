using System.Numerics;
using System.Text.RegularExpressions;
using Ephir.Editor.Panels;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Material files, the parameters read from WGSL, and the shared cache. They use the asset folder.</summary>
[Collection("ComponentTypes")]
public sealed class MaterialTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-materials-").FullName;
    readonly string _previousRoot = Assets.Root;

    public MaterialTests()
    {
        Assets.Root = _root;
        AssetDatabase.Reset();
        Materials.Forget();
    }

    public void Dispose()
    {
        Materials.Forget();
        Assets.Root = _previousRoot;
        AssetDatabase.Reset();
        Directory.Delete(_root, recursive: true);
    }

    void Write(string path, string text, int secondsLater = 0)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        if (secondsLater != 0) File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddSeconds(secondsLater));
    }

    static MaterialShader ParseStruct(string fields) =>
        MaterialShader.Parse($"struct P {{\n{fields}\n}};\n@group(2) @binding(0) var<uniform> p: P;");

    // ---------------------------------------------------------------- reading WGSL

    [Fact]
    public void Parameters_get_kinds_ranges_defaults_and_tooltips_from_comments()
    {
        var shader = MaterialShader.Parse("""
            /* struct Params { not: f32 }; */
            struct Params {
                wave_speed: f32,     // @range(0, 5) @default(1.5) How fast it moves
                foam: vec4<f32>,     // @color @default(#ff0000)
                tint: vec3f,         // @color
                on: u32,             // @toggle @default(true)
                count: i32,
                shift: vec2<f32>     // @default(0.5)
            };
            @group(2) @binding(0) var<uniform> params: Params;
            @group(2) @binding(3)
            var noise: texture_2d<f32>; // Gray clouds
            @group(2) @binding(4) var noise_sampler: sampler;
            // @group(2) @binding(9) var unused: sampler;
            @fragment fn fs_main(i: FsIn) -> @location(0) vec4<f32> { var local: f32 = 1.0; return vec4<f32>(local); }
            """.Replace("\n", "\r\n"));

        Assert.Equal(["wave_speed", "foam", "tint", "on", "count", "shift", "noise"], shader.Parameters.Select(p => p.Name));
        var speed = shader.Find("wave_speed")!;
        Assert.Equal("Wave Speed", speed.Label);
        Assert.Equal("How fast it moves", speed.Tooltip);
        Assert.Equal((0f, 5f), (speed.Range!.Min, speed.Range.Max));
        Assert.Equal([1.5f], speed.Default);
        Assert.Equal(ShaderParameterKind.Color, shader.Find("foam")!.Kind);
        Assert.Equal([1f, 0f, 0f, 1f], shader.Find("foam")!.Default);
        Assert.Equal([1f, 1f, 1f], shader.Find("tint")!.Default); // colors start white
        Assert.Equal(ShaderParameterKind.Toggle, shader.Find("on")!.Kind);
        Assert.Equal([1f], shader.Find("on")!.Default);
        Assert.Equal([0.5f, 0.5f], shader.Find("shift")!.Default); // one number for all
        Assert.Equal("Gray clouds", shader.Find("noise")!.Tooltip);
        Assert.Equal([new(0, BindingKind.Uniform), new(3, BindingKind.Texture), new(4, BindingKind.Sampler)], shader.Bindings);
        Assert.Equal(3u, shader.SamplerTextures[4]);
    }

    [Fact]
    public void Fields_are_laid_out_as_wgsl_aligns_them()
    {
        // vec3 is aligned to 16 but takes 12 bytes, so a following f32 fills the gap; vec2 is aligned to 8.
        var shader = ParseStruct("a: f32,\nb: vec3<f32>,\nc: f32,\nd: f32,\ne: vec2<f32>,\nf: f32,\ng: vec4<f32>,\nh: f32,");
        Assert.Equal([0u, 16u, 28u, 32u, 40u, 48u, 64u, 80u], shader.Parameters.Select(p => p.Offset));
        Assert.Equal(96, shader.UniformSize);
        Assert.Equal(4, ParseStruct("a: f32").UniformSize);
        Assert.Equal(16, ParseStruct("a: f32, b: vec2<f32>").UniformSize);
    }

    [Fact]
    public void Packing_uses_the_materials_values_and_falls_back_to_defaults()
    {
        var shader = ParseStruct("a: f32, // @default(7)\nn: i32,\nu: u32,\nv: vec4<f32>,");
        var material = new Material();
        material.Set("n", -3f);
        material.Set("u", -3f); // can't be negative
        material.Set("v", new Vector2(1, 2)); // doesn't fit: the default stays
        var bytes = shader.Pack(material);
        Assert.Equal(32, bytes.Length);
        Assert.Equal(7f, BitConverter.ToSingle(bytes, 0));
        Assert.Equal(-3, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(0u, BitConverter.ToUInt32(bytes, 8));
        Assert.Equal(0f, BitConverter.ToSingle(bytes, 16));
        material.Set("v", new Vector4(1, 2, 3, 4));
        Assert.Equal(4f, BitConverter.ToSingle(shader.Pack(material), 28));
    }

    [Theory]
    [InlineData("@group(0) @binding(0) var<uniform> p: P;", "Line 1", "@group(0)")]
    [InlineData("\n@group(2) @binding(0) var<uniform> p: Missing;", "Line 2", "Missing")]
    [InlineData("@group(2) @binding(0) var s: sampler;", "Line 1", "before it")]
    [InlineData("@group(2) @binding(0) var t: texture_3d<f32>;", "Line 1", "texture_3d")]
    [InlineData("@group(2) @binding(0) var<storage, read> t: array<f32>;", "Line 1", "storage")]
    [InlineData("@group(2) @binding(0) var a: texture_2d<f32>; @group(2) @binding(0) var b: texture_2d<f32>;", "Line 1", "twice")]
    [InlineData("struct P {\n a: f32,\n m: mat4x4<f32>,\n};\n@group(2) @binding(0) var<uniform> p: P;", "Line 3", "mat4x4")]
    [InlineData("struct P {\n a: array<vec4<f32>, 4>,\n};\n@group(2) @binding(0) var<uniform> p: P;", "Line 2", "array")]
    [InlineData("struct P {\n a: f32, // @color\n};\n@group(2) @binding(0) var<uniform> p: P;", "Line 2", "@color")]
    [InlineData("struct P {\n a: f32, // @range(5, 1)\n};\n@group(2) @binding(0) var<uniform> p: P;", "Line 2", "@range")]
    [InlineData("struct P {\n a: vec3<f32>, // @default(1, 2)\n};\n@group(2) @binding(0) var<uniform> p: P;", "Line 2", "3 numbers")]
    public void Declarations_a_material_cant_fill_in_are_reported_with_their_line(string wgsl, string line, string about)
    {
        var error = Assert.Throws<FormatException>(() => MaterialShader.Parse(wgsl));
        Assert.StartsWith(line + ":", error.Message);
        Assert.Contains(about, error.Message);
    }

    [Fact]
    public void A_shader_gets_the_main_functions_it_leaves_out()
    {
        static int Count(string code, string name) => Regex.Count(code, $@"\bfn {name}\b");
        foreach (var (code, own) in new[] { ("", ""), ("@vertex fn vs_main() {}", "vs_main"), ("// fn vs_main\n@fragment fn fs_main() {}", "fs_main") })
        {
            var full = SpriteShader.Complete(code, "");
            Assert.StartsWith(code, full); // first, so that errors name the lines of the file
            Assert.Equal(own == "vs_main" ? 0 : 1, Regex.Count(full, "return project"));
            Assert.Equal(1, Count(full, "fs_main"));
        }
    }

    [Fact]
    public void Compiler_reports_become_one_line()
    {
        const string report = "Validation Error\n\nCaused by:\n    In wgpuDeviceCreateShaderModule\n      note: label = `s.wgsl (meshes)`\n\n" +
                              "Shader 's.wgsl (meshes)' parsing error: no definition in scope for identifier: 'nonsense'\n  - wgsl:2:10\n  |\n";
        Assert.Equal("Line 2: no definition in scope for identifier: 'nonsense'", Ephir.Scenes.Rendering.MaterialCache.Shorten(report));
        Assert.Equal("Something else", Ephir.Scenes.Rendering.MaterialCache.Shorten("Something else\n"));
    }

    // ---------------------------------------------------------------- files

    [Fact]
    public void A_material_survives_its_file()
    {
        var m = new Material
        {
            Shader = "Shaders/a.wgsl", Blend = MaterialBlend.Cutout, AlphaCutoff = 0.25f, DoubleSided = true, Shading = MaterialShading.Unlit,
            Color = new Color(0.1f, 0.2f, 0.3f, 0.4f), Texture = "a.png", Tiling = new Vector2(2, 3), Offset = new Vector2(0.5f, 0), Emissive = new Color(1, 0, 0),
        };
        m.Set("speed", 2.5f);
        m.Set("foam", new Color(1, 0.5f, 0.25f));
        m.SetTexture("noise", "n.png");
        var read = Material.Parse(m.ToJson());
        Assert.Equal(m.ToJson(), read.ToJson());
        Assert.Equal((m.Blend, m.AlphaCutoff, m.Color, m.Tiling, m.Emissive), (read.Blend, read.AlphaCutoff, read.Color, read.Tiling, read.Emissive));
        Assert.True(read is { DoubleSided: true, Shading: MaterialShading.Unlit, Shader: "Shaders/a.wgsl", Texture: "a.png" });
        Assert.Equal([2.5f], read.Numbers["speed"]);
        Assert.Equal("n.png", read.Textures["noise"]);
        Assert.Equal("{\n  \"ephirMaterial\": 1\n}", new Material().ToJson().Replace("\r\n", "\n")); // only what differs
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ \"ephirMaterial\": 2 }")]
    [InlineData("{ \"ephirMaterial\": 1, \"blend\": \"Glass\" }")]
    [InlineData("{ \"ephirMaterial\": 1, \"color\": 3 }")]
    [InlineData("{ \"ephirMaterial\": 1, \"parameters\": { \"a\": [1, 2, 3, 4, 5] } }")]
    [InlineData("{ \"ephirMaterial\": 1, \"parameters\": { \"a\": [\"x\"] } }")]
    public void Broken_files_give_a_format_error(string json) => Assert.Throws<FormatException>(() => Material.Parse(json));

    [Fact]
    public void A_changed_file_updates_the_shared_material_and_a_broken_one_keeps_it()
    {
        Write("a.mat", "{ \"ephirMaterial\": 1, \"alphaCutoff\": 0.1 }");
        var m = Materials.Get("a.mat")!;
        Assert.Same(m, Materials.Get("a.mat"));
        Write("a.mat", "{ \"ephirMaterial\": 1, \"alphaCutoff\": 0.9 }", 10);
        Materials.Refresh();
        Assert.Same(m, Materials.Get("a.mat"));
        Assert.Equal(0.9f, m.AlphaCutoff);
        Write("a.mat", "{ oops", 20);
        Materials.Refresh();
        Assert.Equal(0.9f, Materials.Get("a.mat")!.AlphaCutoff);

        m.AlphaCutoff = 0.3f; // a script, while the game runs
        Write("a.mat", "{ \"ephirMaterial\": 1 }", 30);
        Materials.Reload();
        Assert.Equal(0.5f, m.AlphaCutoff);
    }

    [Fact]
    public void Shaders_reload_and_report_what_is_wrong()
    {
        Write("s.wgsl", "@group(2) @binding(0) var t: texture_2d<f32>;");
        var first = Materials.Shader("s.wgsl")!;
        Assert.Single(first.Info!.Parameters);
        Materials.Refresh();
        Assert.Same(first, Materials.Shader("s.wgsl"));
        Write("s.wgsl", "@group(1) @binding(0) var t: texture_2d<f32>;", 10);
        Materials.Refresh();
        Assert.Null(Materials.Shader("s.wgsl")!.Info);
        Assert.Contains("@group(1)", Materials.Shader("s.wgsl")!.Error);
        Assert.Null(Materials.Shader("none.wgsl"));
    }

    [Fact]
    public void References_follow_renamed_assets()
    {
        Write("s.wgsl", "");
        Write("n.png", "x");
        AssetDatabase.Refresh();
        var m = new Material { Shader = "s.wgsl" };
        m.SetTexture("noise", "n.png");
        Materials.Save(m, "a.mat");
        Assert.Contains("s.wgsl#", m.ToJson()); // with the id
        Assert.Same(m, Materials.Get("a.mat"));

        AssetDatabase.Move("s.wgsl", "Shaders/t.wgsl");
        AssetDatabase.Move("n.png", "Images/n.png");
        Materials.Rename("s.wgsl", "Shaders/t.wgsl"); // what the editor does for loaded ones
        Assert.Equal("Shaders/t.wgsl", m.Shader);
        Materials.Forget(); // and from the file, by id
        var read = Materials.Get("a.mat")!;
        Assert.Equal(("Shaders/t.wgsl", "Images/n.png"), (read.Shader, read.Textures["noise"]));

        Materials.Rename("a.mat", "b.mat");
        Assert.Same(read, Materials.Get("b.mat"));
    }

    // ---------------------------------------------------------------- renderers and the editor

    [Fact]
    public void Renderers_save_their_material_and_can_have_a_copy_of_their_own()
    {
        Materials.Save(new Material { AlphaCutoff = 0.2f }, "a.mat");
        var scene = new Scene("s");
        scene.CreateEntity("mesh").AddComponent<MeshRenderer>().Material = "a.mat";
        scene.CreateEntity("sprite").AddComponent<SpriteRenderer>().Material = "a.mat";
        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var mesh = loaded.Find("mesh")!.GetComponent<MeshRenderer>()!;
        Assert.Equal("a.mat", mesh.Material);
        Assert.Equal("a.mat", loaded.Find("sprite")!.GetComponent<SpriteRenderer>()!.Material);

        var own = mesh.OwnMaterial();
        Assert.Same(own, mesh.OwnMaterial());
        Assert.Equal(0.2f, own.AlphaCutoff);
        own.Set("amount", 1f);
        Assert.Empty(Materials.Get("a.mat")!.Numbers);

        Assert.Null(Materials.Pick(null, ""));
        Assert.Same(own, Materials.Pick(own, "a.mat"));
        Assert.Same(Material.Missing, Materials.Pick(null, "gone.mat"));
    }

    [Fact]
    public void Part_materials_are_kept_by_slot_saved_and_follow_renames()
    {
        Materials.Save(new Material(), "blade.mat");
        var scene = new Scene("s");
        var r = scene.CreateEntity("sword").AddComponent<MeshRenderer>();
        r.SetPartMaterial(2, "blade.mat");
        Assert.Equal(["", "", "blade.mat"], r.PartMaterials);
        Assert.Equal("", r.PartMaterial(0));
        Assert.Equal("", r.PartMaterial(7));

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var copy = loaded.Find("sword")!.GetComponent<MeshRenderer>()!;
        Assert.Equal("blade.mat", copy.PartMaterial(2));

        Assert.Equal(1, AssetReferences.Rename(loaded, "blade.mat", "Materials/blade.mat"));
        Assert.Equal("Materials/blade.mat", copy.PartMaterial(2));

        copy.SetPartMaterial(2, "");
        Assert.Empty(copy.PartMaterials); // trailing empty slots go
    }

    [Fact]
    public void Presets_make_materials_without_textures_so_models_keep_theirs()
    {
        Assert.NotEmpty(MaterialPresets.All);
        Assert.Equal(MaterialPresets.All.Count, MaterialPresets.All.Select(p => p.Name).Distinct().Count());
        foreach (var preset in MaterialPresets.All)
        {
            var m = preset.Create();
            Assert.Equal("", m.Texture);
            Assert.NotSame(m, preset.Create());
        }
        Assert.Equal(1f, MaterialPresets.Create("metal")!.Metallic);
        Assert.True(MaterialPresets.Create("Matte")!.Roughness > 0.85f);
        Assert.Equal(MaterialShading.Toon, MaterialPresets.Create("Toon")!.Shading);
        Assert.Null(MaterialPresets.Create("Nope"));
    }

    [Fact]
    public void A_ray_finds_the_part_of_a_mesh_by_its_triangles()
    {
        var scene = new Scene("s");
        var e = scene.CreateEntity("box");
        var r = e.AddComponent<MeshRenderer>(); // the built-in cube, 1 m
        e.Transform.Position = new Vector3(0, 0, -3);
        var hit = r.RaycastPart(new Ray(new Vector3(0.2f, 0.1f, 2), -Vector3.UnitZ));
        Assert.NotNull(hit);
        Assert.Equal(-1, hit.Value.Slot); // no materials of its own
        Assert.Equal(4.5f, hit.Value.Distance, 3);
        Assert.Null(r.RaycastPart(new Ray(new Vector3(2, 0, 2), -Vector3.UnitZ)));
        Assert.Empty(r.Parts);
    }

    [Fact]
    public void Every_change_is_noticed_and_setting_the_same_value_is_not_one()
    {
        var m = new Material();
        int Changes(Action change) { int before = m.Version; change(); return m.Version - before; }
        Assert.Equal(1, Changes(() => m.Color = Color.Black));
        Assert.Equal(0, Changes(() => m.Color = Color.Black));
        Assert.Equal(1, Changes(() => m.Set("a", 1f)));
        Assert.Equal(0, Changes(() => m.Set("a", 1f)));
        Assert.Equal(1, Changes(() => m.Reset("a")));
        Assert.Equal(0, Changes(() => m.Reset("a")));
        Assert.Equal(0, Changes(() => m.SetTexture("t", "")));
    }

    [Fact]
    public void Edits_are_saved_as_one_step_that_can_be_undone()
    {
        Materials.Save(new Material(), "a.mat");
        string OnDisk() => File.ReadAllText(Path.Combine(_root, "a.mat"));
        var doc = new MaterialDocument("a.mat", Materials.Get("a.mat")!);
        var original = OnDisk();
        for (int i = 1; i <= 5; i++) doc.Edit(m => m.Set("speed", i)); // a slider being dragged
        Assert.Equal(original, OnDisk());
        doc.Commit();
        Assert.Contains("\"speed\": 5", OnDisk());
        doc.Undo();
        Assert.Equal(original, OnDisk());
        Assert.Empty(doc.Material.Numbers);
        Assert.Same(doc.Material, Materials.Get("a.mat")); // the scene keeps showing the one being edited
        Assert.False(doc.CanUndo);
        doc.Redo();
        Assert.Equal([5f], doc.Material.Numbers["speed"]);
        doc.Edit(m => m.Shading = MaterialShading.Unlit);
        doc.Commit();
        Assert.False(doc.CanRedo);
    }
}
