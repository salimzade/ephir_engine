using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public sealed class Spawner : Component
{
    public Prefab? Enemy;
}

/// <summary>Prefabs use a shared cache and the asset folder, so these run apart from other scene tests.</summary>
[Collection("ComponentTypes")]
public sealed class PrefabTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-prefabs-").FullName;
    readonly string _previousRoot = Assets.Root;
    const string Path = "Prefabs/Enemy.prefab";

    public PrefabTests()
    {
        Assets.Root = _root;
        Prefabs.Forget();
    }

    public void Dispose()
    {
        Prefabs.Forget();
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>An "Enemy" with a script whose Target points at its own "Eyes" child, saved as a prefab.</summary>
    static (Scene Scene, Entity Enemy) MakeEnemyPrefab()
    {
        var scene = new Scene("Level");
        var enemy = scene.CreateEntity("Enemy");
        enemy.Transform.LocalPosition = new Vector3(7, 0, 7);
        var script = enemy.AddComponent<TestScript>();
        script.Speed = 4;
        var eyes = scene.CreateEntity("Eyes", enemy);
        eyes.Transform.LocalPosition = new Vector3(0, 1, 0);
        script.Target = eyes;
        Prefabs.Create(enemy, Path);
        return (scene, enemy);
    }

    static TestScript Script(Entity e) => e.GetComponent<TestScript>()!;

    [Fact]
    public void Creating_a_prefab_links_the_entity_and_writes_a_file_around_the_origin()
    {
        var (_, enemy) = MakeEnemyPrefab();
        Assert.True(enemy.IsPrefabRoot);
        Assert.Equal(enemy, enemy.Children[0].PrefabRoot);
        Assert.True(File.Exists(Assets.Path(Path)));

        var data = Prefabs.Get(Path)!;
        Assert.Equal("Enemy", data.Name);
        Assert.Equal(enemy.Id, data.RootId);
        Assert.Contains("\"LocalPosition\": [0, 0, 0]", File.ReadAllText(Assets.Path(Path)));
        Assert.Empty(Prefabs.Overrides(enemy, data)); // the root's placement is never an override
    }

    [Fact]
    public void Instances_get_new_ids_and_their_own_internal_references()
    {
        var (scene, _) = MakeEnemyPrefab();
        var a = scene.Instantiate(new Prefab(Path), new Vector3(1, 0, 2));
        var b = scene.Instantiate(new Prefab(Path), new Vector3(5, 0, 5));

        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(new Vector3(1, 0, 2), a.Transform.Position);
        Assert.Equal(4, Script(a).Speed);
        Assert.Same(a.Children[0], Script(a).Target);
        Assert.Same(b.Children[0], Script(b).Target);
        Assert.Equal(a.Children[0].PrefabSource, b.Children[0].PrefabSource);
    }

    [Fact]
    public void Applying_one_instance_updates_the_others_but_keeps_their_overrides()
    {
        var (scene, original) = MakeEnemyPrefab();
        var other = scene.Instantiate(new Prefab(Path), new Vector3(3, 0, 0));
        Script(other).Lives = 9; // override on the other instance

        Script(original).Speed = 10;
        Script(original).Lives = 1;
        scene.CreateEntity("Hat", original); // new child
        original.Children[0].Name = "Big Eyes";
        Prefabs.Apply(original);

        Assert.Equal(10, Script(other).Speed);
        Assert.Equal(9, Script(other).Lives); // kept
        Assert.Equal(["Big Eyes", "Hat"], other.Children.Select(c => c.Name));
        Assert.Equal(new Vector3(3, 0, 0), other.Transform.Position);
        Assert.Equal(["Big Eyes", "Hat"], Prefabs.Get(Path)!.Nodes.Skip(1).Select(n => n.Name));
    }

    [Fact]
    public void Scenes_save_overrides_and_catch_up_with_a_changed_prefab_when_loaded()
    {
        var (scene, _) = MakeEnemyPrefab();
        var instance = scene.Instantiate(new Prefab(Path), new Vector3(2, 0, 9));
        Script(instance).Mood = Mood.Angry; // override
        var json = SceneSerializer.ToJson(scene);
        Assert.Contains("TestScript/Mood", json);

        // Someone edits the prefab while the scene is closed: new speed, new child, and the Mood default changes too.
        var editor = new Scene();
        var root = Prefabs.Instantiate(editor, Path, null, Vector3.Zero);
        Script(root).Speed = 6;
        Script(root).Mood = Mood.Calm;
        editor.CreateEntity("Shield", root);
        Prefabs.Save(root, Path);
        Prefabs.Forget();

        var loaded = SceneSerializer.FromJson(json);
        var again = loaded.FindById(instance.Id)!;
        Assert.Equal(6, Script(again).Speed);
        Assert.Equal(Mood.Angry, Script(again).Mood);
        Assert.Contains(again.Children, c => c.Name == "Shield");
        Assert.Equal(new Vector3(2, 0, 9), again.Transform.Position);
        Assert.Same(again.Children.First(c => c.Name == "Eyes"), Script(again).Target);
    }

    [Fact]
    public void Deleted_children_and_added_or_removed_components_stay_that_way()
    {
        var (scene, _) = MakeEnemyPrefab();
        var instance = scene.Instantiate(new Prefab(Path));
        scene.Destroy(instance.Children[0]);
        instance.AddComponent<SpriteRenderer>();
        var data = Prefabs.Get(Path)!;
        var overrides = Prefabs.Overrides(instance, data);
        Assert.Contains(overrides, o => o.EndsWith("/deleted"));
        Assert.Contains(overrides, o => o.EndsWith("SpriteRenderer/+"));

        Prefabs.Sync(instance, overrides, data, wake: true);
        Assert.Empty(instance.Children);
        Assert.NotNull(instance.GetComponent<SpriteRenderer>());
        Assert.Null(Script(instance).Target); // its target was deleted

        instance.RemoveComponent(Script(instance));
        overrides = Prefabs.Overrides(instance, data);
        Assert.Contains(overrides, o => o.EndsWith("TestScript/-"));
        Prefabs.Sync(instance, overrides, data, wake: true);
        Assert.Null(instance.GetComponent<TestScript>());
    }

    [Fact]
    public void Revert_restores_the_prefab_and_unpack_breaks_the_link()
    {
        var (scene, _) = MakeEnemyPrefab();
        var instance = scene.Instantiate(new Prefab(Path));
        Script(instance).Speed = 99;
        scene.CreateEntity("Added", instance);
        var speed = Members.Of(typeof(TestScript)).Single(m => m.Name == "Speed");
        Assert.True(Prefabs.IsOverridden(Script(instance), speed));

        Prefabs.Revert(instance);
        Assert.Equal(4, Script(instance).Speed);
        Assert.Equal(["Eyes"], instance.Children.Select(c => c.Name));
        Assert.False(Prefabs.IsOverridden(Script(instance), speed));

        Prefabs.Unpack(instance);
        Assert.False(instance.IsPrefabRoot);
        Assert.Null(instance.Children[0].PrefabRoot);
        var json = SceneSerializer.SerializeEntities([instance]).ToJsonString();
        Assert.DoesNotContain("\"prefab\"", json);
        Assert.DoesNotContain("\"source\"", json);
    }

    [Fact]
    public void Duplicating_an_instance_keeps_the_link()
    {
        var (scene, _) = MakeEnemyPrefab();
        var instance = scene.Instantiate(new Prefab(Path));
        Script(instance).Lives = 2;
        var copy = scene.Instantiate(instance);
        Assert.Equal(Path, copy.PrefabPath);
        Assert.Equal(2, Script(copy).Lives);
        Assert.Same(copy.Children[0], Script(copy).Target);
    }

    [Fact]
    public void Scripts_can_hold_prefab_references_and_spawn_them()
    {
        var (scene, _) = MakeEnemyPrefab();
        var spawner = scene.CreateEntity("Spawner").AddComponent<Spawner>();
        spawner.Enemy = new Prefab(Path);

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene));
        var prefab = loaded.Find("Spawner")!.GetComponent<Spawner>()!.Enemy!;
        Assert.Equal(Path, prefab.Path);
        Assert.Equal("Enemy", prefab.Name);

        var spawned = loaded.Instantiate(prefab, new Vector3(4, 0, 4));
        Assert.Equal(Path, spawned.PrefabPath);
        Assert.Equal(4, Script(spawned).Speed);
    }
}
