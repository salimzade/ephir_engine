using Ephir.Editor.Scripting;
using Ephir.Scenes;

namespace Ephir.Tests;

/// <summary>Hot reload swaps a shared type registry, so these tests don't run in parallel with scene tests.</summary>
[Collection("ComponentTypes")]
public sealed class ScriptTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("ephir-scripts-").FullName;

    public void Dispose()
    {
        ComponentTypes.UseScriptAssembly(null);
        Directory.Delete(_folder, recursive: true);
    }

    ScriptBuild Compile(string source)
    {
        File.WriteAllText(Path.Combine(_folder, "Script.cs"), source);
        var compiler = new ScriptCompiler(_folder, _folder);
        compiler.PrepareReferences();
        return compiler.Compile();
    }

    [Fact]
    public void Reloaded_scripts_see_the_same_symbols_as_the_game()
    {
        var build = Compile("""
            #if !EPHIR_EDITOR || !DEBUG || !NET10_0_OR_GREATER
            #error a symbol is missing
            #endif
            public sealed class Fine { }
            """);
        Assert.True(build.Success);
    }

    [Fact]
    public void A_reloaded_script_replaces_the_built_in_type_and_keeps_saved_values()
    {
        var scene = new Scene();
        var script = scene.CreateEntity("Hero").AddComponent<TestScript>();
        script.Speed = 9;
        script.Mood = Mood.Angry;
        var json = SceneSerializer.ToJson(scene);

        // The same class, edited: one new field and different Update logic.
        var build = Compile("""
            namespace Ephir.Tests;
            public sealed class TestScript : Component
            {
                public float Speed = 2.5f;
                public Mood Mood;
                public int Extra = 5;
                public int Updates;
                protected override void Update(GameTime time) => Updates += 10;
            }
            """);
        Assert.True(build.Success, string.Join("\n", build.Messages));
        Assert.EndsWith("Script.cs", build.Sources["Ephir.Tests.TestScript"]);

        var (assembly, context) = ScriptCompiler.Load(build, 1);
        ComponentTypes.UseScriptAssembly(assembly);
        var reloaded = SceneSerializer.FromJson(json);
        var c = reloaded.Find("Hero")!.Components[1];

        Assert.Same(assembly, c.GetType().Assembly);
        Assert.True(ComponentTypes.IsScript(c.GetType()));
        Assert.Single(ComponentTypes.All, t => t.FullName == "Ephir.Tests.TestScript");
        Assert.Equal(9f, Members.Of(c.GetType()).Single(m => m.Name == "Speed").GetValue(c));
        Assert.Equal(Mood.Angry, Members.Of(c.GetType()).Single(m => m.Name == "Mood").GetValue(c));
        Assert.Equal(5, Members.Of(c.GetType()).Single(m => m.Name == "Extra").GetValue(c));

        reloaded.IsPlaying = true;
        reloaded.Update(new GameTime(1f / 60f, 0, 0, 60));
        Assert.Equal(10, Members.Of(c.GetType()).Single(m => m.Name == "Updates").GetValue(c));

        ComponentTypes.UseScriptAssembly(null);
        context.Unload();
        Assert.Same(typeof(TestScript), ComponentTypes.Find("Ephir.Tests.TestScript"));
    }

    [Fact]
    public void Compile_errors_point_at_the_file_and_line()
    {
        var build = Compile("""
            namespace Game;
            public sealed class Broken : Component
            {
                public float Speed = 1f
            }
            """);
        Assert.False(build.Success);
        var error = Assert.Single(build.Messages, m => m.IsError);
        Assert.Equal("Script.cs", error.File);
        Assert.Equal(4, error.Line);
        Assert.Equal("CS1002", error.Id);
    }
}
