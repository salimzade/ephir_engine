using Ephir.Scenes.Animation;

namespace Ephir.Scenes.Components;

/// <summary>
/// Plays a <c>.anim</c> sprite animation on the entity's <see cref="SpriteRenderer"/>: picks the sheet frame every
/// update and switches clips through the animation's transitions, driven by parameters your scripts set.
/// </summary>
/// <example><code>
/// var anim = GetComponent&lt;SpriteAnimator&gt;()!;
/// anim.SetFloat("Speed", velocity.Length());
/// anim.SetBool("Grounded", grounded);
/// if (Input.Action("Attack").Pressed) anim.SetTrigger("Attack");
/// anim.Event += name => { if (name == "Hit") DealDamage(); };
/// </code></example>
[ComponentMenu("Rendering/Sprite Animator")]
public sealed class SpriteAnimator : Component, IEditorPreview
{
    [Asset(".anim")]
    public string Animation = "";

    [Tooltip("Clip to start with, and to preview in the editor while selected. Empty: the animation's start clip.")]
    public string StartClip = "";

    [Range(0f, 4f), Tooltip("Playback speed multiplier.")]
    public float Speed = 1f;

    readonly Dictionary<string, float> _values = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _triggers = new(StringComparer.OrdinalIgnoreCase);
    SpriteAnimation? _asset;
    AnimationClip? _clip;
    float _time;
    int _lastStep;
    bool _finishedSent;

    /// <summary>Sent when the playing clip reaches a frame with an event (see <see cref="AnimationClip.Events"/>).</summary>
    public event Action<string>? Event;

    /// <summary>Sent once when a non-looping clip reaches its end, with the clip's name.</summary>
    public event Action<string>? ClipFinished;

    /// <summary>The loaded animation asset, or null.</summary>
    public SpriteAnimation? Asset => SpriteAnimations.Get(Animation);

    /// <summary>Name of the clip playing now, or null.</summary>
    public string? CurrentClip => _clip?.Name;

    /// <summary>Seconds since the current clip started.</summary>
    public float ClipTime => _time;

    /// <summary>0 at the start of the clip, 1 at its end (keeps growing for looping clips).</summary>
    public float NormalizedTime => _clip is null ? 0 : _time / _clip.Length;

    /// <summary>True once a non-looping clip has played to the end.</summary>
    public bool IsClipFinished => _clip is { Loop: false } c && _time >= c.Length;

    /// <summary>Index into the current clip's frame list.</summary>
    public int ClipFrame => _clip is null ? 0 : FrameIndex(_clip, Step(_clip));

    // ---------------------------------------------------------------- parameters

    public void SetFloat(string name, float value) => _values[name] = value;
    public float GetFloat(string name) => _values.GetValueOrDefault(name);
    public void SetBool(string name, bool value) => _values[name] = value ? 1f : 0f;
    public bool GetBool(string name) => _values.GetValueOrDefault(name) != 0f;

    /// <summary>A one-shot signal (e.g. "Attack"): stays set until a transition uses it.</summary>
    public void SetTrigger(string name) => _triggers.Add(name);
    public void ResetTrigger(string name) => _triggers.Remove(name);

    // ---------------------------------------------------------------- playback

    /// <summary>Switches to a clip. Does nothing if it's already playing, unless <paramref name="restart"/>.</summary>
    /// <returns>False when the clip doesn't exist.</returns>
    public bool Play(string clip, bool restart = false)
    {
        var asset = Refresh();
        if (asset?.Clip(clip) is not { } c) return false;
        if (c == _clip && !restart) return true;
        _clip = c;
        _time = 0;
        _lastStep = -1;
        _finishedSent = false;
        ApplyFrame();
        return true;
    }

    /// <summary>Advances the animation by <paramref name="dt"/> seconds (already scaled by <see cref="Speed"/>): follows
    /// transitions, moves through frames, sends events, and shows the frame on the sprite.</summary>
    public void Advance(float dt, bool transitions = true)
    {
        var asset = Refresh();
        if (asset is null) return;
        if (_clip is null) PlayStart(asset);
        if (transitions) FollowTransitions(asset);
        if (_clip is not { } clip) return;

        _time += Math.Max(0f, dt);
        int step = Step(clip);
        for (int s = _lastStep + 1; s <= step; s++)
        {
            if (!clip.Loop && s >= clip.Frames.Count) break;
            int index = FrameIndex(clip, s);
            foreach (var e in clip.Events)
                if (e.Frame == index) Event?.Invoke(e.Name);
        }
        _lastStep = step;

        if (IsClipFinished && !_finishedSent)
        {
            _finishedSent = true;
            ClipFinished?.Invoke(clip.Name);
        }
        ApplyFrame();
    }

    static int Step(AnimationClip clip, float time) => (int)MathF.Floor(time * clip.Fps + 1e-4f);
    int Step(AnimationClip clip) => Step(clip, _time);

    static int FrameIndex(AnimationClip clip, int step) =>
        clip.Loop ? step % clip.Frames.Count : Math.Min(step, clip.Frames.Count - 1);

    void FollowTransitions(SpriteAnimation asset)
    {
        foreach (var t in asset.Transitions)
        {
            bool any = t.From == "*";
            if (!any && !string.Equals(t.From, _clip?.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (any && string.Equals(t.To, _clip?.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (t.AfterClip && !(IsClipFinished || (_clip is { Loop: true } looping && _time >= looping.Length))) continue;
            if (!t.Conditions.All(c => c.Holds(GetFloat, _triggers.Contains))) continue;
            foreach (var c in t.Conditions) _triggers.Remove(c.Parameter); // triggers are used up
            Play(t.To, restart: true);
            return;
        }
    }

    void PlayStart(SpriteAnimation asset)
    {
        var start = asset.Clip(StartClip) ?? asset.StartClip;
        if (start is not null) Play(start.Name, restart: true);
    }

    /// <summary>The asset, re-resolving clips when the file was reloaded.</summary>
    SpriteAnimation? Refresh()
    {
        var asset = SpriteAnimations.Get(Animation);
        if (asset != _asset)
        {
            var name = _clip?.Name;
            _asset = asset;
            _clip = asset?.Clip(name);
            if (_clip is null) _lastStep = -1;
        }
        return asset;
    }

    /// <summary>Puts the sheet and the current frame on the sprite renderer.</summary>
    void ApplyFrame()
    {
        if (_asset is null || GetComponent<SpriteRenderer>() is not { } sprite) return;
        if (!string.IsNullOrEmpty(_asset.Texture)) sprite.Texture = _asset.Texture;
        sprite.Columns = _asset.Columns;
        sprite.Rows = _asset.Rows;
        if (_clip is { } clip) sprite.Frame = clip.Frames[FrameIndex(clip, Step(clip))];
    }

    // ---------------------------------------------------------------- lifecycle

    /// <summary>In edit mode the sprite shows the first frame of the start clip instead of the whole sheet.</summary>
    protected internal override void Awake() => ShowFirstFrame();

    protected internal override void OnValidate() => ShowFirstFrame();

    void ShowFirstFrame()
    {
        if (Scene.IsPlaying) return;
        _clip = null;
        if (Refresh() is { } asset) PlayStart(asset);
    }

    protected internal override void Start()
    {
        _clip = null;
        _triggers.Clear();
        if (Refresh() is { } asset) PlayStart(asset);
    }

    protected internal override void Update(GameTime time) => Advance(time.DeltaTime * Speed);

    void IEditorPreview.Preview(float dt) => Advance(dt * Speed, transitions: false);

    void IEditorPreview.StopPreview() => ShowFirstFrame();
}
