using System.Buffers.Binary;
using Ephir.Audio;
using Ephir.Build;
using Ephir.Cli;
using Ephir.Scenes;
using Ephir.Scenes.Audio;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Building a game: the asset pack, Game.json, the icon and what `ephir build` checks and writes.</summary>
[Collection("ComponentTypes")] // changes Assets.Root
public sealed class GameBuildTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-build-").FullName;
    readonly string _previousRoot = Assets.Root;
    readonly AssetPack? _previousPack = Assets.Pack;

    public void Dispose()
    {
        Assets.Root = _previousRoot;
        Assets.Pack = _previousPack;
        AudioClips.Forget();
        Directory.Delete(_root, recursive: true);
    }

    string Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    /// <summary>A minimal game project, as `ephir build` sees it.</summary>
    GameProject MakeProject(string settings = """{ "name": "My Game", "startScene": "Scenes/A.scene" }""")
    {
        Write("Game.csproj", """<Project><Import Project="Ephir.Game.targets" /></Project>""");
        Write("Assets/Game.json", settings);
        Write("Assets/Scenes/A.scene", "{}");
        return GameProject.Open(_root);
    }

    // ---------------------------------------------------------------- the pack

    [Fact]
    public void PackGivesBackEveryFile()
    {
        var text = string.Concat(Enumerable.Repeat("a line that repeats\n", 500));
        var noise = new byte[10_000];
        new Random(1).NextBytes(noise);
        File.WriteAllBytes(Path.Combine(_root, "noise.bin"), noise);
        File.WriteAllBytes(Path.Combine(_root, "music.ogg"), noise);
        var pak = Path.Combine(_root, "Assets.pak");
        AssetPack.Create(pak, [("Scenes/a.scene", Write("a", text)), ("noise.bin", Path.Combine(_root, "noise.bin")),
            ("Sounds\\music.ogg", Path.Combine(_root, "music.ogg")), ("empty.txt", Write("e", ""))]);

        var pack = AssetPack.Open(pak);
        Assert.Equal(4, pack.Files.Count);
        using (var reader = new StreamReader(pack.OpenRead("Scenes/a.scene"))) Assert.Equal(text, reader.ReadToEnd());
        Assert.Equal(noise, ReadAll(pack.OpenRead("noise.bin")));
        Assert.Equal(noise, ReadAll(pack.OpenRead("Sounds/music.ogg")));
        Assert.Empty(ReadAll(pack.OpenRead("empty.txt")));
        Assert.True(new FileInfo(pak).Length < noise.Length * 2 + text.Length / 4, "text is compressed");
        Assert.True(pack.Contains("scenes\\A.scene"), "case and slashes don't matter");
        Assert.True(pack.Contains("Scenes/../Scenes/./a.scene"));
        Assert.Throws<FileNotFoundException>(() => pack.OpenRead("missing.png"));
    }

    static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    [Fact]
    public void PackedStreamsSeekAndDontDisturbEachOther()
    {
        var bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        var source = Path.Combine(_root, "a.ogg");
        File.WriteAllBytes(source, bytes);
        var pak = Path.Combine(_root, "p.pak");
        AssetPack.Create(pak, [("a.ogg", source), ("b.ogg", source)]);
        var pack = AssetPack.Open(pak);
        using var one = pack.OpenRead("a.ogg");
        using var two = pack.OpenRead("a.ogg");
        one.Position = 4000;
        Assert.Equal(bytes[4000], one.ReadByte());
        Assert.Equal(bytes[0], two.ReadByte());
        one.Seek(-1, SeekOrigin.End);
        Assert.Equal(bytes[^1], one.ReadByte());
        Assert.Equal(-1, one.ReadByte()); // not the next file's bytes
        Assert.Throws<IOException>(() => one.Seek(-1, SeekOrigin.Begin));
    }

    [Fact]
    public void DamagedPacksAreReported()
    {
        Assert.Throws<InvalidDataException>(() => AssetPack.Open(Write("not.pak", "this is some other file")));
        var pak = Path.Combine(_root, "p.pak");
        AssetPack.Create(pak, [("a.txt", Write("a", "hello"))]);
        var bytes = File.ReadAllBytes(pak);
        for (int length = 0; length < bytes.Length; length++)
        {
            File.WriteAllBytes(pak, bytes[..length]);
            Assert.Throws<InvalidDataException>(() => AssetPack.Open(pak));
        }
    }

    [Fact]
    public void NamesThatDifferOnlyInCaseAreRefused()
    {
        var file = Write("a", "x");
        var e = Assert.Throws<InvalidDataException>(() => AssetPack.Create(Path.Combine(_root, "p.pak"), [("Hero.png", file), ("hero.png", file)]));
        Assert.Contains("rename", e.Message);
    }

    [Fact]
    public void TheEngineReadsScenesPrefabsAndSoundsFromThePack()
    {
        var assets = Path.Combine(_root, "Assets");
        Assets.Root = assets;
        var scene = new Scene("Level");
        var enemy = scene.CreateEntity("Enemy");
        enemy.AddComponent<SpriteRenderer>().Texture = "Sprites/enemy.png";
        SceneSerializer.Save(scene, "Scenes/Level.scene");
        Prefabs.Save(enemy, "Prefabs/Enemy.prefab");
        Directory.CreateDirectory(Path.Combine(assets, "Sounds"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "../../../Data/tones.ogg"), Path.Combine(assets, "Sounds/tones.ogg"));
        var expected = AudioClip.Load(Path.Combine(assets, "Sounds/tones.ogg"));
        var pak = Path.Combine(_root, "Assets.pak");
        AssetPack.Create(pak, Directory.GetFiles(assets, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(assets, f), f)));
        Directory.Delete(assets, recursive: true);
        Prefabs.Forget();
        AudioClips.Forget();

        Assets.Pack = AssetPack.Open(pak);
        Assert.True(Assets.IsPacked);
        Assert.False(Assets.IsSourceFolder);
        Assert.True(Assets.Exists("Scenes/Level.scene"));
        Assert.True(Assets.Exists(Assets.Path("Scenes/Level.scene")));
        Assert.False(Assets.Exists("Scenes/Other.scene"));
        Assert.Equal(DateTime.MinValue, Assets.Stamp("Scenes/Other.scene"));
        Assert.Equal("Sprites/enemy.png", SceneSerializer.Load("Scenes/Level.scene").Find("Enemy")!.GetComponent<SpriteRenderer>()!.Texture);
        Assert.NotNull(Prefabs.Get("Prefabs/Enemy.prefab"));
        Assert.Equal(expected.Frames, AudioClips.Get("Sounds/tones.ogg")!.Frames);

        // Music streams from the middle of the pack.
        var streamed = AudioClips.Get("Sounds/tones.ogg", stream: true)!;
        Assert.True(streamed.IsStreamed);
        using var reader = streamed.OpenStream();
        long at = expected.Frames / 2;
        reader.Seek(at);
        var part = new float[200 * expected.Channels];
        Assert.Equal(200, reader.Read(part, 200));
        var samples = expected.Samples!.AsSpan((int)at * expected.Channels, part.Length).ToArray();
        for (int i = 0; i < part.Length; i++) Assert.Equal(samples[i], part[i], 3);
        Prefabs.Forget();
    }

    [Fact]
    public void WatchingAFileInAMissingFolderReportsNothing()
    {
        using var watcher = new FileWatcher(Path.Combine(_root, "nowhere", "a.wgsl"));
        Assert.False(watcher.PollChanged());
    }

    // ---------------------------------------------------------------- Game.json and the icon

    [Fact]
    public void GameSettingsSurviveSaving()
    {
        var settings = new GameSettings
        {
            Name = "Şəhər \"2\" & co", Version = "2.1", Icon = "Icon.png", StartScene = "Scenes/B.scene",
            Width = 800, Height = 600, Resizable = false, Fullscreen = true, VSync = false, Style = GameStyle.Isometric,
        };
        var read = GameSettings.Parse(settings.ToJson());
        Assert.Equal(settings.ToJson(), read.ToJson());
        Assert.Contains("Şəhər", settings.ToJson()); // readable in the file

        var defaults = GameSettings.Parse("""{ "window": { "width": 5 } }""");
        Assert.Equal(160, defaults.Width);
        Assert.Equal(720, defaults.Height);
        Assert.True(defaults.Resizable);
        Assert.Equal(GameStyle.SideView, defaults.Style); // projects made before styles existed
        Assert.Equal(GameStyle.Isometric, read.Style);
        foreach (var bad in new[] { "", "[]", "{", """{ "name": 5 }""", """{ "window": { "width": "wide" } }""" })
            Assert.Throws<InvalidDataException>(() => GameSettings.Parse(bad));
    }

    [Fact]
    public void IconsKeepTheirColorsAndShape()
    {
        // 2 × 4, all red: becomes a square with see-through sides.
        var red = Enumerable.Repeat(new byte[] { 255, 0, 0, 255 }, 8).SelectMany(p => p).ToArray();
        var big = IconImage.Square(2, 4, red, 8);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, big[..4]);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, big[(4 * 4)..(4 * 4 + 4)]);
        // Averaged into one pixel: half of it is empty, and it stays pure red.
        Assert.Equal(new byte[] { 255, 0, 0, 127 }, IconImage.Square(2, 4, red, 1));
    }

    [Fact]
    public void IconFilesHaveEverySize()
    {
        var png = Path.Combine(_root, "icon.png");
        Png.Write(png, 32, 32, Enumerable.Repeat((byte)200, 32 * 32 * 4).ToArray());
        var image = IconFile.Read(png);

        var ico = IconFile.Ico(image);
        int count = BinaryPrimitives.ReadInt16LittleEndian(ico.AsSpan(4));
        Assert.Equal(7, count);
        for (int i = 0; i < count; i++)
        {
            var entry = ico.AsSpan(6 + i * 16, 16);
            var picture = ico.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(entry[12..]), BinaryPrimitives.ReadInt32LittleEndian(entry[8..]));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, picture[..4].ToArray());
            int width = BinaryPrimitives.ReadInt32BigEndian(picture[16..]);
            Assert.Equal(entry[0], (byte)width); // 256 is written as 0
        }
        var icns = IconFile.Icns(image);
        Assert.Equal(icns.Length, BinaryPrimitives.ReadInt32BigEndian(icns.AsSpan(4)));
        Assert.Throws<BuildException>(() => IconFile.Read(Write("bad.png", "not a picture")));
    }

    // ---------------------------------------------------------------- building

    [Fact]
    public void ScriptsAndHiddenFilesStayOutOfThePack()
    {
        var project = MakeProject();
        Write("Assets/Scripts/Hero.cs", "class Hero;");
        Write("Assets/.git/config", "");
        Write("Assets/Sprites/.DS_Store", "");
        Write("Assets/Sprites/hero.png", "");
        Assert.Equal(["Game.json", "Scenes/A.scene", "Sprites/hero.png"], project.PackedFiles().Select(f => f.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OnlyGameProjectsOpen()
    {
        Assert.Contains("no game project", Assert.Throws<BuildException>(() => GameProject.Open(_root)).Message);
        Write("Game.csproj", "<Project />");
        Assert.Contains("Assets", Assert.Throws<BuildException>(() => GameProject.Open(_root)).Message);
        Directory.CreateDirectory(Path.Combine(_root, "Assets"));
        Assert.Contains("Ephir.Game.targets", Assert.Throws<BuildException>(() => GameProject.Open(_root)).Message);
        Assert.Equal("My Game", MakeProject().ReadSettings().Name);
    }

    void Check(GameProject project, string output) => GameBuilder.Check(project,
        new BuildOptions { Target = BuildTarget.Find("linux")! }, project.ReadSettings(), output, Path.Combine(_root, "obj", "m"));

    [Fact]
    public void MistakesAreFoundBeforeCompiling()
    {
        string Error(string settings) => Assert.Throws<BuildException>(() => Check(MakeProject(settings), Path.Combine(_root, "Builds", "x"))).Message;
        Assert.Contains("start scene", Error("""{ "startScene": "Scenes/B.scene" }"""));
        Assert.Contains("icon", Error("""{ "startScene": "Scenes/A.scene", "icon": "no.png" }"""));
        Assert.Contains("version", Error("""{ "startScene": "Scenes/A.scene", "version": "one" }"""));

        var project = MakeProject();
        Check(project, Path.Combine(_root, "Builds", "x"));
        foreach (var bad in new[] { _root, Path.GetDirectoryName(_root)!, project.AssetsFolder, Path.Combine(project.AssetsFolder, "Out") })
            Assert.Contains("folder of its own", Assert.Throws<BuildException>(() => Check(project, bad)).Message);
    }

    [Fact]
    public void ABuildReplacesOnlyItsOwnFiles()
    {
        var project = MakeProject();
        var output = Path.Combine(_root, "Out");
        var manifest = Path.Combine(_root, "obj", "m");
        Directory.CreateDirectory(Path.Combine(_root, "obj"));
        Write("s1/game", "1");
        Write("s1/old/lib.so", "1");
        GameBuilder.Install(Path.Combine(_root, "s1"), output, manifest);
        Write("Out/steam_appid.txt", "480"); // the developer's own

        Check(project, output);
        Write("s2/game", "2");
        GameBuilder.Install(Path.Combine(_root, "s2"), output, manifest);
        Assert.Equal("2", File.ReadAllText(Path.Combine(output, "game")));
        Assert.False(Directory.Exists(Path.Combine(output, "old")));
        Assert.True(File.Exists(Path.Combine(output, "steam_appid.txt")));

        // A folder with files that no build made is left alone.
        Write("Photos/me.jpg", "");
        Assert.Contains("earlier build", Assert.Throws<BuildException>(() => Check(project, Path.Combine(_root, "Photos"))).Message);
    }

    [Fact]
    public void BuildingSomewhereElseDoesntForgetTheFirstFolder()
    {
        var project = MakeProject();
        string one = Path.Combine(_root, "One"), two = Path.Combine(_root, "Two");
        Directory.CreateDirectory(project.WorkFolder);
        foreach (var output in new[] { one, two })
        {
            Write("staging/game", "1");
            GameBuilder.Install(Path.Combine(_root, "staging"), output, GameBuilder.ManifestOf(project, output));
        }
        foreach (var output in new[] { one, two })
            GameBuilder.Check(project, new BuildOptions { Target = BuildTarget.All[0] }, project.ReadSettings(), output, GameBuilder.ManifestOf(project, output));
    }

    [Theory]
    [InlineData("Ephir Sandbox", "win-x64", "Ephir Sandbox")]
    [InlineData("Ephir Sandbox", "linux-x64", "Ephir-Sandbox")]
    [InlineData("What? A/B: \"Test\"...", "win-x64", "What AB Test")]
    [InlineData("???", "win-x64", "Game")]
    public void ProgramNamesWorkOnEverySystem(string game, string rid, string expected) =>
        Assert.Equal(expected, GameBuilder.ProgramName(game, BuildTarget.Find(rid)!));

    [Fact]
    public void CompilerErrorsAreShort()
    {
        var error = "/game/Assets/Scripts/Hero.cs(3,5): error CS0103: The name 'x' does not exist";
        Assert.Equal(error, GameBuilder.Errors(["Restoring", $"{error} [/game/Game.csproj]", $"{error} [/game/Game.csproj]"]));
        Assert.Equal("Something odd", GameBuilder.Errors(["Something odd"]));
        Assert.Equal("Rock %26 Roll%3B 50%25".Replace("%26", "&"), GameBuilder.Escape("Rock & Roll; 50%"));
    }

    [Fact]
    public void CommandLineIsUnderstood()
    {
        var c = Command.Parse(["build", "games/one", "-t", "linux", "--target", "win-x64", "-t", "linux", "-o", "out", "--archive"]);
        Assert.Equal("games/one", c.Project);
        Assert.Equal(["linux-x64", "win-x64"], c.Targets.Select(t => t.Rid));
        Assert.Equal("out", c.Output);
        Assert.True(c.Archive);
        Assert.False(c.Aot);
        Assert.Equal(BuildTarget.All, Command.Parse(["build", "-t", "all"]).Targets);
        Assert.True(Command.Parse(["help"]).ShowHelp);
        Assert.Equal(Verb.Hub, Command.Parse([]).Verb);
        Assert.Equal("games/one", Command.Parse(["hub", "games/one"]).Open);
        Assert.Null(Command.Parse(["hub"]).Open);
        Assert.Throws<BuildException>(() => Command.Parse(["hub", "a", "b"]));
        Assert.True(Command.Parse(["build", "--help"]).ShowHelp);
        foreach (var bad in new string[][] { ["bild"], ["build", "-t"], ["build", "-t", "amiga"], ["build", "--fast"], ["build", "a", "b"] })
            Assert.Throws<BuildException>(() => Command.Parse(bad));
    }
}
