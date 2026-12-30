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

    // ---------------------------------------------------------------- nested prefabs and variants

    const string Camp = "Prefabs/Camp.prefab", Boss = "Prefabs/Boss.prefab";

    /// <summary>A "Camp" prefab with two enemies inside, the second one faster.</summary>
    static (Scene Scene, Entity Camp) MakeCamp()
    {
        MakeEnemyPrefab();
        var scene = new Scene("Camp level");
        var camp = scene.CreateEntity("Camp");
        scene.Instantiate(new Prefab(Path), new Vector3(1, 0, 0), camp);
        var fast = scene.Instantiate(new Prefab(Path), new Vector3(2, 0, 0), camp);
        Script(fast).Speed = 20;
        Prefabs.Create(camp, Camp);
        return (scene, camp);
    }

    /// <summary>Changes the enemy prefab the way the editor's prefab mode does: speed, lives and a new child.</summary>
    static void EditEnemy(float speed, int lives, string? child = null)
    {
        var scene = new Scene();
        var root = SceneSerializer.DeserializeEntities(scene, (System.Text.Json.Nodes.JsonArray)Prefabs.Get(Path)!.Entities.DeepClone(), null, newIds: false)[0];
        (Script(root).Speed, Script(root).Lives) = (speed, lives);
        if (child is not null) scene.CreateEntity(child, root);
        Prefabs.Save(root, Path);
    }

    [Fact]
    public void A_prefab_keeps_the_prefabs_inside_it_linked()
    {
        var (scene, camp) = MakeCamp();
        Assert.Contains("\"prefab\": \"Prefabs/Enemy.prefab\"", File.ReadAllText(Assets.Path(Camp)));
        Assert.Empty(Prefabs.Overrides(camp, Prefabs.Get(Camp)!));
        Assert.All(camp.Children, c => Assert.Same(camp, c.PrefabRoot)); // one instance now
        Assert.Equal(Path, Prefabs.PathOf(camp.Children[0]));
        var json = SceneSerializer.ToJson(scene);

        EditEnemy(speed: 7, lives: 3, child: "Hat");
        var fresh = scene.Instantiate(new Prefab(Camp));
        var loaded = SceneSerializer.FromJson(json).Roots[0]; // a scene saved before the change catches up
        foreach (var c in new[] { fresh, loaded })
        {
            Assert.Equal(7, Script(c.Children[0]).Speed);
            Assert.Equal(20, Script(c.Children[1]).Speed); // overridden inside the camp prefab
            Assert.Equal(3, Script(c.Children[1]).Lives);
            Assert.Equal(new Vector3(2, 0, 0), c.Children[1].Transform.LocalPosition);
            Assert.Equal(["Eyes", "Hat"], c.Children[1].Children.Select(x => x.Name));
            Assert.Same(c.Children[1].Children[0], Script(c.Children[1]).Target);
            Assert.Empty(Prefabs.Overrides(c, Prefabs.Get(Camp)!));
        }
    }

    [Fact]
    public void Overrides_on_an_entity_that_only_exists_in_the_inner_prefab_survive()
    {
        var (scene, _) = MakeCamp();
        EditEnemy(4, 3, child: "Hat"); // the camp's file doesn't know about the hat
        var camp = scene.Instantiate(new Prefab(Camp));
        camp.Children[0].Children[1].Name = "Red Hat";
        var json = SceneSerializer.ToJson(scene);
        Prefabs.Forget();
        var again = SceneSerializer.FromJson(json).FindById(camp.Id)!;
        Assert.Equal("Red Hat", again.Children[0].Children[1].Name);
        Assert.Equal("Hat", again.Children[1].Children[1].Name);
    }

    [Fact]
    public void Applying_an_inner_prefab_updates_the_instances_around_it()
    {
        var (scene, camp) = MakeCamp();
        Script(camp.Children[0]).Lives = 50; // this camp's own change
        var enemy = scene.Instantiate(new Prefab(Path));
        (Script(enemy).Speed, Script(enemy).Lives) = (9, 6);
        Prefabs.Apply(enemy);
        Assert.Equal((9, 50), (Script(camp.Children[0]).Speed, Script(camp.Children[0]).Lives));
        Assert.Equal((20, 6), (Script(camp.Children[1]).Speed, Script(camp.Children[1]).Lives));
    }

    [Fact]
    public void Applying_a_camp_keeps_its_enemies_linked_and_takes_in_new_ones()
    {
        var (scene, camp) = MakeCamp();
        var other = scene.Instantiate(new Prefab(Camp));
        Script(camp.Children[0]).Lives = 8;
        scene.Instantiate(new Prefab(Path), new Vector3(3, 0, 0), camp);
        Prefabs.Apply(camp);
        Assert.Equal(3, other.Children.Count);
        Assert.Equal(8, Script(other.Children[0]).Lives);
        Assert.Equal(3, Prefabs.Get(Camp)!.Nodes.Count(n => n.Prefab == Path));
        Assert.Empty(Prefabs.Overrides(camp, Prefabs.Get(Camp)!));

        EditEnemy(speed: 11, lives: 2);
        var fresh = scene.Instantiate(new Prefab(Camp));
        Assert.Equal([11f, 20f, 11f], fresh.Children.Select(c => Script(c).Speed));
        Assert.Equal([8, 2, 2], fresh.Children.Select(c => Script(c).Lives));
    }

    [Fact]
    public void Unpacking_leaves_the_inner_prefabs_as_instances()
    {
        var (_, camp) = MakeCamp();
        Prefabs.Unpack(camp);
        Assert.Null(camp.PrefabRoot);
        Assert.All(camp.Children, c => Assert.Equal(Path, c.PrefabPath));
        Assert.Same(camp.Children[1], camp.Children[1].Children[0].PrefabRoot);
        Assert.Single(Prefabs.Overrides(camp.Children[1], Prefabs.Get(Path)!)); // its speed
    }

    [Fact]
    public void A_variant_follows_its_base_except_for_its_own_changes()
    {
        var (scene, _) = MakeEnemyPrefab();
        var boss = scene.Instantiate(new Prefab(Path));
        Script(boss).Lives = 100;
        scene.CreateEntity("Crown", boss);
        Prefabs.Create(boss, Boss);
        Assert.Equal(Boss, boss.PrefabPath);
        Assert.Equal(Path, Prefabs.Get(Boss)!.Base);
        Assert.Empty(Prefabs.Overrides(boss, Prefabs.Get(Boss)!));

        EditEnemy(speed: 12, lives: 5, child: "Hat");
        var fresh = scene.Instantiate(new Prefab(Boss));
        Assert.Equal((12, 100), (Script(fresh).Speed, Script(fresh).Lives));
        Assert.Equal(["Crown", "Eyes", "Hat"], fresh.Children.Select(c => c.Name).Order());

        // Applying a boss writes to the variant and leaves the base alone.
        Script(fresh).Lives = 200;
        Prefabs.Apply(fresh);
        Assert.Equal(5, Script(scene.Instantiate(new Prefab(Path))).Lives);
        Assert.Equal(Path, Prefabs.Get(Boss)!.Base);
        Prefabs.Forget();
        Assert.Equal((12, 200), (Script(scene.Instantiate(new Prefab(Boss))).Speed, Script(scene.Instantiate(new Prefab(Boss))).Lives));
    }

    [Fact]
    public void A_variant_can_be_made_from_the_file_alone()
    {
        MakeEnemyPrefab();
        Prefabs.CreateVariant(Path, Boss);
        var data = Prefabs.Get(Boss)!;
        Assert.Equal(("Boss", Path), (data.Name, data.Base));
        EditEnemy(speed: 30, lives: 1);
        Assert.Equal(30, Script(new Scene().Instantiate(new Prefab(Boss))).Speed);
    }

    [Fact]
    public void A_prefab_cannot_contain_itself()
    {
        var (scene, _) = MakeCamp();
        var enemy = scene.Instantiate(new Prefab(Path));
        scene.Instantiate(new Prefab(Camp), default, enemy); // a camp in an enemy that is in the camp
        var before = File.ReadAllText(Assets.Path(Path));
        Assert.Throws<InvalidOperationException>(() => Prefabs.Apply(enemy));
        Assert.Equal(before, File.ReadAllText(Assets.Path(Path)));
        Assert.True(Prefabs.Contains(Camp, Path));
        Assert.False(Prefabs.Contains(Path, Camp));

        // A file edited by hand into a loop is reported, not followed forever.
        File.WriteAllText(Assets.Path(Camp), File.ReadAllText(Assets.Path(Camp)).Replace(Path, Camp));
        Prefabs.Forget();
        Assert.Null(Prefabs.Get(Camp));
    }

    [Fact]
    public void A_missing_inner_prefab_keeps_what_was_saved()
    {
        MakeCamp();
        File.Delete(Assets.Path(Path));
        Prefabs.Forget();
        var scene = new Scene();
        var camp = scene.Instantiate(new Prefab(Camp));
        Assert.Equal(20, Script(camp.Children[1]).Speed);
        Prefabs.Apply(camp);
        Assert.Contains("TestScript/Speed", File.ReadAllText(Assets.Path(Camp))); // the override isn't forgotten
    }
}
