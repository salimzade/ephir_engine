using Ephir.Audio;
using Ephir.Editor;
using Ephir.Editor.SceneEditing;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using static Ephir.Editor.SceneEditing.SceneEditor;

namespace Ephir.Tests;

/// <summary>Nothing the editor does may drop unsaved changes without asking, or after a save that failed.</summary>
[Collection("ComponentTypes")] // changes Assets.Root
public sealed class UnsavedWorkTests : IDisposable
{
    sealed class TestGame : SceneGame;

    readonly string _root = Directory.CreateTempSubdirectory("ephir-unsaved-").FullName;
    readonly string _previousRoot = Assets.Root;
    readonly TestGame _game = new();
    readonly SceneEditor _editor;
    int _done;

    public UnsavedWorkTests()
    {
        Assets.Root = _root;
        Prefabs.Forget();
        typeof(EphirGame).GetProperty(nameof(EphirGame.Audio))!.SetValue(_game, new AudioEngine(useDevice: false));
        _game.Scene = new Scene("Level") { Path = "Level.scene" };
        _editor = new SceneEditor(_game, new EditorSettings(), new Toasts());
    }

    public void Dispose()
    {
        Prefabs.Forget();
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    void Close() => _editor.WhenAllSaved(() => _done++);
    bool OnDisk(string name) => File.Exists(Assets.Path("Level.scene")) && File.ReadAllText(Assets.Path("Level.scene")).Contains(name);

    void Edit(string name)
    {
        _editor.RecordChange();
        _game.Scene.CreateEntity(name);
    }

    [Fact]
    public void Closing_without_changes_asks_nothing()
    {
        Assert.False(_editor.HasUnsavedChanges);
        Close();
        Assert.Equal(1, _done);
    }

    [Theory]
    [InlineData(SaveAnswer.Save, 1, true)]
    [InlineData(SaveAnswer.DontSave, 1, false)]
    [InlineData(SaveAnswer.Cancel, 0, false)]
    internal void Closing_with_changes_waits_for_the_answer(SaveAnswer answer, int done, bool saved)
    {
        Edit("Tower");
        Assert.True(_editor.HasUnsavedChanges);
        Close();
        Assert.Equal(0, _done);
        Assert.True(_editor.IsAskingToSave);
        _editor.AnswerSavePrompt(answer);
        Assert.Equal(done, _done);
        Assert.Equal(saved, OnDisk("Tower"));
    }

    [Fact]
    public void A_failed_save_does_not_go_on()
    {
        Directory.CreateDirectory(Assets.Path("Level.scene")); // a folder in the way: the file can't be written
        Edit("Tower");
        Close();
        _editor.AnswerSavePrompt(SaveAnswer.Save);
        Assert.Equal(0, _done);
        Assert.True(_editor.HasUnsavedChanges);
        Assert.NotNull(_game.Scene.Find("Tower"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void Closing_a_running_game_asks_about_the_scene_from_before_Play()
    {
        Edit("Tower");
        _editor.Play();
        _game.Scene.CreateEntity("Bullet");
        Assert.True(_editor.HasUnsavedChanges);
        Close();
        Assert.False(_editor.IsPlaying);
        Assert.Equal(0, _done);
        _editor.AnswerSavePrompt(SaveAnswer.Save);
        Assert.Equal(1, _done);
        Assert.True(OnDisk("Tower"));
        Assert.False(OnDisk("Bullet"));
    }

    [Fact]
    public void An_open_prefab_does_not_hide_the_changes_of_the_scene_behind_it()
    {
        Prefabs.Save(new Scene().CreateEntity("Crate"), "Crate.prefab");
        Edit("Tower");
        Assert.True(_editor.OpenPrefabAsset("Crate.prefab"));
        Assert.False(_editor.Dirty);
        Assert.True(_editor.HasUnsavedChanges);
        Close();
        Assert.Equal(0, _done);
        Assert.False(_editor.InPrefabMode);
        _editor.AnswerSavePrompt(SaveAnswer.Save);
        Assert.Equal(1, _done);
        Assert.True(OnDisk("Tower"));
    }
}
