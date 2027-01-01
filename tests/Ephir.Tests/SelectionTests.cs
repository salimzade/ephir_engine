using System.Numerics;
using Ephir.Audio;
using Ephir.Editor;
using Ephir.Editor.SceneEditing;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Several entities selected at once: what follows the active one, align, distribute, delete, duplicate.</summary>
[Collection("ComponentTypes")] // changes Assets.Root
public sealed class SelectionTests : IDisposable
{
    sealed class TestGame : SceneGame;

    readonly string _root = Directory.CreateTempSubdirectory("ephir-selection-").FullName;
    readonly string _previousRoot = Assets.Root;
    readonly TestGame _game = new();
    readonly SceneEditor _editor;
    readonly Entity _a, _b, _c;

    public SelectionTests()
    {
        Assets.Root = _root;
        typeof(EphirGame).GetProperty(nameof(EphirGame.Audio))!.SetValue(_game, new AudioEngine(useDevice: false));
        _game.Scene = new Scene("Level") { Path = "Level.scene" };
        _editor = new SceneEditor(_game, new EditorSettings(), new Toasts());
        (_a, _b, _c) = (Make("A", new(0, 0, 0)), Make("B", new(4, 1, 2)), Make("C", new(1, 3, 9)));
    }

    Entity Make(string name, Vector3 at)
    {
        var e = _game.Scene.CreateEntity(name);
        e.Transform.Position = at;
        return e;
    }

    public void Dispose()
    {
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Ctrl_click_adds_makes_active_and_takes_out()
    {
        _editor.Select(_a);
        _editor.ToggleSelect(_b);
        Assert.Same(_b, _editor.Selected);
        Assert.Equal([_b, _a], _editor.Selection);
        _editor.ToggleSelect(_a);
        Assert.Equal([_b], _editor.Selection);
        _editor.ToggleSelect(_c);
        _editor.ToggleSelect(_c); // the active one out: the one before becomes active
        Assert.Same(_b, _editor.Selected);
        _editor.Select(_c); // a plain click starts over
        Assert.Equal([_c], _editor.Selection);
    }

    [Fact]
    public void Children_of_selected_entities_are_not_roots_of_the_selection()
    {
        var child = _game.Scene.CreateEntity("child", _a);
        _editor.SelectAll([_a, child, _b]);
        Assert.Equal([_a, _b], _editor.SelectionRoots);
    }

    [Fact]
    public void Align_and_distribute_move_along_one_axis_only()
    {
        _editor.SelectAll([_b, _a, _c]); // B active
        _editor.Align(1, AlignTo.Center);
        Assert.All(new[] { _a, _b, _c }, e => Assert.Equal(1f, e.Transform.Position.Y));
        Assert.Equal(9f, _c.Transform.Position.Z);
        _editor.Align(0, AlignTo.Max);
        Assert.All(new[] { _a, _b, _c }, e => Assert.Equal(4f, e.Transform.Position.X));
        _editor.Distribute(2);
        Assert.Equal(4.5f, _b.Transform.Position.Z, 4); // between 0 and 9
        _editor.Undo();
        Assert.Equal(2f, _game.Scene.Find("B")!.Transform.Position.Z);
    }

    [Fact]
    public void Delete_and_duplicate_act_on_all_of_them()
    {
        _editor.SelectAll([_a, _b]);
        _editor.DuplicateSelection();
        Assert.Equal(2, _editor.Selection.Count);
        Assert.Equal(5, _game.Scene.All().Count());
        Assert.DoesNotContain(_a, _editor.Selection);
        _editor.DeleteSelection();
        Assert.Equal(3, _game.Scene.All().Count());
        Assert.Empty(_editor.Selection);
    }

    [Fact]
    public void An_edit_gives_the_others_only_the_parts_that_changed()
    {
        Assert.Equal(new Vector3(5, 7, 8), SceneEditor.Merged(new Vector3(1, 2, 3), new Vector3(5, 2, 3), new Vector3(0, 7, 8)));
        Assert.Equal(new Color(1, 0.5f, 0.2f, 1), SceneEditor.Merged(Color.White, new Color(1, 1, 0.2f, 1), new Color(1, 0.5f, 0.9f, 1)));
        Assert.Equal(3f, SceneEditor.Merged(1f, 3f, 2f));

        var l1 = _a.AddComponent<Light>();
        var l2a = _b.AddComponent<Light>();
        var l2b = _b.AddComponent<Light>();
        Assert.Same(l2a, SceneEditor.Counterpart(l1, _b));
        Assert.Null(SceneEditor.Counterpart(l2b, _a));
    }
}
