using System.Diagnostics;
using System.Numerics;
using Ephir.Build;
using Ephir.Cli;

namespace Ephir.Tests;

/// <summary>Projects outside the engine: `ephir new`, the template, the Project Hub's list and opening a project.</summary>
[Collection("ComponentTypes")] // reading a project's settings changes Assets.Root
public sealed class ProjectTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-projects-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    static string EngineFolder => Engine.SourceFolder ?? throw new InvalidOperationException("The tests run from the engine's folder.");

    [Theory]
    [InlineData("Castle Keeper", "CastleKeeper")]
    [InlineData("castle keeper 2", "CastleKeeper2")]
    [InlineData("my-game_v1", "MyGameV1")]
    [InlineData("3 Kingdoms", "Game3Kingdoms")]
    [InlineData("Ферма Farm", "Farm")]
    public void CodeNamesAreMadeFromTheName(string name, string code) => Assert.Equal(code, ProjectTemplate.CodeName(name));

    [Fact]
    public void BadNamesAreRefused()
    {
        Assert.Null(ProjectTemplate.CheckName("Castle Keeper"));
        foreach (var bad in new[] { "", "   ", "a/b", "what?", "Ферма", "123", new string('x', 65) })
            Assert.NotNull(ProjectTemplate.CheckName(bad));
    }

    [Fact]
    public void ANewProjectWithTheEngineFolderIsAGame()
    {
        var folder = Path.Combine(_root, "Keeper");
        var project = ProjectTemplate.Create(new NewProject { Name = "Castle Keeper", Folder = folder, Engine = new EngineSource.Folder(EngineFolder) });

        Assert.Equal(Path.Combine(folder, "CastleKeeper.csproj"), project.File);
        Assert.Equal("CastleKeeper", project.CodeName);
        foreach (var file in new[] { "Program.cs", "CastleKeeperGame.cs", "Assets/Game.json", "Assets/Scripts/Bob.cs", ".gitignore", ".vscode/launch.json", "README.md" })
            Assert.True(File.Exists(Path.Combine(folder, file)), file);
        Assert.True(Directory.Exists(Path.Combine(folder, "Assets", "Scenes")));
        Assert.False(File.Exists(Path.Combine(folder, "nuget.config")));

        var csproj = File.ReadAllText(project.File);
        Assert.Contains($"<EphirPath Condition=\"'$(EphirPath)' == ''\">{EngineFolder}</EphirPath>", csproj);
        Assert.Contains("""<Import Project="$(EphirPath)/src/Ephir.Game.targets" />""", csproj);
        var settings = project.ReadSettings();
        Assert.Equal("Castle Keeper", settings.Name);
        Assert.Equal("Scenes/Main.scene", settings.StartScene);
        Assert.Equal(GameStyle.SideView, settings.Style);
        Assert.False(File.Exists(Path.Combine(folder, "Assets/Physics.json"))); // gravity stays the default
        Assert.Contains("class CastleKeeperGame : SceneGame", File.ReadAllText(Path.Combine(folder, "CastleKeeperGame.cs")));
        Assert.Contains("namespace CastleKeeper;", File.ReadAllText(Path.Combine(folder, "Assets/Scripts/Bob.cs")));
    }

    [Fact]
    public void ANewProjectWithPackagesReferencesThem()
    {
        var folder = Path.Combine(_root, "Pkg");
        var project = ProjectTemplate.Create(new NewProject { Name = "Pkg", Folder = folder, Engine = new EngineSource.Packages("1.2.3") });
        var csproj = File.ReadAllText(project.File);
        Assert.Contains("<EphirVersion>1.2.3</EphirVersion>", csproj);
        Assert.Contains("""<PackageReference Include="Ephir.Game" Version="$(EphirVersion)" />""", csproj);
        // `ephir build` sets EphirEditor=false: the editor isn't referenced then.
        Assert.Contains("""<PackageReference Include="Ephir.Editor" Version="$(EphirVersion)" Condition="'$(EphirEditor)' != 'false'" />""", csproj);
        Assert.DoesNotContain("Import", csproj);
        Assert.Contains(Engine.PackageFeed, File.ReadAllText(Path.Combine(folder, "nuget.config")));
    }

    [Fact]
    public void TheNameIsShownAsWritten()
    {
        var folder = Path.Combine(_root, "Q");
        ProjectTemplate.Create(new NewProject { Name = "Bob's Café & Co", Folder = folder, Engine = new EngineSource.Folder(EngineFolder) });
        Assert.Contains("""text.Text = "Bob's Café & Co";""", File.ReadAllText(Path.Combine(folder, "BobSCafCoGame.cs")));
        Assert.Contains("Bob's Café & Co", File.ReadAllText(Path.Combine(folder, "Assets", "Game.json")));
    }

    [Fact]
    public void ProjectsAreNotMadeOverOtherFiles()
    {
        var folder = Path.Combine(_root, "Busy");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "mine");
        var e = Assert.Throws<BuildException>(() => ProjectTemplate.Create(new NewProject { Name = "Busy", Folder = folder, Engine = new EngineSource.Packages("1.0.0") }));
        Assert.Contains("already has files", e.Message);
        Assert.Equal(["notes.txt"], Directory.GetFiles(folder).Select(Path.GetFileName));

        Assert.Throws<BuildException>(() => ProjectTemplate.Create(new NewProject
            { Name = "Lost", Folder = Path.Combine(_root, "Lost"), Engine = new EngineSource.Folder(_root) }));
        Assert.False(Directory.Exists(Path.Combine(_root, "Lost")));
    }

    [Fact]
    public void AnEmptyFolderCanTakeAProject()
    {
        var folder = Path.Combine(_root, "Empty");
        Directory.CreateDirectory(folder);
        ProjectTemplate.Create(new NewProject { Name = "Empty", Folder = folder, Engine = new EngineSource.Packages("1.0.0") });
        Assert.True(File.Exists(Path.Combine(folder, "Empty.csproj")));
    }

    [Fact]
    public void TheProjectListRemembersTheLastOpenedFirst()
    {
        var file = Path.Combine(_root, "home", "projects.json");
        var a = ProjectTemplate.Create(new NewProject { Name = "Alpha", Folder = Path.Combine(_root, "A"), Engine = new EngineSource.Packages("1.0.0") });
        var b = ProjectTemplate.Create(new NewProject { Name = "Beta", Folder = Path.Combine(_root, "B"), Engine = new EngineSource.Packages("1.0.0") });

        var list = new ProjectList(file);
        Assert.Empty(list.Entries);
        list.Touch(a);
        list.Touch(b);
        Assert.Equal(["Beta", "Alpha"], new ProjectList(file).Entries.Select(e => e.Name));
        list.Touch(a);
        Assert.Equal(["Alpha", "Beta"], new ProjectList(file).Entries.Select(e => e.Name));
        Assert.All(list.Entries, e => Assert.True(e.Exists));

        Directory.Delete(b.Folder, recursive: true);
        Assert.False(new ProjectList(file).Entries[1].Exists); // kept, shown as missing
        list.Remove(b.File);
        Assert.Equal(["Alpha"], new ProjectList(file).Entries.Select(e => e.Name));
    }

    [Fact]
    public void ABrokenProjectListIsEmptyNotAnError()
    {
        var file = Path.Combine(_root, "projects.json");
        File.WriteAllText(file, "{ not json");
        Assert.Empty(new ProjectList(file).Entries);
    }

    [Fact]
    public void NewAndProjectsCommandsAreUnderstood()
    {
        var c = Command.Parse(["new", "Castle Keeper", "-o", "games/ck", "--package", "0.9.1"]);
        Assert.Equal(Verb.New, c.Verb);
        Assert.Equal("Castle Keeper", c.Name);
        Assert.Equal("games/ck", c.Output);
        Assert.Equal(new EngineSource.Packages("0.9.1"), c.Engine);

        Assert.Equal(new EngineSource.Packages(Engine.Version), Command.Parse(["new", "A", "--package"]).Engine);
        Assert.Equal(new EngineSource.Packages(Engine.Version), Command.Parse(["new", "--package", "A"]).Engine);
        Assert.Equal(new EngineSource.Folder(Path.GetFullPath("eng")), Command.Parse(["new", "A", "--engine", "eng"]).Engine);
        Assert.Null(Command.Parse(["new", "A"]).Engine);
        Assert.Equal(Verb.Projects, Command.Parse(["projects"]).Verb);
        foreach (var bad in new string[][] { ["new"], ["new", "a/b"], ["new", "A", "B"], ["new", "A", "--engine", "x", "--package"], ["new", "A", "-o"], ["projects", "x"] })
            Assert.Throws<BuildException>(() => Command.Parse(bad));
    }

    [Fact]
    public void AProjectStartsAsTheKindOfGameChosen()
    {
        var top = ProjectTemplate.Create(new NewProject { Name = "Tactics", Folder = Path.Combine(_root, "T"), Engine = new EngineSource.Folder(EngineFolder), Style = GameStyle.TopDown });
        Assert.Equal(GameStyle.TopDown, top.ReadSettings().Style);
        var physics = File.ReadAllText(Path.Combine(top.Folder, "Assets/Physics.json"));
        Assert.Equal(Vector3.Zero, Ephir.Physics.PhysicsSettings.Parse(physics).Gravity); // nothing falls in a top-down game

        Assert.Equal(GameStyle.ThreeD, Command.Parse(["new", "A", "--style", "3d"]).Style);
        Assert.Equal(GameStyle.Isometric, Command.Parse(["new", "A", "-s", "iso"]).Style);
        Assert.Equal(GameStyle.SideView, Command.Parse(["new", "A"]).Style);
        Assert.Throws<BuildException>(() => Command.Parse(["new", "A", "--style", "sideways"]));
        foreach (var style in GameStyles.All) Assert.Equal(style, GameStyles.Parse(style.Key()));
    }

    [Fact]
    public void TheEngineFindsItsSourceFolder()
    {
        Assert.NotNull(Engine.SourceFolder);
        Assert.True(Engine.IsSource(EngineFolder));
        Assert.Equal(EngineFolder, Engine.FindSource(Path.Combine(EngineFolder, "src", "Ephir.Build")));
        Assert.Null(Engine.FindSource(_root));
        Assert.Matches(@"^\d+\.\d+\.\d+", Engine.Version);
    }

    [BuildFact]
    public async Task ANewProjectCompilesAndErrorsAreReported()
    {
        var project = ProjectTemplate.Create(new NewProject { Name = "Compiles", Folder = Path.Combine(_root, "C"), Engine = new EngineSource.Folder(EngineFolder) });
        await ProjectRunner.Compile(project);
        Assert.True(File.Exists(Path.Combine(project.Folder, "bin", "Debug", "net10.0", "Compiles.dll")));

        var script = Path.Combine(project.Folder, "Assets", "Scripts", "Bob.cs");
        File.WriteAllText(script, File.ReadAllText(script).Replace("_time += time.DeltaTime;", "_time += nonsense;"));
        var e = await Assert.ThrowsAsync<BuildException>(() => ProjectRunner.Compile(project));
        Assert.Contains("nonsense", e.Message);
        Assert.Contains("error CS0103", e.Message);
    }
}
