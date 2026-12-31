using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Saving;
using Xunit;

namespace Ephir.Tests;

/// <summary>A component with state in saves.</summary>
public sealed class Counter : Component, ISaveable
{
    public int Value;
    public void OnSave(SaveData data) => data.Set("value", Value);
    public void OnLoad(SaveData data) => Value = data.Get("value", 0);
}

/// <summary>Points at another entity (to check references across scene changes).</summary>
public sealed class Pointer : Component
{
    public Entity? Target;
}

[Collection("ComponentTypes")] // changes Assets.Root
public class SceneManagementTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"ephir-scenes-{Guid.NewGuid():N}");
    readonly string _previousRoot = Assets.Root;

    public SceneManagementTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Scenes"));
        Assets.Root = _dir;
    }

    public void Dispose()
    {
        Assets.Root = _previousRoot;
        Directory.Delete(_dir, true);
    }

    /// <summary>Town: a persistent hero, a camera pointing at it, and a counter. Cave: its own hero copy, a pointer at it, a rock.</summary>
    void WriteScenes()
    {
        var town = new Scene("Town");
        var hero = town.CreateEntity("Hero");
        hero.AddComponent<Persistent>();
        hero.AddComponent<Counter>().Value = 1;
        town.CreateEntity("Sprite", hero);
        town.CreateEntity("Camera").AddComponent<Pointer>().Target = hero;
        town.CreateEntity("Chest").AddComponent<Counter>().Value = 10;
        SceneSerializer.Save(town, "Scenes/Town.scene");

        var cave = new Scene("Cave");
        var caveHero = cave.CreateEntity("Hero");
        caveHero.AddComponent<Persistent>();
        cave.CreateEntity("Sprite", caveHero);
        cave.CreateEntity("Torch").AddComponent<Pointer>().Target = caveHero;
        cave.CreateEntity("Rock");
        SceneSerializer.Save(cave, "Scenes/Cave.scene");
    }

    static void Pump(SceneManager manager)
    {
        for (int i = 0; i < 1000 && manager.IsChanging; i++)
        {
            manager.Update(0.1f);
            Thread.Sleep(1);
        }
        Assert.False(manager.IsChanging);
    }

    [Fact]
    public void ChangeKeepsPersistentEntitiesAndSkipsTheirCopies()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var manager = new SceneManager(() => scene) { FadeTime = 0.2f };
        var hero = scene.Find("Hero")!;
        hero.Transform.Position = new Vector3(4, 0, 2);
        Scene? loaded = null;

        manager.Change("Scenes/Cave.scene", s => loaded = s);
        Assert.True(manager.IsChanging);
        manager.Update(0.1f);
        Assert.InRange(manager.FadeAlpha, 0.4f, 0.6f);
        Pump(manager);

        Assert.Same(scene, loaded);
        Assert.Equal("Scenes/Cave.scene", scene.Path);
        Assert.Equal("Cave", scene.Name);
        Assert.Equal(0, manager.FadeAlpha);
        Assert.Null(scene.Find("Chest"));
        Assert.NotNull(scene.Find("Rock"));
        Assert.Single(scene.Roots, r => r.Name == "Hero");
        Assert.Same(hero, scene.Find("Hero"));
        Assert.False(hero.IsDestroyed);
        Assert.Equal(new Vector3(4, 0, 2), hero.Transform.Position);
        Assert.Single(hero.Children);
        // The cave's torch pointed at the cave's own hero copy: now at the hero that came along.
        Assert.Same(hero, scene.Find("Torch")!.GetComponent<Pointer>()!.Target);
    }

    [Fact]
    public void SceneStateIsKeptWhenComingBack()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var saves = new SaveGame(Path.Combine(_dir, "Saves"));
        var manager = new SceneManager(() => scene) { Saves = saves };
        scene.Find("Chest")!.GetComponent<Counter>()!.Value = 42;
        manager.ChangeNow("Scenes/Cave.scene");
        manager.ChangeNow("Scenes/Town.scene");
        Assert.Equal(42, scene.Find("Chest")!.GetComponent<Counter>()!.Value);

        manager.ChangeNow("Scenes/Town.scene", keepPersistent: false); // a fresh hero too
        Assert.Single(scene.Roots, r => r.Name == "Hero");
    }

    [Fact]
    public void SaveFilesRestoreProgressScenesAndPersistentEntities()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var saves = new SaveGame(Path.Combine(_dir, "Saves"));
        var manager = new SceneManager(() => scene) { Saves = saves, FadeTime = 0 };
        saves.Scenes = manager;
        saves.CurrentScene = () => scene;

        saves.Data.Set("coins", 7);
        saves.Data.Set("spawn", new Vector3(1, 2, 3));
        saves.Data.Set("names", new List<string> { "Mira", "Tobin" });
        scene.Find("Chest")!.GetComponent<Counter>()!.Value = 99;
        var hero = scene.Find("Hero")!;
        hero.GetComponent<Counter>()!.Value = 5;
        saves.Write();
        Assert.True(saves.Exists());
        Assert.Single(saves.Slots());
        Assert.Equal("Scenes/Town.scene", saves.Slots()[0].Scene);

        // Play on, then load: everything is back as saved.
        saves.Data.Set("coins", 0);
        scene.Find("Chest")!.GetComponent<Counter>()!.Value = 0;
        hero.GetComponent<Counter>()!.Value = 0;
        manager.ChangeNow("Scenes/Cave.scene");
        Assert.True(saves.Load());
        Pump(manager);
        Assert.Equal("Scenes/Town.scene", scene.Path);
        Assert.Equal(7, saves.Data.Get("coins", 0));
        Assert.Equal(new Vector3(1, 2, 3), saves.Data.Get<Vector3>("spawn"));
        Assert.Equal(["Mira", "Tobin"], saves.Data.Get<List<string>>("names")!);
        Assert.Equal(99, scene.Find("Chest")!.GetComponent<Counter>()!.Value);
        Assert.Equal(5, hero.GetComponent<Counter>()!.Value);

        Assert.False(saves.Load("missing"));
        saves.Delete();
        Assert.False(saves.Exists());
    }

    (Scene Scene, SaveGame Saves, SceneManager Manager, Counter Chest) SavedTown()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var saves = new SaveGame(Path.Combine(_dir, "Saves"));
        var manager = new SceneManager(() => scene) { Saves = saves, FadeTime = 0.3f };
        (saves.Scenes, saves.CurrentScene) = (manager, () => scene);
        var chest = scene.Find("Chest")!.GetComponent<Counter>()!;
        chest.Value = 42;
        saves.Data.Set("coins", 5);
        saves.Write("a");
        chest.Value = 7;
        saves.Data.Set("coins", 1);
        return (scene, saves, manager, chest);
    }

    [Fact]
    public void SavingWhileALoadedGameFadesInKeepsTheLoadedGame()
    {
        var (scene, saves, manager, _) = SavedTown();
        manager.ChangeNow("Scenes/Cave.scene");
        Assert.True(saves.Load("a"));
        manager.Update(0.1f);
        saves.Write("auto"); // an autosave in the middle of the fade
        saves.Write("auto");
        Pump(manager);
        Assert.Equal(42, scene.Find("Chest")!.GetComponent<Counter>()!.Value);

        Assert.Equal("Scenes/Town.scene", saves.Slots().Single(s => s.Name == "auto").Scene);
        scene.Find("Chest")!.GetComponent<Counter>()!.Value = 0;
        Assert.True(saves.Load("auto"));
        Pump(manager);
        Assert.Equal(42, scene.Find("Chest")!.GetComponent<Counter>()!.Value);
    }

    [Fact]
    public void ASaveWhoseSceneIsGoneLeavesTheGameAsItWas()
    {
        var (scene, saves, manager, chest) = SavedTown();
        var file = saves.PathOf("a");
        File.WriteAllText(file, File.ReadAllText(file).Replace("Scenes/Town.scene", "Scenes/Gone.scene"));
        Assert.True(saves.Load("a"));
        Pump(manager);
        Assert.Equal(1, saves.Data.Get("coins", 0));
        chest.Value = 99;
        saves.Write("b"); // this save has the scene's state again
        chest.Value = 0;
        Assert.True(saves.Load("b"));
        Pump(manager);
        Assert.Equal(99, scene.Find("Chest")!.GetComponent<Counter>()!.Value);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"scene\": 5}")]
    [InlineData("null")]
    [InlineData("{")]
    public void AFileThatIsNoSaveIsRefused(string text)
    {
        var (_, saves, _, _) = SavedTown();
        File.WriteAllText(saves.PathOf("bad"), text);
        Assert.False(saves.Load("bad"));
        Assert.Equal(1, saves.Data.Get("coins", 0));
    }

    [Fact]
    public void AnAdditiveLoadThatTheSceneChangeOvertookIsReported()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var manager = new SceneManager(() => scene);
        bool completed = false;
        var load = manager.LoadAdditive("Scenes/Cave.scene");
        load.Completed += _ => completed = true;
        manager.ChangeNow("Scenes/Cave.scene");
        Assert.True(completed && load.IsDone);
        Assert.NotNull(load.Error);
    }

    [Fact]
    public void NewGameForgetsSceneState()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var saves = new SaveGame(Path.Combine(_dir, "Saves"));
        var manager = new SceneManager(() => scene) { Saves = saves };
        scene.Find("Chest")!.GetComponent<Counter>()!.Value = 42;
        manager.ChangeNow("Scenes/Cave.scene");
        saves.New();
        saves.Data.Set("x", 1);
        manager.ChangeNow("Scenes/Town.scene");
        Assert.Equal(10, scene.Find("Chest")!.GetComponent<Counter>()!.Value);
        Assert.Equal(1, saves.Data.Get("x", 0));
    }

    [Fact]
    public void AdditiveLoadAddsAndRemovesEntities()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var manager = new SceneManager(() => scene);
        int before = scene.Roots.Count;
        var load = manager.LoadAdditive("Scenes/Cave.scene");
        for (int i = 0; i < 1000 && !load.IsDone; i++) { manager.Update(0.016f); Thread.Sleep(1); }
        Assert.True(load.IsDone);
        Assert.Null(load.Error);
        Assert.Equal(2, load.Roots.Count); // the torch and the rock; the cave's hero copy is skipped
        Assert.Equal(before + 2, scene.Roots.Count);
        Assert.Same(scene.Find("Hero"), scene.Find("Torch")!.GetComponent<Pointer>()!.Target);
        load.Unload();
        Assert.Equal(before, scene.Roots.Count);

        var missing = manager.LoadAdditive("Scenes/Nowhere.scene");
        for (int i = 0; i < 1000 && !missing.IsDone; i++) { manager.Update(0.016f); Thread.Sleep(1); }
        Assert.NotNull(missing.Error);
    }

    [Fact]
    public void MissingSceneLeavesTheCurrentOne()
    {
        WriteScenes();
        var scene = SceneSerializer.Load("Scenes/Town.scene");
        var manager = new SceneManager(() => scene) { FadeTime = 0.1f };
        manager.Change("Scenes/Nowhere.scene");
        Assert.False(manager.Change("Scenes/Cave.scene")); // one change at a time
        Pump(manager);
        Assert.Equal("Scenes/Town.scene", scene.Path);
        Assert.NotNull(scene.Find("Chest"));
    }

    [Fact]
    public void SettingsArePersisted()
    {
        Settings.Folder = Path.Combine(_dir, "Settings");
        Settings.Set("music", 0.25f);
        Settings.Set("name", "Ada");
        Settings.Flush();
        Settings.Reload();
        Assert.Equal(0.25f, Settings.Get("music", 1f));
        Assert.Equal("Ada", Settings.Get("name", ""));
        Assert.Equal(3, Settings.Get("missing", 3));
        Assert.Equal(1f, Settings.Get("name", 1f)); // wrong type: the fallback
    }
}
