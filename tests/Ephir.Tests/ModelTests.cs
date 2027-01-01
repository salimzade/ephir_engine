using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>glTF/GLB reading, built-in shapes, and placing models in scenes. Models share a cache and the asset folder.</summary>
[Collection("ComponentTypes")]
public sealed class ModelTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-models-").FullName;
    readonly string _previousRoot = Assets.Root;

    public ModelTests()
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

    /// <summary>
    /// A glTF with one triangle mesh (positions only, unsigned-short indices), a "Base" node holding a "Child" node
    /// given by a matrix, and a red material.
    /// </summary>
    static (JsonObject Json, byte[] Bin) Triangle()
    {
        var bin = new List<byte>();
        foreach (var f in (float[])[0, 0, 0, 1, 0, 0, 0, 1, 0]) bin.AddRange(BitConverter.GetBytes(f));
        foreach (var i in (ushort[])[0, 1, 2]) bin.AddRange(BitConverter.GetBytes(i));
        while (bin.Count % 4 != 0) bin.Add(0);
        var json = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(
                new JsonObject { ["name"] = "Base", ["translation"] = new JsonArray(1, 2, 3), ["children"] = new JsonArray(1) },
                new JsonObject
                {
                    ["name"] = "Child",
                    ["mesh"] = 0,
                    // Column-major: scale 2, then move by (5, 0, 0).
                    ["matrix"] = new JsonArray(2, 0, 0, 0, 0, 2, 0, 0, 0, 0, 2, 0, 5, 0, 0, 1),
                }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = "Tri",
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = 0 },
                    ["indices"] = 1,
                    ["material"] = 0,
                }),
            }),
            ["materials"] = new JsonArray(new JsonObject
            {
                ["name"] = "Red",
                ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(1, 0, 0, 1) },
                ["doubleSided"] = true,
            }),
            ["accessors"] = new JsonArray(
                new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC3" },
                new JsonObject { ["bufferView"] = 1, ["componentType"] = 5123, ["count"] = 3, ["type"] = "SCALAR" }),
            ["bufferViews"] = new JsonArray(
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = 36 },
                new JsonObject { ["buffer"] = 0, ["byteOffset"] = 36, ["byteLength"] = 6 }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Count }),
        };
        return (json, bin.ToArray());
    }

    static byte[] Gltf()
    {
        var (json, bin) = Triangle();
        json["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bin);
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    static byte[] Glb()
    {
        var (json, bin) = Triangle();
        var text = Encoding.UTF8.GetBytes(json.ToJsonString());
        int jsonLength = (text.Length + 3) & ~3;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x46546C67u);
        w.Write(2u);
        w.Write((uint)(12 + 8 + jsonLength + 8 + bin.Length));
        w.Write((uint)jsonLength);
        w.Write(0x4E4F534Au);
        w.Write(text);
        for (int i = text.Length; i < jsonLength; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length);
        w.Write(0x004E4942u);
        w.Write(bin);
        return ms.ToArray();
    }

    static void AssertTriangle(ModelData model)
    {
        Assert.Equal([0], model.Roots);
        Assert.Equal("Base", model.Nodes[0].Name);
        Assert.Equal(new Vector3(1, 2, 3), model.Nodes[0].Translation);
        Assert.Equal([1], model.Nodes[0].Children);
        var child = model.Nodes[1];
        Assert.Equal(0, child.Mesh);
        Assert.Equal(new Vector3(5, 0, 0), child.Translation);
        Assert.Equal(2f, child.Scale.X, 4);

        var part = Assert.Single(Assert.Single(model.Meshes).Parts);
        Assert.Equal([0u, 1u, 2u], part.Indices);
        Assert.Equal(new Vector3(1, 0, 0), part.Vertices[1].Position);
        Assert.Equal(new Vector3(0, 1, 0), part.Max with { Z = 0 } with { X = 0 });
        // No normals in the file: made from the triangle, which faces +Z.
        Assert.Equal(Vector3.UnitZ, part.Vertices[0].Normal);
        Assert.Equal(Vector4.One, part.Vertices[0].Color);

        var red = Assert.Single(model.Materials);
        Assert.Equal(new Vector4(1, 0, 0, 1), red.BaseColor);
        Assert.True(red.DoubleSided);
        Assert.Equal(MaterialAlphaMode.Opaque, red.AlphaMode);
    }

    [Fact]
    public void Reads_gltf_with_embedded_buffer() => AssertTriangle(GltfLoader.Load(Gltf()));

    [Fact]
    public void Reads_glb() => AssertTriangle(GltfLoader.Load(Glb()));

    [Fact]
    public void Reads_separate_buffer_file()
    {
        var (json, bin) = Triangle();
        json["buffers"]![0]!["uri"] = "tri%20data.bin";
        var model = GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString()),
            uri => uri == "tri data.bin" ? bin : throw new FileNotFoundException(uri));
        AssertTriangle(model);
    }

    [Fact]
    public void Refuses_compressed_meshes_with_a_hint()
    {
        var (json, _) = Triangle();
        json["extensionsRequired"] = new JsonArray("KHR_draco_mesh_compression");
        var e = Assert.Throws<NotSupportedException>(() => GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString())));
        Assert.Contains("without compression", e.Message);
    }

    static ModelMaterial TexturedMaterial(JsonObject textureInfo)
    {
        var (json, bin) = Triangle();
        json["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bin);
        json["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"] = textureInfo;
        return GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString())).Materials[0];
    }

    [Fact]
    public void Texture_transforms_follow_the_extensions_examples()
    {
        static Vector2 Map(ModelMaterial m, float u, float v) => Vector2.Transform(new Vector2(u, v), m.UvTransform);
        static JsonObject Info(JsonObject transform) => new() { ["index"] = 0, ["extensions"] = new JsonObject { ["KHR_texture_transform"] = transform } };
        static void Near(Vector2 expected, Vector2 actual) => Assert.True(Vector2.Distance(expected, actual) < 1e-5f, $"{expected} / {actual}");

        Assert.Equal(Matrix3x2.Identity, TexturedMaterial(new JsonObject { ["index"] = 0 }).UvTransform);

        // "Utilizes only the lower left quadrant of the source image, rotated clockwise 90 degrees." V points down.
        var quadrant = TexturedMaterial(Info(new JsonObject { ["offset"] = new JsonArray(0, 1), ["rotation"] = 1.57079632679, ["scale"] = new JsonArray(0.5, 0.5) }));
        Near(new Vector2(0, 1), Map(quadrant, 0, 0));
        Near(new Vector2(0, 0.5f), Map(quadrant, 1, 0));
        Near(new Vector2(0.5f, 1), Map(quadrant, 0, 1));
        Near(new Vector2(0.5f, 0.5f), Map(quadrant, 1, 1));

        // "Inverts the T axis."
        var flipped = TexturedMaterial(Info(new JsonObject { ["offset"] = new JsonArray(0, 1), ["scale"] = new JsonArray(1, -1) }));
        Near(new Vector2(0.25f, 0.75f), Map(flipped, 0.25f, 0.25f));
    }

    [Theory]
    [InlineData(1, null, 0.75f)]
    [InlineData(0, 1, 0.75f)] // the extension's set wins
    [InlineData(1, 0, 0.25f)]
    [InlineData(5, null, 0.25f)] // not in the file: the first one
    public void Texture_coordinates_come_from_the_set_the_material_names(int set, int? extensionSet, float expected)
    {
        var (json, bin) = Triangle();
        var all = bin.ToList();
        foreach (var value in (float[])[0.25f, 0.75f])
            for (int i = 0; i < 6; i++) all.AddRange(BitConverter.GetBytes(value));
        for (int i = 0; i < 2; i++)
        {
            ((JsonArray)json["bufferViews"]!).Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Length + i * 24, ["byteLength"] = 24 });
            ((JsonArray)json["accessors"]!).Add(new JsonObject { ["bufferView"] = 2 + i, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC2" });
            json["meshes"]![0]!["primitives"]![0]!["attributes"]![$"TEXCOORD_{i}"] = 2 + i;
        }
        json["buffers"]![0]!["byteLength"] = all.Count;
        json["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(all.ToArray());
        var info = new JsonObject { ["index"] = 0, ["texCoord"] = set };
        if (extensionSet is { } e) info["extensions"] = new JsonObject { ["KHR_texture_transform"] = new JsonObject { ["texCoord"] = e } };
        json["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"] = info;

        var part = GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString())).Meshes[0].Parts[0];
        Assert.All(part.Vertices, v => Assert.Equal(new Vector2(expected), v.Uv));
    }

    [Fact]
    public void Triangle_strips_become_lists_facing_the_same_way()
    {
        var (json, bin) = Triangle();
        // Four vertices as a strip: two triangles, both facing +Z.
        var b = new List<byte>();
        foreach (var f in (float[])[0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0]) b.AddRange(BitConverter.GetBytes(f));
        json["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(b.ToArray());
        json["buffers"]![0]!["byteLength"] = b.Count;
        json["bufferViews"] = new JsonArray(new JsonObject { ["buffer"] = 0, ["byteLength"] = 48 });
        json["accessors"] = new JsonArray(new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC3" });
        var prim = (JsonObject)json["meshes"]![0]!["primitives"]![0]!;
        prim.Remove("indices");
        prim["mode"] = 5;
        var part = GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString())).Meshes[0].Parts[0];
        Assert.Equal(6, part.Indices.Length);
        for (int t = 0; t < 6; t += 3)
        {
            var (a, c, d) = (part.Vertices[part.Indices[t]].Position, part.Vertices[part.Indices[t + 1]].Position, part.Vertices[part.Indices[t + 2]].Position);
            Assert.True(Vector3.Cross(c - a, d - a).Z > 0);
        }
    }

    [Fact]
    public void Mesh_keys_are_names_unless_they_repeat()
    {
        var model = new ModelData
        {
            Meshes = [new MeshData { Name = "Rock" }, new MeshData { Name = "Tree" }, new MeshData { Name = "Tree" }],
        };
        Assert.Equal("Rock", model.MeshKey(0));
        Assert.Equal("#1", model.MeshKey(1));
        Assert.Equal("#2", model.MeshKey(2));
        Assert.Equal(2, model.FindMesh("#2"));
        Assert.Equal(0, model.FindMesh("Rock"));
        Assert.Equal(-1, model.FindMesh("#9"));
        Assert.Equal(-1, model.FindMesh("Bush"));
    }

    [Theory]
    [InlineData("Cube")]
    [InlineData("Sphere")]
    [InlineData("Cylinder")]
    [InlineData("Plane")]
    public void Built_in_shapes_face_outward(string name)
    {
        var part = Assert.Single(PrimitiveMeshes.Get(name)!.Parts);
        Assert.Equal(0, part.Indices.Length % 3);
        for (int t = 0; t < part.Indices.Length; t += 3)
        {
            var (a, b, c) = (part.Vertices[part.Indices[t]], part.Vertices[part.Indices[t + 1]], part.Vertices[part.Indices[t + 2]]);
            var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (face.LengthSquared() < 1e-12f) continue; // the sphere's poles
            Assert.True(Vector3.Dot(face, a.Normal + b.Normal + c.Normal) > 0, $"{name}: triangle {t / 3} faces inward");
        }
        Assert.True(part.Max.X <= 0.5001f && part.Min.X >= -0.5001f);
    }

    [Fact]
    public void Placing_a_model_makes_its_node_tree()
    {
        File.WriteAllBytes(Path.Combine(_root, "Tri.gltf"), Gltf());
        var scene = new Scene("Level");
        var root = Models.Instantiate(scene, "Tri.gltf", position: new Vector3(10, 0, 0));
        Assert.Equal("Tri", root.Name);
        Assert.Equal(new Vector3(10, 0, 0), root.Transform.Position);
        var baseNode = Assert.Single(root.Children);
        Assert.Equal("Base", baseNode.Name);
        Assert.Null(baseNode.GetComponent<MeshRenderer>());
        var child = Assert.Single(baseNode.Children);
        var renderer = child.GetComponent<MeshRenderer>()!;
        Assert.Equal("Tri", renderer.Mesh);
        Assert.StartsWith("Tri.gltf", renderer.Model);
        Assert.Equal(new Vector3(16, 2, 3), child.Transform.Position);
        Assert.Equal(["Tri"], renderer.Choices(nameof(MeshRenderer.Mesh)));

        // The triangle spans (0,0,0)–(1,1,0), scaled by 2 and moved to (16, 2, 3).
        var box = renderer.GetBounds()!.Value;
        Assert.Equal(new Vector3(16, 2, 3), box.Min);
        Assert.Equal(new Vector3(18, 4, 3), box.Max);
    }

    [Fact]
    public void Changed_files_are_read_again()
    {
        var path = Path.Combine(_root, "Tri.glb");
        File.WriteAllBytes(path, Glb());
        var first = Models.Get("Tri.glb");
        Assert.NotNull(first);
        Assert.Same(first, Models.Get("Tri.glb"));
        Assert.False(Models.Refresh());

        File.WriteAllBytes(path, Gltf()); // the same model, written differently
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.True(Models.Refresh());
        var second = Models.Get("Tri.glb");
        Assert.NotSame(first, second);
        Assert.False(Models.IsCurrent(first!));
        Assert.True(Models.IsCurrent(second!));
    }

    [Fact]
    public void Missing_or_broken_models_are_null()
    {
        File.WriteAllText(Path.Combine(_root, "Broken.glb"), "not a model");
        Assert.Null(Models.Get("Missing.glb"));
        Assert.Null(Models.Get("Broken.glb"));
        var renderer = new Scene("S").CreateEntity("E").AddComponent<MeshRenderer>();
        renderer.Model = "Missing.glb";
        Assert.Equal(new Vector3(-0.5f), renderer.GetBounds()!.Value.Min); // the magenta stand-in cube
    }

    [Fact]
    public void Reads_the_sandbox_village_exported_from_Blender()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../../samples/Ephir.Sandbox/Assets/Models/Village.glb");
        var model = GltfLoader.Load(File.ReadAllBytes(file));
        Assert.Equal(["Ground", "House", "Trunk"], model.Roots.Select(r => model.Nodes[r].Name));
        var house = model.Nodes.Single(n => n.Name == "House");
        Assert.Equal(["Roof", "Window"], house.Children.Select(c => model.Nodes[c].Name));
        Assert.Equal(1f, house.Translation.Y, 3); // Blender's Z up became Y up
        Assert.Equal(MaterialAlphaMode.Blend, model.Materials.Single(m => m.Name == "Glass").AlphaMode);
        var grass = model.Materials.Single(m => m.Name == "Grass");
        Assert.NotNull(model.Textures[grass.BaseColorTexture].Encoded);
        Assert.All(model.Meshes, m => Assert.All(m.Parts, p => Assert.All(p.Vertices, v => Assert.Equal(1f, v.Normal.Length(), 2))));
    }
}
