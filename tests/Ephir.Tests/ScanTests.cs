using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ephir.Graphics;
using Ephir.Scenes;

namespace Ephir.Tests;

/// <summary>What big scans need: fast and cached texture import, compressed meshes, many vertices. Uses the asset folder.</summary>
[Collection("ComponentTypes")]
public sealed class ScanTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("ephir-scans-").FullName;
    readonly string _root;
    readonly string _previousRoot = Assets.Root;

    public ScanTests()
    {
        // The cache goes next to the Assets folder, so that needs a folder of its own.
        _root = Path.Combine(_folder, "Assets");
        Directory.CreateDirectory(_root);
        Assets.Root = _root;
        AssetDatabase.Reset();
        Models.Forget();
    }

    public void Dispose()
    {
        Models.Forget();
        Assets.Root = _previousRoot;
        AssetDatabase.Reset();
        Directory.Delete(_folder, recursive: true);
    }

    // ---------------------------------------------------------------- textures

    /// <summary>What half a size should be, worked out slowly from the definition.</summary>
    static byte[] HalfByDefinition(byte[] rgba, int width, int height)
    {
        static float Linear(byte b) => b / 255f <= 0.04045f ? b / 255f / 12.92f : MathF.Pow((b / 255f + 0.055f) / 1.055f, 2.4f);
        static byte Srgb(float l)
        {
            l = Math.Clamp(l, 0f, 1f);
            return (byte)Math.Clamp((int)MathF.Round((l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f) * 255f), 0, 255);
        }
        var result = new byte[width * height];
        for (int y = 0; y < height / 2; y++)
        for (int x = 0; x < width / 2; x++)
        {
            var sum = new float[4];
            foreach (var (dx, dy) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
            {
                int i = ((y * 2 + dy) * width + x * 2 + dx) * 4;
                float alpha = rgba[i + 3] / 255f;
                for (int c = 0; c < 3; c++) sum[c] += Linear(rgba[i + c]) * alpha;
                sum[3] += alpha;
            }
            int o = (y * width / 2 + x) * 4;
            if (sum[3] > 0)
                for (int c = 0; c < 3; c++) result[o + c] = Srgb(sum[c] / sum[3]);
            result[o + 3] = (byte)(int)MathF.Round(sum[3] / 4 * 255f);
        }
        return result;
    }

    static byte[] Noise(int width, int height, bool opaque)
    {
        var rgba = new byte[width * height * 4];
        new Random(5).NextBytes(rgba);
        if (opaque)
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        return rgba;
    }

    [Theory]
    [InlineData(16, 8, false)] // done on one thread
    [InlineData(512, 256, false)] // and on all
    [InlineData(512, 256, true)]
    public void Halving_an_image_gives_exactly_the_average_in_linear_light(int width, int height, bool opaque)
    {
        var rgba = Noise(width, height, opaque);
        Assert.Equal(HalfByDefinition(rgba, width, height), TextureImporter.Resample(rgba, width, height, width / 2, height / 2));
    }

    [Fact]
    public void Mipmaps_of_a_compressed_image_are_compressed_from_the_uncompressed_ones()
    {
        var rgba = Noise(256, 256, opaque: true);
        var plain = TextureImporter.Import(256, 256, rgba, new TextureImportSettings { Mipmaps = true });
        var compressed = TextureImporter.Import(256, 256, rgba, new TextureImportSettings { Mipmaps = true, Compress = true });
        Assert.Equal(9, compressed.Levels.Length);
        for (int i = 0; i < 9; i++)
            Assert.Equal(BlockCompression.Encode(plain.Levels[i], plain.LevelWidth(i), plain.LevelHeight(i), alpha: false), compressed.Levels[i]);
    }

    byte[] Image(int width, int height)
    {
        var path = Path.Combine(_folder, "image.png");
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i % 4 == 3 ? 255 : i / 4 % 251);
        Png.Write(path, width, height, rgba);
        return File.ReadAllBytes(path);
    }

    /// <summary>A triangle with a material for each image, which uses it as its color, and as its normal map too.</summary>
    static byte[] Textured(params byte[][] images)
    {
        var bin = new List<byte>();
        var views = new JsonArray();
        void View(byte[] bytes)
        {
            while (bin.Count % 4 != 0) bin.Add(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Count, ["byteLength"] = bytes.Length });
            bin.AddRange(bytes);
        }
        View(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes).ToArray());
        foreach (var image in images) View(image);
        JsonArray Each(Func<int, JsonNode> make) => new(Enumerable.Range(0, images.Length).Select(make).ToArray());
        return Glb(new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject { ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = 0 }, ["material"] = 0 }) }),
            ["accessors"] = new JsonArray(new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC3" }),
            ["materials"] = Each(i => new JsonObject
            {
                ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = i } },
                ["normalTexture"] = new JsonObject { ["index"] = i },
            }),
            ["textures"] = Each(i => new JsonObject { ["source"] = i }),
            ["images"] = Each(i => new JsonObject { ["bufferView"] = i + 1, ["mimeType"] = "image/png" }),
            ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Count }),
        }, bin.ToArray());
    }

    static byte[] Glb(JsonObject json, byte[] bin)
    {
        var text = Encoding.UTF8.GetBytes(json.ToJsonString());
        int jsonLength = (text.Length + 3) & ~3, binLength = (bin.Length + 3) & ~3;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x46546C67u);
        w.Write(2u);
        w.Write(28 + jsonLength + binLength);
        w.Write(jsonLength);
        w.Write(0x4E4F534Au);
        w.Write(text);
        for (int i = text.Length; i < jsonLength; i++) w.Write((byte)' ');
        w.Write(binLength);
        w.Write(0x004E4942u);
        w.Write(bin);
        w.Write(new byte[binLength - bin.Length]);
        return ms.ToArray();
    }

    void Add(string name, byte[] model, string? import = null)
    {
        File.WriteAllBytes(Path.Combine(_root, name), model);
        AssetDatabase.Refresh();
        if (import is null) return;
        var meta = AssetDatabase.ReadMeta(name);
        meta["model"] = JsonNode.Parse(import);
        AssetDatabase.WriteMeta(name, meta);
    }

    static Dictionary<ModelTextures.Use, ImportedTexture> Import(string name, bool canCompress = true, int maxSize = 8192)
    {
        var model = Models.Get(name)!;
        return ModelTextures.Import(model, ModelTextures.Used(model), name, canCompress, maxSize).ToDictionary(t => t.Use, t => t.Image);
    }

    [Fact]
    public void Big_color_textures_of_a_model_are_compressed_and_kept()
    {
        Add("scan.glb", Textured(Image(2048, 1024), Image(64, 64)));
        var images = Import("scan.glb");
        Assert.Equal(4, images.Count);
        Assert.Equal(TexturePixelFormat.Bc1, images[new(0, false)].Format);
        Assert.Equal(12, images[new(0, false)].Levels.Length);
        Assert.Equal(TexturePixelFormat.Rgba8, images[new(0, true)].Format); // normals don't survive compression
        Assert.Equal(TexturePixelFormat.Rgba8, images[new(1, false)].Format); // small textures stay as they were

        var id = AssetDatabase.IdOf("scan.glb")!.Value;
        var cache = Path.Combine(_folder, ".ephir", "cache");
        var file = Assert.Single(Directory.GetFiles(cache));
        Assert.Equal($"{id:N}-0.etex", Path.GetFileName(file));
        var written = File.GetLastWriteTimeUtc(file);
        Assert.Equal(images[new(0, false)].Levels[3], Import("scan.glb")[new(0, false)].Levels[3]);
        Assert.Equal(written, File.GetLastWriteTimeUtc(file)); // read, not made again

        // Another image in the same model: made again, whatever the file's date is.
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(_root, "scan.glb"));
        Add("scan.glb", Textured(Image(2048, 2048)));
        File.SetLastWriteTimeUtc(Path.Combine(_root, "scan.glb"), stamp);
        Models.Forget();
        Assert.Equal(2048, Import("scan.glb")[new(0, false)].Height);
    }

    [Fact]
    public void A_models_meta_file_can_turn_compression_off_and_limit_the_size()
    {
        Add("plain.glb", Textured(Image(2048, 1024)), """{ "compressTextures": false }""");
        Assert.Equal(TexturePixelFormat.Rgba8, Import("plain.glb")[new(0, false)].Format);
        Add("small.glb", Textured(Image(2048, 1024)), """{ "maxTextureSize": 512 }""");
        var small = Import("small.glb")[new(0, false)];
        Assert.Equal((512, 256, TexturePixelFormat.Rgba8), (small.Width, small.Height, small.Format));
    }

    [Fact]
    public void Textures_fit_what_the_GPU_can_take()
    {
        Add("scan.glb", Textured(Image(4096, 1024)));
        var images = Import("scan.glb", maxSize: 2048);
        Assert.Equal((2048, 512), (images[new(0, false)].Width, images[new(0, false)].Height));
        Assert.Equal((2048, 512), (images[new(0, true)].Width, images[new(0, true)].Height));
        Assert.Equal(TexturePixelFormat.Rgba8, Import("scan.glb", canCompress: false)[new(0, false)].Format);
    }

    [Fact]
    public void A_broken_image_is_left_out_and_the_others_are_read()
    {
        Add("scan.glb", Textured([1, 2, 3, 4], Image(32, 32)));
        Assert.Equal([new(1, false), new(1, true)], Import("scan.glb").Keys.OrderBy(k => k.Linear));
    }

    [Fact]
    public void A_built_game_has_the_big_textures_ready()
    {
        File.WriteAllText(Path.Combine(_folder, "Game.csproj"), "<Project><Import Project=\"Ephir.Game.targets\" /></Project>");
        Add("scan.glb", Textured(Image(2048, 1024), Image(64, 64)));
        File.WriteAllText(Path.Combine(_root, "broken.glb"), "not a model");
        AssetDatabase.Refresh();
        var made = Import("scan.glb")[new(0, false)];
        var id = AssetDatabase.IdOf("scan.glb")!.Value;

        var project = Ephir.Build.GameProject.Open(Path.Combine(_folder, "Game.csproj"));
        var files = project.PackedFiles().ToList();
        var imported = Ephir.Build.GameBuilder.ImportTextures(project, files, Path.Combine(_folder, "work"));
        Assert.Equal(TextureImporter.PackedPath(id, 0), Assert.Single(imported).Path);

        // A mark in the packed copy shows that it is what the game uses, without importing the image again.
        var bytes = File.ReadAllBytes(imported[0].Source);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(imported[0].Source, bytes);
        var pack = Path.Combine(_folder, AssetPack.FileName);
        AssetPack.Create(pack, [.. files, .. imported]);
        Models.Forget();
        Assets.Pack = AssetPack.Open(pack);
        try
        {
            var packed = Import("scan.glb");
            Assert.Equal((byte)(made.Levels[^1][^1] ^ 0xFF), packed[new(0, false)].Levels[^1][^1]);
            Assert.Equal(TexturePixelFormat.Rgba8, Import("scan.glb", canCompress: false)[new(0, false)].Format);
        }
        finally { Assets.Pack = null; }
    }

    // ---------------------------------------------------------------- meshes

    [Fact]
    public void Indices_past_the_exact_range_of_floats_are_read()
    {
        // 2^24 + 1 isn't a float: read through floats, the triangle would use the wrong vertex. The check that says so is what we look at.
        var bin = new List<byte>();
        foreach (var f in (float[])[0, 0, 0, 1, 0, 0, 0, 1, 0]) bin.AddRange(BitConverter.GetBytes(f));
        foreach (var i in (uint[])[0, 1, 2]) bin.AddRange(BitConverter.GetBytes(i));
        var part = Assert.Single(GltfLoader.Load(Glb(OneMesh(3, 5126, 5125, 36, 12), bin.ToArray())).Meshes[0].Parts);
        Assert.Equal([0u, 1u, 2u], part.Indices);

        bin.RemoveRange(44, 4);
        bin.AddRange(BitConverter.GetBytes(16777217u));
        var e = Assert.Throws<InvalidDataException>(() => GltfLoader.Load(Glb(OneMesh(3, 5126, 5125, 36, 12), bin.ToArray())));
        Assert.Contains("index past its vertices", e.Message);
    }

    static JsonObject OneMesh(int count, int positionType, int indexType, int positionBytes, int indexBytes) => new()
    {
        ["asset"] = new JsonObject { ["version"] = "2.0" },
        ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
        ["meshes"] = new JsonArray(new JsonObject { ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = 0 }, ["indices"] = 1 }) }),
        ["accessors"] = new JsonArray(
            new JsonObject { ["bufferView"] = 0, ["componentType"] = positionType, ["count"] = count, ["type"] = "VEC3" },
            new JsonObject { ["bufferView"] = 1, ["componentType"] = indexType, ["count"] = 3, ["type"] = "SCALAR" }),
        ["bufferViews"] = new JsonArray(
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = positionBytes },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = positionBytes, ["byteLength"] = indexBytes }),
        ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = positionBytes + indexBytes }),
    };

    [Fact]
    public void Quantized_positions_are_read()
    {
        var bin = new List<byte>();
        foreach (var v in (short[])[0, 0, 0, 0, 1000, 0, 0, 0, 0, -2000, 0, 0]) bin.AddRange(BitConverter.GetBytes(v));
        foreach (var i in (ushort[])[0, 1, 2]) bin.AddRange(BitConverter.GetBytes(i));
        var json = OneMesh(3, 5122, 5123, 24, 6);
        json["bufferViews"]![0]!["byteStride"] = 8;
        json["extensionsRequired"] = new JsonArray("KHR_mesh_quantization");
        var part = Assert.Single(GltfLoader.Load(Glb(json, bin.ToArray())).Meshes[0].Parts);
        Assert.Equal(new Vector3(1000, 0, 0), part.Vertices[1].Position);
        Assert.Equal(new Vector3(0, -2000, 0), part.Vertices[2].Position);
    }

    /// <summary>
    /// The same meshes (small: a monkey with sharp borders in its texture, a flat-shaded torus, a colored sheet with holes;
    /// dense: a smoother monkey) as Blender compresses them with Draco. See Data/Compressed/README.md.
    /// </summary>
    static string Compressed(string file) => Path.Combine(Folder(), "Data", "Compressed", file);

    static string Folder([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    public static TheoryData<string> CompressedModels => new(Directory.GetFiles(Path.Combine(Folder(), "Data", "Compressed"), "*.glb")
        .Select(f => Path.GetFileName(f)).Where(f => !f.EndsWith("plain.glb")));

    [Theory]
    [MemberData(nameof(CompressedModels))]
    public void Compressed_meshes_have_the_same_triangles(string file)
    {
        var plain = GltfLoader.Load(File.ReadAllBytes(Compressed(file[..file.IndexOf('-')] + "-plain.glb")));
        var packed = GltfLoader.Load(File.ReadAllBytes(Compressed(file)));
        Assert.Equal(plain.Meshes.Select(m => m.Name), packed.Meshes.Select(m => m.Name));
        for (int m = 0; m < plain.Meshes.Count; m++)
        {
            MeshPart a = Assert.Single(plain.Meshes[m].Parts), b = Assert.Single(packed.Meshes[m].Parts);
            Assert.Equal(a.Indices.Length, b.Indices.Length);
            // Compression changes the order of triangles and where each starts. Every one must be found, once.
            // They are sorted by their middles, so that only a few need a look.
            float Middle(MeshPart p, int t) => p.Vertices[p.Indices[t]].Position.X + p.Vertices[p.Indices[t + 1]].Position.X + p.Vertices[p.Indices[t + 2]].Position.X;
            var left = Enumerable.Range(0, b.Indices.Length / 3).Select(u => (X: Middle(b, u * 3), First: u * 3)).OrderBy(u => u.X).ToList();
            for (int t = 0; t < a.Indices.Length; t += 3)
            {
                float x = Middle(a, t);
                int from = left.BinarySearch((x - 0.003f, 0)), found = -1;
                for (int i = from < 0 ? ~from : from; i < left.Count && left[i].X < x + 0.003f && found < 0; i++)
                    for (int turn = 0; turn < 3 && found < 0; turn++)
                        if (Enumerable.Range(0, 3).All(k => Same(a.Vertices[a.Indices[t + k]], b.Vertices[b.Indices[left[i].First + (k + turn) % 3]]))) found = i;
                Assert.True(found >= 0, $"{plain.Meshes[m].Name}: triangle {t / 3} of {a.Indices.Length / 3} is missing");
                left.RemoveAt(found);
            }
        }

        static bool Same(MeshVertex a, MeshVertex b) => Vector3.Distance(a.Position, b.Position) < 0.001f && Vector3.Distance(a.Normal, b.Normal) < 0.02f &&
            Vector2.Distance(a.Uv, b.Uv) < 0.001f && Vector4.Distance(a.Color, b.Color) < 0.01f;
    }

    [Fact]
    public void Meshopt_data_is_unpacked_as_its_format_says()
    {
        // Worked out by hand. Vertices, version 0: 16 of them, the first byte of each grows by one from 10.
        byte[] vertices = [0xA0, 0x01, 0x2A, 0xAA, 0xAA, 0xAA, 0, 0, 0, .. new byte[28], 10, 0, 0, 0];
        var read = MeshoptDecoder.Decode(vertices, 16, 4, "ATTRIBUTES", "NONE");
        for (int i = 0; i < 16; i++) Assert.Equal([(byte)(10 + i), 0, 0, 0], read[(i * 4)..(i * 4 + 4)]);

        // The same, but the third one is 50 more: that doesn't fit in two bits and comes after the group.
        vertices = [0xA0, 0x01, 0x2E, 0xAA, 0xAA, 0xAA, 100, 0, 0, 0, .. new byte[28], 10, 0, 0, 0];
        read = MeshoptDecoder.Decode(vertices, 16, 4, "ATTRIBUTES", "NONE");
        Assert.Equal([10, 11, 61, 62], new[] { read[0], read[4], read[8], read[12] });

        Assert.Equal([0, 0, 1, 0, 2, 0, 0, 0, 2, 0, 3, 0, 3, 0, 2, 0, 4, 0], MeshoptDecoder.Decode(Strip, 9, 2, "TRIANGLES", "NONE"));
        // Indices 5 and 6 by themselves, then 300 as a difference from the second of the two.
        Assert.Equal([5, 0, 6, 0, 44, 1], MeshoptDecoder.Decode([0xD1, 20, 4, 0xB1, 0x09, 0, 0, 0, 0], 3, 2, "INDICES", "NONE"));
        Assert.Throws<InvalidDataException>(() => MeshoptDecoder.Decode(Strip.AsSpan(0, 19), 9, 2, "TRIANGLES", "NONE"));
    }

    /// <summary>Triangles 0 1 2, 0 2 3, 3 2 4: a new one, then two that continue the newest edge and the one before it.</summary>
    static readonly byte[] Strip = [0xE1, 0xF0, 0x00, 0x10, .. new byte[16]];

    [Fact]
    public void A_model_with_meshopt_compression_is_read()
    {
        Vector3[] positions = [new(0, 0, 0), new(1, 0, 0), new(1, 2, 0), new(0, 2, -3.5f), new(1, 4, 0.25f)];
        var bin = new List<byte>([0xA1, 0xFF, 0xFF, 0xFF]); // every byte in full
        var raw = positions.SelectMany(p => (float[])[p.X, p.Y, p.Z]).SelectMany(BitConverter.GetBytes).ToArray();
        for (int k = 0; k < 12; k++)
            for (int i = 0; i < positions.Length; i++)
            {
                int d = (sbyte)(raw[i * 12 + k] - (i == 0 ? 0 : raw[i * 12 - 12 + k]));
                bin.Add((byte)(d << 1 ^ d >> 7));
            }
        bin.AddRange(new byte[24]);
        int vertexBytes = bin.Count;
        bin.AddRange(Strip);

        foreach (string name in (string[])["EXT_meshopt_compression", "KHR_meshopt_compression"])
        {
            var json = OneMesh(5, 5126, 5123, 60, 18);
            json["accessors"]![1]!["count"] = 9;
            json["extensionsRequired"] = new JsonArray(name);
            json["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Count }, new JsonObject { ["byteLength"] = 78 });
            void Pack(int view, int offset, int length, int stride, int count, string mode)
            {
                json["bufferViews"]![view]!["buffer"] = 1; // not in the file
                json["bufferViews"]![view]!["extensions"] = new JsonObject
                {
                    [name] = new JsonObject { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = length, ["byteStride"] = stride, ["count"] = count, ["mode"] = mode },
                };
            }
            Pack(0, 0, vertexBytes, 12, 5, "ATTRIBUTES");
            Pack(1, vertexBytes, Strip.Length, 2, 9, "TRIANGLES");
            var part = Assert.Single(GltfLoader.Load(Glb(json, bin.ToArray())).Meshes[0].Parts);
            Assert.Equal(positions, part.Vertices.Select(v => v.Position));
            Assert.Equal([0u, 1u, 2u, 0u, 2u, 3u, 3u, 2u, 4u], part.Indices);
        }
    }

    [Theory]
    [MemberData(nameof(CompressedModels))]
    public void Broken_compressed_meshes_are_refused(string file)
    {
        // Whatever is wrong with the data, it ends with an error that says so: no endless loop, no reading elsewhere.
        var bytes = File.ReadAllBytes(Compressed(file));
        int start = 28 + BitConverter.ToInt32(bytes, 12);
        var random = new Random(3);
        for (int i = 0; i < 150; i++)
        {
            var broken = (byte[])bytes.Clone();
            for (int k = 0; k < 1 + i % 4; k++) broken[random.Next(start, broken.Length)] = (byte)random.Next(256);
            try { GltfLoader.Load(broken); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException) { }
        }
    }
}
