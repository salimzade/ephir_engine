using System.Security;
using System.Text;

namespace Ephir.Build;

/// <summary>How a game gets the engine.</summary>
public abstract record EngineSource
{
    /// <summary>From the engine's source folder: changes to the engine show up in the game at once. For engine work.</summary>
    public sealed record Folder(string Path) : EngineSource;

    /// <summary>
    /// From the NuGet packages of a version: the game builds on any computer that can get them (from the local feed
    /// <see cref="Engine.PackageFeed"/>, or nuget.org once the engine is published there).
    /// </summary>
    public sealed record Packages(string Version) : EngineSource;

    /// <summary>The engine's source folder when this program runs from it, else this engine's packages.</summary>
    public static EngineSource Default => Engine.SourceFolder is { } folder ? new Folder(folder) : new Packages(Engine.Version);
}

/// <summary>What <see cref="ProjectTemplate.Create"/> makes.</summary>
public sealed record NewProject
{
    /// <summary>The game's name, as players see it: "Castle Keeper". The code's names are made from it.</summary>
    public required string Name { get; init; }

    /// <summary>The folder to put the project in. It must not exist, or be empty.</summary>
    public required string Folder { get; init; }

    public EngineSource Engine { get; init; } = EngineSource.Default;

    /// <summary>What the game's first scene and its new scenes start as (the camera, gravity). Changeable later.</summary>
    public GameStyle Style { get; init; } = GameStyle.SideView;
}

/// <summary>
/// Makes a new game project anywhere on disk, apart from the engine's repository: a .csproj, a game class, Assets with
/// Game.json and a first script, and settings for VS Code and git. Opened with <c>dotnet run</c>, it starts in the editor.
/// </summary>
public static class ProjectTemplate
{
    const int MaxNameLength = 64;

    /// <summary>Why <paramref name="name"/> can't name a game, or null when it can.</summary>
    public static string? CheckName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give the game a name.";
        if (name.Length > MaxNameLength) return $"Use at most {MaxNameLength} characters.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            return "Leave out / \\ : * ? \" < > |, which can't be in a folder's name.";
        if (!name.Any(char.IsAsciiLetter)) return "Use at least one Latin letter: the code's names are made from them.";
        return null;
    }

    /// <summary>
    /// The name for the code, the .csproj and the folder: the name's Latin letters and digits, each word capitalized,
    /// never starting with a digit. "castle keeper 2" → "CastleKeeper2".
    /// </summary>
    public static string CodeName(string name)
    {
        var code = new StringBuilder();
        bool upper = true;
        foreach (var c in name.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (code.Length == 0 && char.IsAsciiDigit(c)) code.Append("Game");
                code.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else upper = true;
        }
        return code.Length == 0 ? "Game" : code.ToString();
    }

    /// <summary>The folder a project named <paramref name="name"/> gets in <paramref name="parent"/>.</summary>
    public static string FolderFor(string parent, string name) => Path.Combine(Path.GetFullPath(parent), CodeName(name));

    /// <summary>Makes the project and returns it. Throws <see cref="BuildException"/> when it can't.</summary>
    public static GameProject Create(NewProject project)
    {
        var name = project.Name.Trim();
        if (CheckName(name) is { } problem) throw new BuildException(problem);
        var folder = Path.GetFullPath(project.Folder);
        if (File.Exists(folder)) throw new BuildException($"{folder} is a file.");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new BuildException($"{folder} already has files in it. Choose a new or empty folder.");
        if (project.Engine is EngineSource.Folder source && !Engine.IsSource(source.Path))
            throw new BuildException($"{source.Path} isn't the engine's folder: it has no src/Ephir.Game.targets.");
        if (project.Engine is EngineSource.Packages { Version: var v } && string.IsNullOrWhiteSpace(v))
            throw new BuildException("Name the engine version to use.");

        var code = CodeName(name);
        var files = Files(name, code, project.Engine, project.Style);
        try
        {
            foreach (var (path, text) in files)
            {
                var full = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text.ReplaceLineEndings("\n"));
            }
            Directory.CreateDirectory(Path.Combine(folder, "Assets", "Scenes"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BuildException($"The project couldn't be written to {folder}: {e.Message}");
        }
        return GameProject.Open(Path.Combine(folder, code + ".csproj"));
    }

    /// <summary>The project's files: path in the folder, and contents.</summary>
    internal static List<(string Path, string Text)> Files(string name, string code, EngineSource engine, GameStyle style = GameStyle.SideView)
    {
        var settings = new GameSettings { Name = name, StartScene = "Scenes/Main.scene", Style = style };
        var files = new List<(string, string)>
        {
            ($"{code}.csproj", Csproj(engine)),
            ("Program.cs", Program(code)),
            ($"{code}Game.cs", GameClass(name, code)),
            ("Assets/" + GameSettings.FileName, settings.ToJson()),
            ("Assets/Scripts/Bob.cs", Script(code)),
            (".gitignore", GitIgnore),
            (".vscode/launch.json", Launch(code)),
            (".vscode/tasks.json", Tasks),
            ("README.md", Readme(name, engine)),
        };
        if (engine is EngineSource.Packages) files.Add(("nuget.config", NuGetConfig));
        var g = style.Gravity();
        if (g != new System.Numerics.Vector3(0, -9.81f, 0)) // the physics default
            files.Add(("Assets/Physics.json", $"{{\n  \"gravity\": [{F(g.X)}, {F(g.Y)}, {F(g.Z)}]\n}}\n"));
        return files;
    }

    static string F(float v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static string Xml(string text) => SecurityElement.Escape(text);

    static string Csproj(EngineSource engine) => engine switch
    {
        EngineSource.Folder folder => $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <!-- The engine's source folder. Change it if the engine moves, or set EphirPath in the environment. -->
                <EphirPath Condition="'$(EphirPath)' == ''">{Xml(Path.GetFullPath(folder.Path))}</EphirPath>
              </PropertyGroup>
              <!-- The engine, the editor (left out of built games) and the Assets folder. -->
              <Import Project="$(EphirPath)/src/Ephir.Game.targets" />
            </Project>

            """,
        EngineSource.Packages packages => $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <!-- Change it to move the game to another engine version. -->
                <EphirVersion>{Xml(packages.Version)}</EphirVersion>
              </PropertyGroup>
              <ItemGroup>
                <!-- The engine and its build settings, and the editor, which `ephir build` leaves out of the game. -->
                <PackageReference Include="Ephir.Game" Version="$(EphirVersion)" />
                <PackageReference Include="Ephir.Editor" Version="$(EphirVersion)" Condition="'$(EphirEditor)' != 'false'" />
              </ItemGroup>
            </Project>

            """,
        _ => throw new ArgumentOutOfRangeException(nameof(engine)),
    };

    static string Program(string code) => $$"""
        using {{code}};

        using var game = new {{code}}Game();
        #if EPHIR_EDITOR
        // The editor wraps the game by default; run with --no-editor for the bare game. A built game has no editor.
        if (!args.Contains("--no-editor")) game.Overlay = new Ephir.Editor.EditorOverlay();
        #endif
        game.Run();

        """;

    static string GameClass(string name, string code) => $$"""
        using System.Numerics;
        using Ephir;
        using Ephir.Scenes;
        using Ephir.Scenes.Components;

        namespace {{code}};

        /// <summary>
        /// The game. It starts with the scene in Assets/Game.json (Scenes/Main.scene). When that file doesn't exist yet,
        /// <see cref="BuildDefaultScene"/> makes it; from then on edit the scene in the editor. Behavior goes in
        /// components: the scripts in Assets/Scripts reload in the editor as you save them.
        /// </summary>
        public sealed class {{code}}Game : SceneGame
        {
            protected override void BuildDefaultScene(Scene scene)
            {
                base.BuildDefaultScene(scene); // a camera for the style in Assets/Game.json ("side", "top", "iso" or "3d")
                if (scene.MainCamera is { Projection: Ephir.Graphics.CameraProjection.Orthographic } camera) camera.OrthoSize = 6;

                var hello = scene.CreateEntity("Hello");
                var text = hello.AddComponent<TextRenderer>();
                text.Text = "{{name.Replace("\\", "\\\\").Replace("\"", "\\\"")}}";
                text.Size = 1f;
                text.Pivot = new Vector2(0.5f, 0.5f);
                hello.AddComponent<Bob>();
            }
        }

        """;

    static string Script(string code) => $$"""
        using System.Numerics;
        using Ephir;
        using Ephir.Scenes;

        namespace {{code}};

        /// <summary>
        /// Moves its entity gently up and down. A script: edit it while the editor runs and it reloads when you save.
        /// Public fields show in the Inspector.
        /// </summary>
        [ComponentMenu("{{code}}/Bob")]
        public sealed class Bob : Component
        {
            [Range(0f, 2f)] public float Height = 0.25f;
            [Range(0.1f, 5f)] public float Speed = 1.5f;

            Vector3 _start;
            float _time;

            protected override void Start() => _start = Transform.LocalPosition;

            protected override void Update(GameTime time)
            {
                _time += time.DeltaTime;
                Transform.LocalPosition = _start + new Vector3(0, MathF.Sin(_time * Speed * MathF.Tau) * Height, 0);
            }
        }

        """;

    const string GitIgnore = """
        bin/
        obj/
        # Games built with `ephir build` or the editor's Build panel.
        Builds/
        Screenshots/
        # Imported assets the editor caches; made again when missing. Keep the .meta files next to assets: they hold ids.
        .ephir/
        .vs/
        .idea/
        *.user

        """;

    static string Launch(string code) => $$"""
        {
          // The dll is started through dotnet, so the same settings work on Windows, Linux and macOS.
          "version": "0.2.0",
          "configurations": [
            {
              "name": "Editor",
              "type": "coreclr",
              "request": "launch",
              "preLaunchTask": "build",
              "program": "${workspaceFolder}/bin/Debug/net10.0/{{code}}.dll",
              "args": [],
              "cwd": "${workspaceFolder}",
              "console": "internalConsole"
            },
            {
              "name": "Game without the editor",
              "type": "coreclr",
              "request": "launch",
              "preLaunchTask": "build",
              "program": "${workspaceFolder}/bin/Debug/net10.0/{{code}}.dll",
              "args": ["--no-editor"],
              "cwd": "${workspaceFolder}",
              "console": "internalConsole"
            }
          ]
        }

        """;

    const string Tasks = """
        {
          "version": "2.0.0",
          "tasks": [
            {
              "label": "build",
              "command": "dotnet",
              "type": "process",
              "args": ["build", "${workspaceFolder}", "/property:GenerateFullPaths=true", "/consoleloggerparameters:NoSummary"],
              "problemMatcher": "$msCompile",
              "group": { "kind": "build", "isDefault": true }
            }
          ]
        }

        """;

    /// <summary>The local feed comes first; nuget.org stays for the engine's own dependencies.</summary>
    static string NuGetConfig => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <!-- `dotnet pack` in the engine's folder puts its packages here. -->
            <add key="ephir-local" value="{Xml(Engine.PackageFeed)}" />
          </packageSources>
        </configuration>

        """;

    static string Readme(string name, EngineSource engine) => $"""
        # {name}

        A game made with the Ephir engine.

        - `dotnet run` opens it in the editor; `dotnet run -- --no-editor` plays it without.
        - `ephir build` (or the editor's Build panel) makes a folder players can run, in `Builds/`.
        - Assets live in `Assets/`, scripts in `Assets/Scripts`; the name, start scene and window are in `Assets/Game.json`
          (editor: Settings › Project).

        {(engine is EngineSource.Folder f
            ? $"The engine comes from its source folder, `{f.Path}` (`EphirPath` in the .csproj)."
            : "The engine comes from its NuGet packages (`EphirVersion` in the .csproj). Locally they are found in "
              + $"`{Engine.PackageFeed}` (see nuget.config); run `dotnet pack -c Release` in the engine's folder to put them there.")}

        """;
}
