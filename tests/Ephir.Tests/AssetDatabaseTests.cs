using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Asset ids, meta files and texture import. They change <see cref="Assets.Root"/>, so they run apart from other scene tests.</summary>
[Collection("ComponentTypes")]
public sealed class AssetDatabaseTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-assetdb-").FullName;
    readonly string _assets;
    readonly string _previousRoot = Assets.Root;

    public AssetDatabaseTests()
    {
        _assets = Path.Combine(_root, "Assets");
        Directory.CreateDirectory(_assets);
        Assets.Root = _assets;
        AssetDatabase.Reset();
        Prefabs.Forget();
    }

    public void Dispose()
    {
        Prefabs.Forget();
        Assets.Root = _previousRoot;
        AssetDatabase.Reset();
        Directory.Delete(_root, recursive: true);
    }

    string Full(string path) => Path.Combine(_assets, path);

    void Png(string path, int width = 8, int height = 8, byte alpha = 255)
    {
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            rgba[i * 4] = (byte)(i * 37);
            rgba[i * 4 + 1] = (byte)(i * 11);
            rgba[i * 4 + 2] = (byte)(255 - i * 5);
            rgba[i * 4 + 3] = alpha;
        }
        Ephir.Png.Write(Full(path), width, height, rgba);
    }

    static Scene SceneWithSprite(string texture)
    {
        var scene = new Scene("Level");
        scene.CreateEntity("Hero").AddComponent<SpriteRenderer>().Texture = texture;
        return scene;
    }

    static string TextureOf(Scene scene) => scene.All().Single(e => e.Name == "Hero").GetComponent<SpriteRenderer>()!.Texture;

    [Fact]
    public void Refresh_gives_assets_meta_files_with_ids_that_stay()
    {
        Png("Sprites/hero.png");
        File.WriteAllText(Full("Game.json"), "{}");
        Directory.CreateDirectory(Full("Scripts"));
        File.WriteAllText(Full("Scripts/Hero.cs"), "class Hero {}");

        AssetDatabase.Refresh();

        Assert.True(File.Exists(Full("Sprites/hero.png.meta")));
        Assert.False(File.Exists(Full("Game.json.meta")));
        Assert.False(File.Exists(Full("Scripts/Hero.cs.meta")));
        var id = AssetDatabase.IdOf("Sprites/hero.png");
        Assert.NotNull(id);

        AssetDatabase.Reset();
        AssetDatabase.Refresh();
        Assert.Equal(id, AssetDatabase.IdOf("Sprites/hero.png"));
        Assert.Equal("Sprites/hero.png", AssetDatabase.PathOf(id!.Value));
    }

    [Fact]
    public void Renaming_or_moving_a_texture_doesnt_break_the_scene()
    {
        Png("Sprites/hero.png");
        AssetDatabase.Refresh();
        SceneSerializer.Save(SceneWithSprite("Sprites/hero.png"), "Scenes/Level.scene");
        var id = AssetDatabase.IdOf("Sprites/hero.png")!.Value;
        Assert.Contains($"Sprites/hero.png#{id:N}", File.ReadAllText(Full("Scenes/Level.scene")));

        AssetDatabase.Move("Sprites/hero.png", "Sprites/knight.png");
        Assert.Equal("Sprites/knight.png", TextureOf(SceneSerializer.Load("Scenes/Level.scene")));

        AssetDatabase.Move("Sprites", "Art/Characters");
        Assert.True(File.Exists(Full("Art/Characters/knight.png.meta")));
        Assert.Equal("Art/Characters/knight.png", TextureOf(SceneSerializer.Load("Scenes/Level.scene")));

        // A new editor session reads the ids from the meta files.
        AssetDatabase.Reset();
        Assert.Equal("Art/Characters/knight.png", TextureOf(SceneSerializer.Load("Scenes/Level.scene")));
    }

    [Fact]
    public void A_file_renamed_in_a_file_manager_keeps_its_id()
    {
        Png("Sprites/hero.png");
        AssetDatabase.Refresh();
        var id = AssetDatabase.IdOf("Sprites/hero.png");
        SceneSerializer.Save(SceneWithSprite("Sprites/hero.png"), "Level.scene");

        var moves = new List<(string, string)>();
        void OnMoved(string a, string b) => moves.Add((a, b));
        AssetDatabase.Moved += OnMoved;
        try
        {
            File.Move(Full("Sprites/hero.png"), Full("Sprites/knight.png")); // the meta file stays behind
            AssetDatabase.Refresh();
        }
        finally { AssetDatabase.Moved -= OnMoved; }

        Assert.Equal(id, AssetDatabase.IdOf("Sprites/knight.png"));
        Assert.True(File.Exists(Full("Sprites/knight.png.meta")));
        Assert.False(File.Exists(Full("Sprites/hero.png.meta")));
        Assert.Equal([("Sprites/hero.png", "Sprites/knight.png")], moves);
        Assert.Equal("Sprites/knight.png", TextureOf(SceneSerializer.Load("Level.scene")));
    }

    [Fact]
    public void A_file_moved_while_the_editor_was_closed_finds_its_meta_file_by_name()
    {
        Png("hero.png");
        AssetDatabase.Refresh();
        var id = AssetDatabase.IdOf("hero.png");
        SceneSerializer.Save(SceneWithSprite("hero.png"), "Level.scene");

        AssetDatabase.Reset(); // the editor is closed
        Directory.CreateDirectory(Full("Sprites"));
        File.Move(Full("hero.png"), Full("Sprites/hero.png"));
        AssetDatabase.Refresh();

        Assert.Equal(id, AssetDatabase.IdOf("Sprites/hero.png"));
        Assert.Equal("Sprites/hero.png", TextureOf(SceneSerializer.Load("Level.scene")));
    }

    [Fact]
    public void A_copy_with_its_meta_file_gets_an_id_of_its_own()
    {
        Png("hero.png");
        AssetDatabase.Refresh();
        var id = AssetDatabase.IdOf("hero.png");
        File.Copy(Full("hero.png"), Full("hero copy.png"));
        File.Copy(Full("hero.png.meta"), Full("hero copy.png.meta"));

        AssetDatabase.Refresh();

        Assert.Equal(id, AssetDatabase.IdOf("hero.png"));
        Assert.NotNull(AssetDatabase.IdOf("hero copy.png"));
        Assert.NotEqual(id, AssetDatabase.IdOf("hero copy.png"));
    }

    [Fact]
    public void Meta_files_of_deleted_assets_are_removed()
    {
        Png("old.png");
        AssetDatabase.Refresh();
        File.Delete(Full("old.png"));
        Png("other.png", 16, 16); // a different file: it must not take the old id
        var oldId = AssetDatabase.IdOf("old.png");

        AssetDatabase.Refresh();

        Assert.False(File.Exists(Full("old.png.meta")));
        Assert.Null(AssetDatabase.IdOf("old.png"));
        Assert.NotEqual(oldId, AssetDatabase.IdOf("other.png"));
    }

    [Fact]
    public void Scenes_saved_with_plain_paths_still_load()
    {
        Png("hero.png");
        File.WriteAllText(Full("Level.scene"), SceneSerializer.ToJson(SceneWithSprite("hero.png")));
        Assert.Equal("hero.png", TextureOf(SceneSerializer.Load("Level.scene")));

        // And a stored id that no longer exists falls back to its path.
        var json = File.ReadAllText(Full("Level.scene")).Replace("\"hero.png\"", $"\"hero.png#{Guid.NewGuid():N}\"");
        Assert.Equal("hero.png", TextureOf(SceneSerializer.FromJson(json)));
    }

    [Fact]
    public void Prefab_links_and_prefab_fields_follow_a_renamed_prefab()
    {
        var source = new Scene("Source");
        source.CreateEntity("Enemy").AddComponent<SpriteRenderer>();
        Prefabs.Save(source.Roots[0], "Prefabs/Enemy.prefab");
        AssetDatabase.Refresh();

        var level = new Scene("Level");
        Prefabs.Instantiate(level, "Prefabs/Enemy.prefab", null, Vector3.Zero);
        level.CreateEntity("Spawner").AddComponent<Spawner>().Enemy = new Prefab("Prefabs/Enemy.prefab");
        SceneSerializer.Save(level, "Level.scene");

        AssetDatabase.Move("Prefabs/Enemy.prefab", "Prefabs/Goblin.prefab");
        Prefabs.Forget();
        var loaded = SceneSerializer.Load("Level.scene");

        Assert.Equal("Prefabs/Goblin.prefab", loaded.All().Single(e => e.Name == "Enemy").PrefabPath);
        Assert.Equal("Prefabs/Goblin.prefab", loaded.All().Single(e => e.Name == "Spawner").GetComponent<Spawner>()!.Enemy!.Path);
    }

    [Fact]
    public void An_open_scene_follows_a_move()
    {
        var scene = SceneWithSprite("Sprites/hero.png");
        scene.Path = "Scenes/Level.scene";
        Assert.Equal(1, AssetReferences.Rename(scene, "Sprites/hero.png", "Art/hero.png"));
        Assert.Equal("Art/hero.png", TextureOf(scene));
        Assert.Equal(1, AssetReferences.Rename(scene, "Scenes/Level.scene", "Levels/One.scene"));
        Assert.Equal("Levels/One.scene", scene.Path);
        Assert.Equal(0, AssetReferences.Rename(scene, "nothing.png", "else.png"));
    }

    [Fact]
    public void A_built_game_reads_ids_from_its_pack()
    {
        Png("Sprites/hero.png");
        AssetDatabase.Refresh();
        SceneSerializer.Save(SceneWithSprite("Sprites/hero.png"), "Level.scene");
        AssetDatabase.Move("Sprites/hero.png", "Sprites/knight.png");
        // The scene still says hero.png; only the id knows where the texture went.
        Assert.Contains("Sprites/hero.png#", File.ReadAllText(Full("Level.scene")));

        var pack = Path.Combine(_root, AssetPack.FileName);
        AssetPack.Create(pack, Directory.EnumerateFiles(_assets, "*", SearchOption.AllDirectories)
            .Select(f => (Path.GetRelativePath(_assets, f), f)));
        Assets.Root = Path.Combine(_root, "Game", "Assets");
        Assets.Pack = AssetPack.Open(pack);

        Assert.Equal("Sprites/knight.png", TextureOf(SceneSerializer.Load("Level.scene")));
    }

    [Fact]
    public void Animations_and_game_settings_keep_ids_too()
    {
        Png("sheet.png");
        File.WriteAllText(Full("Main.scene"), SceneSerializer.ToJson(new Scene("Main")));
        AssetDatabase.Refresh();
        var anim = Ephir.Scenes.Animation.SpriteAnimation.Parse(Ephir.Scenes.Animation.SpriteAnimation.Template("sheet.png"));
        var settings = new GameSettings { StartScene = "Main.scene" };
        var animJson = anim.ToJson();
        var settingsJson = settings.ToJson();

        AssetDatabase.Move("sheet.png", "hero_sheet.png");
        AssetDatabase.Move("Main.scene", "Scenes/Main.scene");

        Assert.Equal("hero_sheet.png", Ephir.Scenes.Animation.SpriteAnimation.Parse(animJson).Texture);
        Assert.Equal("Scenes/Main.scene", GameSettings.Parse(settingsJson).StartScene);
    }

    // ---------------------------------------------------------------- import

    [Fact]
    public void Import_settings_live_in_the_meta_file()
    {
        Png("ground.png");
        AssetDatabase.Refresh();
        var id = AssetDatabase.IdOf("ground.png");
        var settings = new TextureImportSettings { Smooth = true, Mipmaps = true, MaxSize = 4, Compress = true, Repeat = true };

        settings.Save("ground.png");

        Assert.Equal(settings, TextureImportSettings.For("ground.png"));
        Assert.Equal(id, AssetDatabase.IdOf("ground.png"));
        Assert.Contains("\"filter\": \"linear\"", File.ReadAllText(Full("ground.png.meta")));
        Assert.Equal(TextureImportSettings.Default, TextureImportSettings.For("missing.png"));
    }

    [Fact]
    public void Import_scales_down_and_makes_mipmaps()
    {
        var rgba = Enumerable.Repeat((byte)200, 64 * 32 * 4).ToArray();
        var image = TextureImporter.Import(64, 32, rgba, new TextureImportSettings { MaxSize = 16, Mipmaps = true });

        Assert.Equal((16, 8), (image.Width, image.Height));
        Assert.Equal(TexturePixelFormat.Rgba8, image.Format);
        Assert.Equal(5, image.Levels.Length); // 16×8, 8×4, 4×2, 2×1, 1×1
        Assert.Equal(4, image.Levels[^1].Length);
        Assert.Equal(200, image.Levels[^1][0]); // a flat color stays the same color
    }

    [Fact]
    public void Compression_picks_bc1_for_opaque_and_bc3_for_soft_alpha_and_stays_close()
    {
        var rgba = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                int i = (y * 16 + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)(x * 16), (byte)(y * 16), 128, 255);
            }
        var opaque = TextureImporter.Import(16, 16, rgba, new TextureImportSettings { Compress = true });
        Assert.Equal(TexturePixelFormat.Bc1, opaque.Format);
        Assert.Equal(16 * 16 / 2, opaque.Levels[0].Length);
        Assert.True(MeanError(rgba, BlockCompression.Decode(opaque.Levels[0], 16, 16, alpha: false)) <= 12);

        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = (byte)(i % 256);
        var soft = TextureImporter.Import(16, 16, rgba, new TextureImportSettings { Compress = true });
        Assert.Equal(TexturePixelFormat.Bc3, soft.Format);
        Assert.Equal(16 * 16, soft.Levels[0].Length);
        Assert.True(MeanError(rgba, BlockCompression.Decode(soft.Levels[0], 16, 16, alpha: true)) <= 12);

        // Sizes that don't divide by 4, or a GPU without BC, keep the full image.
        Assert.Equal(TexturePixelFormat.Rgba8, TextureImporter.Import(6, 6, new byte[6 * 6 * 4], new TextureImportSettings { Compress = true }).Format);
        Assert.Equal(TexturePixelFormat.Rgba8, TextureImporter.Import(16, 16, rgba, new TextureImportSettings { Compress = true }, canCompress: false).Format);
    }

    [Fact]
    public void Transparent_pixels_dont_wash_out_the_colors_of_a_block()
    {
        // A blue sprite pixel next to invisible ones (whatever color they have) stays blue.
        var rgba = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++) (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((byte)255, (byte)255, (byte)255, (byte)0);
        (rgba[0], rgba[1], rgba[2], rgba[3]) = (40, 90, 220, 255);
        (rgba[4], rgba[5], rgba[6], rgba[7]) = (40, 90, 220, 128);
        foreach (bool alpha in new[] { true, false })
        {
            var decoded = BlockCompression.Decode(BlockCompression.Encode(rgba, 4, 4, alpha), 4, 4, alpha);
            Assert.InRange(decoded[0], 30, 50);
            Assert.InRange(decoded[1], 80, 100);
            Assert.InRange(decoded[2], 210, 230);
        }
    }

    /// <summary>The average difference per channel (a 4×4 block holds only four colors, so single pixels can be further off).</summary>
    static double MeanError(byte[] a, byte[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Average();

    [Fact]
    public void Imported_textures_are_cached_and_imported_again_when_something_changes()
    {
        Png("ground.png", 16, 16);
        AssetDatabase.Refresh();
        var settings = new TextureImportSettings { Mipmaps = true };
        Assert.Null(TextureImporter.Load("ground.png", TextureImportSettings.Default, true)); // nothing to do: used as it is

        var first = TextureImporter.Load("ground.png", settings, true)!;
        var cache = Path.Combine(_root, ".ephir", "cache", $"{AssetDatabase.IdOf("ground.png"):N}.etex");
        Assert.True(File.Exists(cache));
        var written = File.GetLastWriteTimeUtc(cache);

        var again = TextureImporter.Load("ground.png", settings, true)!;
        Assert.Equal(written, File.GetLastWriteTimeUtc(cache)); // read from the cache
        Assert.Equal(first.Levels.Length, again.Levels.Length);
        Assert.Equal(first.Levels[0], again.Levels[0]);

        var smaller = TextureImporter.Load("ground.png", settings with { MaxSize = 8 }, true)!;
        Assert.Equal(8, smaller.Width); // other settings: imported again

        Png("ground.png", 32, 32);
        File.SetLastWriteTimeUtc(Full("ground.png"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(32, TextureImporter.Load("ground.png", settings, true)!.Width); // a changed image: imported again
    }

    [Fact]
    public void Builds_pack_textures_ready_for_the_gpu()
    {
        File.WriteAllText(Path.Combine(_root, "Game.csproj"), "<Project><Import Project=\"Ephir.Game.targets\" /></Project>");
        Png("plain.png");
        Png("ground.png", 16, 16);
        AssetDatabase.Refresh();
        new TextureImportSettings { Compress = true, Mipmaps = true }.Save("ground.png");
        var project = Ephir.Build.GameProject.Open(Path.Combine(_root, "Game.csproj"));

        var packed = project.PackedFiles().ToList();
        Assert.Contains(packed, f => f.Path == "ground.png.meta");
        var imported = Ephir.Build.GameBuilder.ImportTextures(project, packed, Path.Combine(_root, "work"));

        var entry = Assert.Single(imported);
        Assert.Equal(TextureImporter.PackedPath(AssetDatabase.IdOf("ground.png")!.Value), entry.Path);
        using var stream = File.OpenRead(entry.Source);
        var texture = ImportedTexture.Read(stream, null)!;
        Assert.Equal(TexturePixelFormat.Bc1, texture.Format);
        Assert.Equal(5, texture.Levels.Length);
    }
}
