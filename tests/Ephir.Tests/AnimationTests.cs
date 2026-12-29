using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Sprite animations are assets in a shared cache and the asset folder, so these run apart like prefab tests.</summary>
[Collection("ComponentTypes")]
public sealed class AnimationTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-anim-").FullName;
    readonly string _previousRoot = Assets.Root;

    const string Hero = """
        {
          // comments are allowed
          "texture": "Sprites/hero.png", "columns": 4, "rows": 2,
          "clips": [
            { "name": "Idle", "frames": [0, 1], "fps": 2 },
            { "name": "Walk", "frames": [4, 5, 6, 7], "fps": 10, "events": [{ "frame": 1, "name": "Step" }, { "frame": 3, "name": "Step" }] },
            { "name": "Attack", "frames": [2, 3], "fps": 10, "loop": false, "events": [{ "frame": 1, "name": "Hit" }] }
          ],
          "start": "Idle",
          "transitions": [
            { "from": "*", "to": "Attack", "when": "Attack" },
            { "from": "Attack", "to": "Idle", "afterClip": true },
            { "from": "Idle", "to": "Walk", "when": "Speed > 0.1 && Grounded" },
            { "from": "Walk", "to": "Idle", "when": "Speed <= 0.1" }
          ]
        }
        """;

    public AnimationTests()
    {
        Assets.Root = _root;
        SpriteAnimations.Forget();
        Directory.CreateDirectory(Path.Combine(_root, "Animations"));
        File.WriteAllText(Path.Combine(_root, "Animations/hero.anim"), Hero);
    }

    public void Dispose()
    {
        SpriteAnimations.Forget();
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    static (Scene Scene, SpriteAnimator Animator, SpriteRenderer Sprite) MakeHero(bool playing = true)
    {
        var scene = new Scene("Anim") { IsPlaying = playing };
        var e = scene.CreateEntity("Hero");
        var sprite = e.AddComponent<SpriteRenderer>();
        var anim = e.AddComponent<SpriteAnimator>();
        anim.Animation = "Animations/hero.anim";
        anim.OnValidate(); // as after an Inspector edit or loading a scene
        return (scene, anim, sprite);
    }

    static void Tick(Scene scene, float dt, int frames = 1)
    {
        for (int i = 0; i < frames; i++) scene.Update(new GameTime(dt, 0, 0, 60));
    }

    // ---------------------------------------------------------------- asset

    [Fact]
    public void An_animation_parses_with_clips_and_transition_conditions()
    {
        var anim = SpriteAnimation.Parse(Hero);
        Assert.Equal(3, anim.Clips.Count);
        Assert.Equal("Idle", anim.StartClip!.Name);
        Assert.Equal(0.2f, anim.Clip("attack")!.Length, 4);
        var walk = anim.Transitions[2].Conditions;
        Assert.Equal(new AnimationCondition("Speed", ">", 0.1f, false), walk[0]);
        Assert.Equal(new AnimationCondition("Grounded", null, 0, false), walk[1]);
    }

    [Theory]
    [InlineData("""{ "columns": 2, "clips": [{ "name": "A", "frames": [2] }] }""", "frame 2")]
    [InlineData("""{ "clips": [{ "name": "A", "frames": [] }] }""", "no frames")]
    [InlineData("""{ "clips": [{ "name": "A", "frames": [0] }], "transitions": [{ "from": "A", "to": "B" }] }""", "unknown clip \"B\"")]
    [InlineData("""{ "clips": [{ "name": "A", "frames": [0] }], "transitions": [{ "to": "A", "when": "Speed > fast" }] }""", "not a number")]
    [InlineData("""{ "clips": [ """, "Not valid")]
    public void Mistakes_in_an_animation_are_explained(string json, string message)
    {
        var e = Assert.Throws<FormatException>(() => SpriteAnimation.Parse(json));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Conditions_compare_numbers_and_read_bools_and_triggers()
    {
        var values = new Dictionary<string, float> { ["Speed"] = 2, ["Grounded"] = 1 };
        float V(string n) => values.GetValueOrDefault(n);
        bool T(string n) => n == "Attack";
        Assert.True(AnimationCondition.Parse("Speed >= 2").Holds(V, T));
        Assert.False(AnimationCondition.Parse("Speed < 2").Holds(V, T));
        Assert.True(AnimationCondition.Parse("Grounded").Holds(V, T));
        Assert.False(AnimationCondition.Parse("!Grounded").Holds(V, T));
        Assert.True(AnimationCondition.Parse("Grounded == true").Holds(V, T));
        Assert.True(AnimationCondition.Parse("Attack").Holds(V, T));
        Assert.True(AnimationCondition.Parse("!Missing").Holds(V, T));
    }

    // ---------------------------------------------------------------- animator

    [Fact]
    public void In_edit_mode_the_sprite_shows_the_first_frame_of_the_start_clip()
    {
        var (_, _, sprite) = MakeHero(playing: false);
        Assert.Equal("Sprites/hero.png", sprite.Texture);
        Assert.Equal(4, sprite.Columns);
        Assert.Equal(2, sprite.Rows);
        Assert.Equal(0, sprite.Frame);
    }

    [Fact]
    public void A_looping_clip_steps_through_its_frames_and_wraps()
    {
        var (scene, anim, sprite) = MakeHero();
        Tick(scene, 0.01f);
        Assert.Equal("Idle", anim.CurrentClip);
        Tick(scene, 0.5f);  // 2 fps: frame 1 at 0.5 s
        Assert.Equal(1, sprite.Frame);
        Tick(scene, 0.5f);  // wraps to frame 0
        Assert.Equal(0, sprite.Frame);
    }

    [Fact]
    public void Parameters_drive_transitions()
    {
        var (scene, anim, sprite) = MakeHero();
        Tick(scene, 0.01f);
        anim.SetFloat("Speed", 3);
        Tick(scene, 0.01f);
        Assert.Equal("Idle", anim.CurrentClip); // needs Grounded too
        anim.SetBool("Grounded", true);
        Tick(scene, 0.01f);
        Assert.Equal("Walk", anim.CurrentClip);
        Assert.Equal(4, sprite.Frame);
        anim.SetFloat("Speed", 0);
        Tick(scene, 0.01f);
        Assert.Equal("Idle", anim.CurrentClip);
    }

    [Fact]
    public void Events_fire_once_per_frame_reached_even_when_frames_are_skipped()
    {
        var (scene, anim, _) = MakeHero();
        var events = new List<string>();
        anim.Event += events.Add;
        anim.SetFloat("Speed", 3);
        anim.SetBool("Grounded", true);
        Tick(scene, 0.01f); // Idle → Walk
        Assert.Equal("Walk", anim.CurrentClip);
        Tick(scene, 0.44f); // 10 fps: passes indices 1, 2, 3, 0 in one go; 1 and 3 have "Step"
        Assert.Equal(["Step", "Step"], events);
    }

    [Fact]
    public void A_trigger_plays_a_one_shot_clip_that_returns_when_finished()
    {
        var (scene, anim, _) = MakeHero();
        var events = new List<string>();
        var finished = new List<string>();
        anim.Event += events.Add;
        anim.ClipFinished += finished.Add;
        Tick(scene, 0.01f);
        anim.SetTrigger("Attack");
        Tick(scene, 0.01f);
        Assert.Equal("Attack", anim.CurrentClip);
        Tick(scene, 0.05f);
        Assert.Equal("Attack", anim.CurrentClip); // the trigger was used up: it doesn't restart
        Tick(scene, 0.1f, 3);
        Assert.Contains("Hit", events);
        Assert.Equal(["Attack"], finished);
        Assert.Equal("Idle", anim.CurrentClip);
    }

    [Fact]
    public void Editing_the_file_reloads_the_animation()
    {
        var (scene, anim, _) = MakeHero();
        Tick(scene, 0.01f);
        var path = Path.Combine(_root, "Animations/hero.anim");
        File.WriteAllText(path, Hero.Replace("\"Idle\", \"frames\": [0, 1]", "\"Idle\", \"frames\": [6]"));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        SpriteAnimations.Forget();
        Tick(scene, 0.01f);
        Assert.Equal(6, anim.GetComponent<SpriteRenderer>()!.Frame);
    }

    // ---------------------------------------------------------------- tweens

    static (Scene Scene, Entity Box) MakeBox()
    {
        var scene = new Scene("Tweens") { IsPlaying = true };
        return (scene, scene.CreateEntity("Box"));
    }

    [Theory]
    [InlineData(Ease.Linear)]
    [InlineData(Ease.OutQuad)]
    [InlineData(Ease.InOutCubic)]
    [InlineData(Ease.OutBack)]
    [InlineData(Ease.OutElastic)]
    [InlineData(Ease.OutBounce)]
    [InlineData(Ease.InExpo)]
    public void Every_ease_starts_at_0_and_ends_at_1(Ease ease)
    {
        Assert.Equal(0f, Easing.Evaluate(ease, 0f), 3);
        Assert.Equal(1f, Easing.Evaluate(ease, 1f), 3);
    }

    [Fact]
    public void A_move_tween_reaches_its_target_and_completes()
    {
        var (scene, box) = MakeBox();
        bool done = false;
        var tween = Tween.Move(box.Transform, new Vector3(4, 0, 0), 1f).WithEase(Ease.Linear).OnComplete(() => done = true);
        Tick(scene, 0.5f);
        Assert.Equal(2f, box.Transform.LocalPosition.X, 3);
        Tick(scene, 0.6f);
        Assert.Equal(4f, box.Transform.LocalPosition.X, 3);
        Assert.True(done);
        Assert.False(tween.IsActive);
        Assert.Equal(0, scene.Tweens.Count);
    }

    [Fact]
    public void Chained_tweens_run_one_after_another_and_read_start_values_late()
    {
        var (scene, box) = MakeBox();
        Tween.MoveBy(box.Transform, new Vector3(1, 0, 0), 0.5f).WithEase(Ease.Linear)
            .Then(Tween.MoveBy(box.Transform, new Vector3(0, 0, 2), 0.5f).WithEase(Ease.Linear));
        Tick(scene, 0.25f);
        Assert.Equal(new Vector3(0.5f, 0, 0), box.Transform.LocalPosition);
        Tick(scene, 0.25f, 4);
        Assert.Equal(1f, box.Transform.LocalPosition.X, 3);
        Assert.Equal(2f, box.Transform.LocalPosition.Z, 3);
    }

    [Fact]
    public void Delay_waits_before_starting()
    {
        var (scene, box) = MakeBox();
        Tween.Scale(box.Transform, new Vector3(2), 0.5f).WithDelay(1f);
        Tick(scene, 0.9f);
        Assert.Equal(Vector3.One, box.Transform.LocalScale);
        Tick(scene, 0.7f);
        Assert.Equal(2f, box.Transform.LocalScale.X, 3);
    }

    [Fact]
    public void A_yoyo_loop_goes_there_and_back()
    {
        var (scene, box) = MakeBox();
        Tween.Move(box.Transform, new Vector3(1, 0, 0), 0.5f).WithEase(Ease.Linear).Loop(2, yoyo: true);
        Tick(scene, 0.5f);
        Assert.Equal(1f, box.Transform.LocalPosition.X, 3);
        Tick(scene, 0.25f);
        Assert.Equal(0.5f, box.Transform.LocalPosition.X, 3);
        Tick(scene, 0.5f);
        Assert.Equal(0f, box.Transform.LocalPosition.X, 3);
        Assert.Equal(0, scene.Tweens.Count);
    }

    [Fact]
    public void Destroying_the_owner_stops_its_tweens_and_their_chain()
    {
        var (scene, box) = MakeBox();
        bool called = false;
        Tween.Value(box.Transform, 0, 1, 1f, _ => { }).Then(Tween.Delay(box.Transform, 1f)).OnComplete(() => called = true);
        scene.Destroy(box);
        Tick(scene, 0.1f, 30);
        Assert.False(called);
        Assert.Equal(0, scene.Tweens.Count);
    }

    [Fact]
    public void Kill_with_complete_jumps_to_the_end()
    {
        var (scene, box) = MakeBox();
        var tween = Tween.Move(box.Transform, new Vector3(3, 0, 0), 5f);
        Tick(scene, 0.1f);
        tween.Kill(complete: true);
        Assert.Equal(3f, box.Transform.LocalPosition.X, 3);
        Tick(scene, 0.1f);
        Assert.Equal(0, scene.Tweens.Count);
    }

    [Fact]
    public void A_punch_returns_to_the_resting_scale()
    {
        var (scene, box) = MakeBox();
        Tween.PunchScale(box.Transform, new Vector3(0.3f, -0.3f, 0), 0.3f);
        Tick(scene, 0.05f);
        Assert.NotEqual(Vector3.One, box.Transform.LocalScale);
        Tick(scene, 0.05f, 6);
        Assert.Equal(1f, box.Transform.LocalScale.X, 3);
        Assert.Equal(1f, box.Transform.LocalScale.Y, 3);
    }

    // ---------------------------------------------------------------- camera shake

    [Fact]
    public void Camera_shake_moves_the_view_and_calms_down()
    {
        var scene = new Scene("Shake") { IsPlaying = true };
        var cam = scene.CreateEntity("Camera").AddComponent<SceneCamera>();
        var rest = cam.Camera.Target;
        cam.Shake(0.7f);
        cam.Shake(0.7f);
        Assert.Equal(1f, cam.Trauma);
        Tick(scene, 0.13f);
        Assert.NotEqual(rest, cam.Camera.Target);
        Tick(scene, 0.1f, 10);
        Assert.Equal(0f, cam.Trauma);
        Assert.Equal(rest, cam.Camera.Target);
    }
}
