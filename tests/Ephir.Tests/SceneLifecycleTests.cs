using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Tests;

/// <summary>Runs a script given by the test.</summary>
public sealed class Hook : Component
{
    [NotSerialized] public Action? OnUpdate, OnGone;
    [NotSerialized] public int Updates, Destroyed;

    protected internal override void Update(GameTime time)
    {
        Updates++;
        OnUpdate?.Invoke();
    }

    protected internal override void OnDestroy()
    {
        Destroyed++;
        OnGone?.Invoke();
    }
}

public class SceneLifecycleTests
{
    static readonly GameTime Frame = new(1 / 60f, 0, 0, 60);

    [Fact]
    public void An_entity_that_destroys_itself_while_being_destroyed_goes_once()
    {
        var scene = new Scene();
        var e = scene.CreateEntity("Bomb");
        var hook = e.AddComponent<Hook>();
        hook.OnGone = () => scene.Destroy(e);
        scene.Destroy(e);
        Assert.True(e.IsDestroyed);
        Assert.Equal(1, hook.Destroyed);
        Assert.Equal(0, scene.EntityCount);
    }

    [Fact]
    public void A_child_can_take_its_parent_and_siblings_with_it()
    {
        var scene = new Scene();
        var parent = scene.CreateEntity("Parent");
        var hooks = new[] { "A", "B", "C" }.Select(n => scene.CreateEntity(n, parent).AddComponent<Hook>()).ToArray();
        hooks[1].OnGone = () => scene.Destroy(parent);
        scene.Destroy(hooks[1].Entity);
        Assert.All(hooks, h => Assert.Equal(1, h.Destroyed));
        Assert.True(parent.IsDestroyed);
        Assert.Equal(0, scene.EntityCount);
        Assert.Empty(scene.All());
    }

    [Fact]
    public void A_component_removed_during_a_frame_is_not_updated_again()
    {
        var scene = new Scene { IsPlaying = true };
        var e = scene.CreateEntity("E");
        var first = e.AddComponent<Hook>();
        var second = e.AddComponent<Hook>();
        first.OnUpdate = () => e.RemoveComponent(second);
        scene.Update(Frame);
        Assert.Equal(1, second.Destroyed);
        Assert.Equal(0, second.Updates);
        scene.Destroy(e);
        Assert.Equal(1, second.Destroyed);
    }

    [Fact]
    public void Finding_components_follows_every_change_of_the_scene()
    {
        var scene = new Scene();
        Assert.Empty(scene.FindComponents<Hook>());
        var a = scene.CreateEntity("A");
        var hookA = a.AddComponent<Hook>();
        var hookB = scene.CreateEntity("B").AddComponent<Hook>();
        Assert.Equal([hookA, hookB], scene.FindComponents<Hook>());
        a.SetParent(hookB.Entity);
        Assert.Equal([hookB, hookA], scene.FindComponents<Hook>());
        a.RemoveComponent(hookA);
        Assert.Equal([hookB], scene.FindComponents<Hook>());
        scene.Destroy(hookB.Entity);
        Assert.Null(scene.FindComponent<Hook>());
    }

    [Fact]
    public void Entities_can_be_destroyed_while_walking_over_them()
    {
        var scene = new Scene();
        for (int i = 0; i < 10; i++) scene.CreateEntity("Child", scene.CreateEntity("Root")).AddComponent<Hook>();
        foreach (var hook in scene.FindComponents<Hook>()) scene.Destroy(hook.Entity.Parent!);
        Assert.Equal(0, scene.EntityCount);
    }

    [Fact]
    public void World_matrices_follow_every_ancestor()
    {
        var scene = new Scene();
        var root = scene.CreateEntity("Root");
        var middle = scene.CreateEntity("Middle", root);
        var leaf = scene.CreateEntity("Leaf", middle);
        leaf.Transform.LocalPosition = new Vector3(1, 0, 0);
        Assert.Equal(new Vector3(1, 0, 0), leaf.Transform.Position);

        root.Transform.LocalPosition = new Vector3(0, 5, 0);
        Assert.Equal(new Vector3(1, 5, 0), leaf.Transform.Position);
        middle.Transform.LocalScale = new Vector3(3);
        Assert.Equal(new Vector3(3, 5, 0), leaf.Transform.Position);
        root.Transform.LocalEulerAngles = new Vector3(0, 90, 0);
        Assert.True(Vector3.Distance(new Vector3(0, 5, -3), leaf.Transform.Position) < 1e-4f);

        leaf.SetParent(root, keepWorldPosition: false);
        Assert.True(Vector3.Distance(new Vector3(0, 5, -1), leaf.Transform.Position) < 1e-4f);
        leaf.SetParent(null, keepWorldPosition: false);
        Assert.Equal(new Vector3(1, 0, 0), leaf.Transform.Position);
        Assert.Equal(leaf.Transform.LocalMatrix, leaf.Transform.WorldMatrix);
    }

    [Fact]
    public void A_quiet_frame_allocates_nothing()
    {
        var scene = new Scene { IsPlaying = true };
        for (int i = 0; i < 200; i++) scene.CreateEntity("E").AddComponent<Hook>();
        void Run()
        {
            scene.FixedUpdate(1 / 60f);
            scene.Update(Frame);
        }
        for (int i = 0; i < 5; i++) Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Run();
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Assert.True(perFrame < 1024, $"{perFrame} bytes per frame"); // it was over 100 KB
    }
}
