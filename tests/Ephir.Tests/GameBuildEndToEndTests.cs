using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Ephir.Build;
using Ephir.Editor.Panels;
using Ephir.Editor.Ui;

namespace Ephir.Tests;

/// <summary>A test that builds a real game: about a minute, a .NET SDK and (the first time) a download. Off unless asked for.</summary>
sealed class BuildFactAttribute : FactAttribute
{
    public BuildFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("EPHIR_BUILD_TESTS") != "1") Skip = "Set EPHIR_BUILD_TESTS=1 to build real games.";
    }
}

/// <summary>`ephir build` from a game project to a running game.</summary>
[Collection("ComponentTypes")] // changes Assets.Root
public sealed class GameBuildEndToEndTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-e2e-").FullName;
    static readonly BuildTarget Here = BuildTarget.Current!;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    GameProject MakeGame()
    {
        var targets = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Ephir.Game.targets"));
        Write("Tiny.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <Import Project="{targets}" />
            </Project>
            """);
        Write("Program.cs", """
            using var game = new TinyGame();
            #if EPHIR_EDITOR
            game.Overlay = new Ephir.Editor.EditorOverlay();
            #endif
            game.Run();
            sealed class TinyGame : Ephir.Scenes.SceneGame;
            """);
        // MSBuild gives ; and % a meaning; the name must arrive as it is.
        Write("Assets/Game.json", """{ "name": "Tiny; 100% Game", "version": "1.2.3", "startScene": "Scenes/A.scene", "window": { "fullscreen": true } }""");
        Write("Assets/Scripts/Hello.cs", """
            using Ephir;
            using Ephir.Scenes;
            public sealed class Hello : Component
            {
                public string Who = "nobody";
                protected override void Start() => Log.Info($"Hello, {Who}!");
            }
            """);
        Write("Assets/Scenes/A.scene", """
            { "name": "A", "entities": [
              { "id": "11111111111111111111111111111111", "name": "Camera", "components": [
                { "type": "Ephir.Scenes.Components.SceneCamera" }, { "type": "Hello", "data": { "Who": "player" } } ] } ] }
            """);
        return GameProject.Open(_root);
    }

    [BuildFact]
    public async Task ABuiltGameRunsByItself()
    {
        var result = await GameBuilder.Build(MakeGame(), new BuildOptions { Target = Here, Archive = true });

        var content = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(result.Program));
        Assert.Contains("Ephir.Scenes.dll", content); // the check below can see what's inside
        foreach (var left in new[] { "Ephir.Editor.dll", "Microsoft.CodeAnalysis.dll", "ImGui.NET.dll", _root }) Assert.DoesNotContain(left, content);
        var files = Directory.GetFiles(result.Folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(files, f => f!.EndsWith(".cs") || f.EndsWith(".pdb") || f.Contains("cimgui"));
        Assert.Contains(AssetPack.FileName, files);
        if (OperatingSystem.IsWindows() && result.Warning is null) Assert.Contains("vcruntime140.dll", files);
        Assert.True(File.Exists(result.Archive));

        var saves = Path.Combine(_root, "saves");
        var picture = Path.Combine(_root, "shot.png");
        var info = new ProcessStartInfo(result.Program) { WorkingDirectory = _root, UseShellExecute = false };
        info.Environment["EPHIR_SAVE_DIR"] = saves;
        info.Environment["EPHIR_NO_AUDIO"] = "1";
        info.Environment["EPHIR_SCREENSHOT"] = picture;
        info.Environment["EPHIR_SCREENSHOT_FRAME"] = "30";
        info.Environment["EPHIR_SCREENSHOT_EXIT"] = "1";
        using var game = Process.Start(info)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try { await game.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { game.Kill(); }
        var log = await File.ReadAllTextAsync(Path.Combine(saves, "log.txt"));
        Assert.True(game.ExitCode == 0, log);
        Assert.Contains("Hello, player!", log);
        Assert.DoesNotContain("[Error]", log);
        // Full screen: not the 1280 × 720 of a window.
        var png = await File.ReadAllBytesAsync(picture);
        Assert.NotEqual((1280, 720), (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))));
    }

    [BuildFact]
    public async Task TheEditorBuildsInTheBackground()
    {
        var project = MakeGame();
        var previous = Assets.Root;
        Assets.Root = project.AssetsFolder;
        try
        {
            using var panel = new BuildPanel(new Toasts(), start => start(), () => { });
            panel.Start();
            Assert.True(panel.IsBuilding);
            for (int i = 0; panel.IsBuilding && i < 1200; i++)
            {
                await Task.Delay(100);
                panel.Finish(); // as every frame does
            }
            Assert.False(panel.IsBuilding);
            Assert.True(File.Exists(Path.Combine(project.BuildsFolder, Here.Rid, AssetPack.FileName)));
        }
        finally { Assets.Root = previous; }
    }

    [BuildFact]
    public async Task AScriptErrorIsNamedAndTheOldBuildStays()
    {
        var project = MakeGame();
        Write("Assets/Scripts/Broken.cs", "class Broken { int x = \"text\"; }");
        var e = await Assert.ThrowsAsync<BuildException>(() => GameBuilder.Build(project, new BuildOptions { Target = Here }));
        Assert.Contains("Broken.cs(1,24): error CS0029", e.Message);
        Assert.Single(e.Message.Split('\n'));
        Assert.False(Directory.Exists(project.BuildsFolder));
    }

    [BuildFact]
    public async Task CancellingStopsTheCompiler()
    {
        var project = MakeGame();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GameBuilder.Build(project, new BuildOptions { Target = Here }, cancel: cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.False(Directory.Exists(project.BuildsFolder));
    }
}
