using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public sealed class TimelineTests
{
    static readonly string TransformType = typeof(Transform).FullName!, SpriteType = typeof(SpriteRenderer).FullName!;

    static TimelineTrack Move(string entity = "Leaf", Ease ease = Ease.Linear, bool hold = false) => new(entity, TransformType, "LocalPosition",
        [TimelineKey.Of(0, Vector3.Zero, ease, hold), TimelineKey.Of(1, new Vector3(0, 2, 0))]);

    static (Scene, TimelinePlayer, Entity Leaf) Make(Timeline timeline, TimelineWrap wrap = TimelineWrap.Once)
    {
        var scene = new Scene("Timeline");
        var door = scene.CreateEntity("Door");
        var leaf = scene.CreateEntity("Leaf", door);
        leaf.AddComponent<SpriteRenderer>();
        var player = door.AddComponent<TimelinePlayer>();
        player.Timeline = timeline;
        player.Wrap = wrap;
        scene.IsPlaying = true;
        return (scene, player, leaf);
    }

    static void Tick(Scene scene, float dt) => scene.Update(new GameTime(dt, 0, 0, 60));

    [Fact]
    public void Plays_once_from_start_and_reports_the_end()
    {
        var (scene, player, leaf) = Make(new Timeline(1, [Move()]));
        int finished = 0;
        player.Finished += () => finished++;
        Tick(scene, 0.25f);
        Assert.Equal(0.5f, leaf.Transform.LocalPosition.Y, 4);
        Tick(scene, 2);
        Tick(scene, 1);
        Assert.Equal(2f, leaf.Transform.LocalPosition.Y, 4);
        Assert.False(player.IsPlaying);
        Assert.Equal(1, finished);
        player.Play(backwards: true);
        Tick(scene, 0.25f);
        Assert.Equal(1.5f, leaf.Transform.LocalPosition.Y, 4);
        Tick(scene, 1);
        Assert.Equal(0f, leaf.Transform.LocalPosition.Y, 4);
        Assert.Equal(2, finished);
    }

    [Theory]
    [InlineData(TimelineWrap.Loop, 2.25f, 0.5f)]
    [InlineData(TimelineWrap.PingPong, 1.25f, 1.5f)]
    [InlineData(TimelineWrap.PingPong, 2.25f, 0.5f)]
    public void Wraps_even_when_a_frame_is_longer_than_the_timeline(TimelineWrap wrap, float seconds, float y)
    {
        var (scene, _, leaf) = Make(new Timeline(1, [Move()]), wrap);
        Tick(scene, seconds);
        Assert.Equal(y, leaf.Transform.LocalPosition.Y, 3);
    }

    [Fact]
    public void Events_are_sent_once_per_pass_in_order()
    {
        var (scene, player, _) = Make(new Timeline(1, [], [new(1, "end"), new(0, "start"), new(0.5f, "mid")]), TimelineWrap.Loop);
        var log = new List<string>();
        player.Event += log.Add;
        for (int i = 0; i < 9; i++) Tick(scene, 0.25f); // 2.25 s
        Assert.Equal(["start", "mid", "end", "start", "mid", "end", "start"], log);
    }

    [Fact]
    public void Ping_pong_sends_the_events_at_its_turns_once()
    {
        var (scene, player, _) = Make(new Timeline(1, [], [new(0, "a"), new(0.5f, "m"), new(1, "b")]), TimelineWrap.PingPong);
        var log = new List<string>();
        player.Event += log.Add;
        for (int i = 0; i < 9; i++) Tick(scene, 0.25f);
        Assert.Equal(["a", "m", "b", "m", "a"], log);
    }

    [Fact]
    public void Colors_switches_hold_and_the_entity_itself()
    {
        var color = new TimelineTrack("Leaf", SpriteType, "Tint", [TimelineKey.Of(0, Color.Black), TimelineKey.Of(1, Color.White)]);
        var flip = new TimelineTrack("Leaf", SpriteType, "FlipX", [TimelineKey.Of(0, false), TimelineKey.Of(0.5f, true)]);
        var active = new TimelineTrack("Leaf", TimelineTrack.EntityItself, TimelineTrack.ActiveMember, [TimelineKey.Of(0, true), TimelineKey.Of(0.8f, false)]);
        var (scene, _, leaf) = Make(new Timeline(1, [color, flip, active, Move(hold: true)]));
        var sprite = leaf.GetComponent<SpriteRenderer>()!;
        Tick(scene, 0.25f);
        Assert.Equal(new Color(0.25f, 0.25f, 0.25f), sprite.Tint);
        Assert.False(sprite.FlipX);
        Assert.Equal(0, leaf.Transform.LocalPosition.Y);
        Tick(scene, 0.35f);
        Assert.True(sprite.FlipX);
        Assert.True(leaf.Active);
        Tick(scene, 1);
        Assert.False(leaf.Active);
        Assert.Equal(2, leaf.Transform.LocalPosition.Y);
    }

    [Fact]
    public void Tracks_that_lost_their_field_are_skipped_and_kept()
    {
        var lost = new TimelineTrack("Gone", "Game.Missing", "Speed", [new(0, "[1,2]"), new(1, "\"x\"", Ease.OutBack)]);
        var (scene, player, leaf) = Make(new Timeline(1, [lost, Move()]));
        Tick(scene, 0.5f);
        Assert.Equal(1f, leaf.Transform.LocalPosition.Y, 4);
        var copy = SceneSerializer.FromJson(SceneSerializer.ToJson(scene)).FindComponent<TimelinePlayer>()!;
        Assert.Equal(player.Timeline, copy.Timeline);
        Assert.Equal(lost, copy.Timeline!.Tracks[0]);
    }

    [Fact]
    public void A_copy_animates_its_own_children()
    {
        var (scene, player, leaf) = Make(new Timeline(1, [Move()]));
        var copy = scene.Instantiate(player.Entity);
        player.Enabled = false;
        Tick(scene, 0.5f);
        Assert.Equal(0, leaf.Transform.LocalPosition.Y);
        Assert.Equal(1f, copy.Children[0].Transform.LocalPosition.Y, 4);
    }

    [Fact]
    public void Paths_find_nested_entities_even_with_slashes_in_names()
    {
        var scene = new Scene("Paths");
        var root = scene.CreateEntity("Root");
        scene.CreateEntity("A", root);
        var b = scene.CreateEntity("B/C", scene.CreateEntity("A/1", root));
        Assert.Equal("A/1/B/C", Timeline.PathOf(root, b));
        Assert.Same(b, Timeline.Find(root, "A/1/B/C"));
        Assert.Null(Timeline.Find(root, "A/2"));
        Assert.Same(root, Timeline.Find(root, ""));
    }

    [Fact]
    public void Setting_a_key_replaces_the_one_there_and_takes_over_the_easing()
    {
        var track = Move(ease: Ease.OutBack).SetKey(0.5f, Vector3.One).SetKey(1.001f, Vector3.UnitX);
        Assert.Equal([0f, 0.5f, 1f], track.Keys.Select(k => k.Time));
        Assert.Equal(Ease.OutBack, track.Keys[1].Ease);
        Assert.Equal(Vector3.UnitX, track.Keys[2].Read(typeof(Vector3)));
    }
}

public sealed class SpriteAnimationEditingTests
{
    static SpriteAnimation Make() => SpriteAnimation.Parse("""
        {
          "texture": "Sprites/герой.png", "columns": 4, "rows": 2,
          "clips": [
            { "name": "Idle", "frames": [0, 1], "fps": 2.5 },
            { "name": "Walk", "frames": [4, 5, 6], "events": [{ "frame": 0, "name": "Step" }, { "frame": 2, "name": "Kick" }] },
            { "name": "Jump", "frames": [2], "loop": false }
          ],
          "start": "walk",
          "transitions": [
            { "from": "*", "to": "Jump", "when": "!Grounded" },
            { "from": "Idle", "to": "Walk", "when": "Speed > 0.1 && Grounded" },
            { "from": "Jump", "to": "Idle", "afterClip": true }
          ],
          "layout": { "Walk": [10, -20.5] }
        }
        """);

    [Fact]
    public void Saving_and_reading_changes_nothing()
    {
        var text = Make().ToJson();
        Assert.Contains("герой", text);
        Assert.Contains("""{ "name": "Idle", "frames": [0, 1], "fps": 2.5 }""", text);
        Assert.Contains("""{ "from": "Jump", "to": "Idle", "afterClip": true }""", text);
        var back = SpriteAnimation.Parse(text);
        Assert.Equal(text, back.ToJson());
        Assert.False(back.Clip("Jump")!.Loop);
        Assert.Equal("Kick", back.Clip("Walk")!.Events[1].Name);
        Assert.Equal([10f, -20.5f], back.Layout!["Walk"]);
    }

    [Fact]
    public void An_animation_without_clips_or_transitions_can_be_saved()
    {
        var text = new SpriteAnimation().ToJson();
        Assert.Empty(SpriteAnimation.Parse(text).Clips);
    }

    [Fact]
    public void Renaming_a_clip_follows_its_references()
    {
        var a = Make();
        Assert.False(a.RenameClip(a.Clip("Walk")!, "idle"));
        Assert.True(a.RenameClip(a.Clip("Walk")!, "Run"));
        Assert.Equal("Run", a.Start);
        Assert.Equal("Run", a.Transitions[1].To);
        Assert.True(a.Layout!.ContainsKey("Run"));
        SpriteAnimation.Parse(a.ToJson());
    }

    [Fact]
    public void Removing_a_clip_leaves_a_valid_file()
    {
        var a = Make();
        a.RemoveClip(a.Clip("Walk")!);
        Assert.Equal(2, SpriteAnimation.Parse(a.ToJson()).Transitions.Count);
        Assert.Equal("Idle", a.StartClip!.Name);
    }

    [Fact]
    public void Events_stay_with_their_frames()
    {
        var walk = Make().Clip("Walk")!;
        walk.MoveFrame(0, 2);
        Assert.Equal([5, 6, 4], walk.Frames);
        Assert.Equal([2, 1], walk.Events.Select(e => e.Frame));
        walk.MoveFrame(2, 0);
        Assert.Equal([0, 2], walk.Events.Select(e => e.Frame));
        walk.RemoveFrame(0);
        Assert.Equal("Kick", Assert.Single(walk.Events).Name);
        Assert.Equal(1, walk.Events[0].Frame);
    }
}
