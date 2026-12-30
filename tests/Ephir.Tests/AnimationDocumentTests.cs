using Ephir.Editor.Panels;
using Ephir.Scenes.Animation;

namespace Ephir.Tests;

public sealed class AnimationDocumentTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"ephir-{Guid.NewGuid():N}.anim");

    AnimationDocument Open(string? json = null)
    {
        File.WriteAllText(_path, json ?? """{ "texture": "a.png", "columns": 4, "clips": [{ "name": "Idle", "frames": [0, 1] }] }""");
        return new AnimationDocument(_path);
    }

    SpriteAnimation OnDisk() => SpriteAnimation.Parse(File.ReadAllText(_path));

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void A_commit_writes_the_file_and_can_be_undone_and_redone()
    {
        var doc = Open();
        doc.Animation.Clips[0].Frames.Add(3);
        doc.Commit();
        Assert.Equal([0, 1, 3], OnDisk().Clips[0].Frames);

        Assert.True(doc.Undo());
        Assert.Equal([0, 1], OnDisk().Clips[0].Frames);
        Assert.Equal([0, 1], doc.Animation.Clips[0].Frames);
        Assert.False(doc.Undo());

        Assert.True(doc.Redo());
        Assert.Equal([0, 1, 3], OnDisk().Clips[0].Frames);
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void A_commit_without_changes_leaves_the_file_as_it_was_written()
    {
        var doc = Open();
        var before = File.ReadAllText(_path);
        doc.Commit();
        Assert.Equal(before, File.ReadAllText(_path));
        Assert.False(doc.Undo());
    }

    [Fact]
    public void A_broken_condition_is_reported_and_not_written()
    {
        var doc = Open();
        var before = File.ReadAllText(_path);
        doc.Animation.Transitions.Add(new AnimationTransition { From = "*", To = "Idle", When = "Speed > (" });
        doc.Commit();
        Assert.NotNull(doc.Error);
        Assert.Equal(before, File.ReadAllText(_path));

        doc.Animation.Transitions[0].When = "Speed > 1";
        doc.Commit();
        Assert.Null(doc.Error);
        Assert.Equal("Speed > 1", OnDisk().Transitions[0].When);
    }

    [Fact]
    public void Changes_from_outside_are_picked_up()
    {
        var doc = Open();
        File.WriteAllText(_path, """{ "texture": "b.png", "clips": [{ "name": "Run", "frames": [0] }] }""");
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddSeconds(5));
        Assert.True(doc.Refresh());
        Assert.Equal("Run", doc.Animation.Clips[0].Name);

        File.Delete(_path);
        Assert.False(doc.Refresh());
    }

    [Theory]
    [InlineData("""{ "texture": "a//b.png", "clips": [{ "name": "Idle", "frames": [0] }] }""", false)]
    [InlineData("""{ /* mine */ "texture": "a.png", "clips": [{ "name": "Idle", "frames": [0] }] }""", true)]
    public void Comments_are_noticed(string json, bool expected) => Assert.Equal(expected, Open(json).HasComments);
}
