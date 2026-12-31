using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Animation;

namespace Ephir.Tests;

/// <summary>Holds one of each kind of collection and reference.</summary>
public sealed class Squad : Component
{
    public List<string> Names = [];
    public Vector3[] Points = [];
    public List<Mood> Moods = [];
    public long Score;
    public Entity?[] Members = [];
    public Counter? Purse;
    public List<Counter?> Purses = [];
    public Component? Anything;
    public string Text = "";
}

[Collection("ComponentTypes")]
public sealed class MemberValueTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-members-").FullName;
    readonly string _previousRoot = Assets.Root;

    public MemberValueTests()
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

    static Squad Make(Scene scene, out Entity bank)
    {
        var root = scene.CreateEntity("Squad");
        bank = scene.CreateEntity("Bank", root);
        var first = bank.AddComponent<Counter>();
        var second = bank.AddComponent<Counter>();
        (first.Value, second.Value) = (1, 2);
        var squad = root.AddComponent<Squad>();
        squad.Names = ["Mira", "[1,2,3]"];
        squad.Points = [new(1, 2, 3), new(4, 5, 6)];
        squad.Moods = [Mood.Angry];
        squad.Score = long.MaxValue - 1;
        squad.Members = [bank, null, root];
        squad.Purse = second;
        squad.Purses = [second, null, first];
        squad.Anything = bank.Transform;
        squad.Text = "Press [1,2,3] or \"[4,5]\" \\ [ 6 ]";
        return squad;
    }

    static void Check(Squad copy)
    {
        var bank = copy.Entity.FindChild("Bank")!;
        var purses = bank.GetComponents<Counter>().ToArray();
        Assert.Equal(["Mira", "[1,2,3]"], copy.Names);
        Assert.Equal([new(1, 2, 3), new(4, 5, 6)], copy.Points);
        Assert.Equal([Mood.Angry], copy.Moods);
        Assert.Equal(long.MaxValue - 1, copy.Score);
        Assert.Equal([bank, null, copy.Entity], copy.Members);
        Assert.Same(purses[1], copy.Purse);
        Assert.Equal([purses[1], null, purses[0]], copy.Purses);
        Assert.Same(bank.Transform, copy.Anything);
        Assert.Equal("Press [1,2,3] or \"[4,5]\" \\ [ 6 ]", copy.Text);
    }

    [Fact]
    public void Lists_and_references_survive_saving()
    {
        var scene = new Scene();
        Make(scene, out _);
        Check(SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).FindComponent<Squad>()!);
    }

    [Fact]
    public void A_copy_refers_to_its_own_children()
    {
        var scene = new Scene();
        var copy = scene.Instantiate(Make(scene, out _).Entity).GetComponent<Squad>()!;
        Check(copy);
        Assert.NotSame(scene.FindComponent<Squad>(), copy);
    }

    [Fact]
    public void References_to_what_was_removed_are_saved_as_nothing()
    {
        var scene = new Scene();
        var squad = Make(scene, out var bank);
        bank.RemoveComponent(squad.Purse!);
        var copy = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).FindComponent<Squad>()!;
        Assert.Null(copy.Purse);
        Assert.Equal(1, copy.Purses[2]!.Value);
    }

    [Fact]
    public void Prefab_instances_compare_lists_by_content_and_follow_the_prefab()
    {
        const string path = "Squad.prefab";
        var scene = new Scene();
        Prefabs.Create(Make(scene, out _).Entity, path);
        var one = Prefabs.Instantiate(scene, path, null, default);
        var two = Prefabs.Instantiate(scene, path, null, default);
        Check(one.GetComponent<Squad>()!);
        Assert.Empty(Prefabs.Overrides(one, Prefabs.Get(path)!));

        two.GetComponent<Squad>()!.Points = [Vector3.One];
        Assert.Equal([$"{Prefabs.Get(path)!.RootId:N}/{typeof(Squad).FullName}/Points"], Prefabs.Overrides(two, Prefabs.Get(path)!));

        one.GetComponent<Squad>()!.Names.Add("Tobin");
        one.GetComponent<Squad>()!.Purses.RemoveAt(0);
        Prefabs.Apply(one);
        var squad = two.GetComponent<Squad>()!;
        Assert.Equal(["Mira", "[1,2,3]", "Tobin"], squad.Names);
        Assert.Equal([null, two.FindChild("Bank")!.GetComponent<Counter>()], squad.Purses);
        Assert.Equal([Vector3.One], squad.Points); // its own change stays
        Prefabs.RevertMember(squad, Members.Of(typeof(Squad)).First(m => m.Name == "Points"));
        Assert.Equal(2, squad.Points.Length);
    }

    [Fact]
    public void Lists_and_references_are_not_offered_to_timelines()
    {
        var animatable = Members.Of(typeof(Squad)).Where(TimelineBinding.CanAnimate).Select(m => m.Name);
        Assert.Equal(["Enabled", "Score", "Text"], animatable);
    }
}
