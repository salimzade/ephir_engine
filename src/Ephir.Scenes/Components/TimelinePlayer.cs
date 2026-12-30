using Ephir.Scenes.Animation;

namespace Ephir.Scenes.Components;

/// <summary>What a timeline does when it reaches its end.</summary>
public enum TimelineWrap { Once, Loop, PingPong }

/// <summary>
/// Plays keys for any fields of this entity's components and its children's. Edit them in the Timeline panel. An
/// entity can have several, told apart by <see cref="Name"/>.
/// </summary>
/// <example><code>
/// var door = GetComponent&lt;TimelinePlayer&gt;()!;
/// door.Play();                  // open
/// door.Play(backwards: true);   // and close again, from wherever it is
/// door.Event += name => { if (name == "Creak") PlaySound("Sounds/creak.wav"); };
/// </code></example>
[ComponentMenu("Rendering/Timeline Player")]
public sealed class TimelinePlayer : Component
{
    [Tooltip("Tells several timelines on one entity apart.")]
    public string Name = "";

    public Timeline? Timeline;

    public bool PlayOnStart = true;
    public TimelineWrap Wrap;

    [Range(0f, 4f), Tooltip("Playback speed multiplier.")]
    public float Speed = 1f;

    TimelineBinding[] _bindings = [];
    object?[] _applied = [];
    Timeline? _bound;
    float _time;
    int _direction = 1;
    bool _atStart; // events exactly at the starting point are still to be sent

    /// <summary>Sent when the playhead passes an event.</summary>
    public event Action<string>? Event;

    /// <summary>Sent when a timeline that plays once reaches its end (or its beginning, backwards).</summary>
    public event Action? Finished;

    public bool IsPlaying { get; private set; }

    /// <summary>The playhead in seconds. Setting it shows that moment without sending events.</summary>
    [NotSerialized]
    public float Time
    {
        get => _time;
        set
        {
            _time = Math.Clamp(value, 0f, Timeline?.Length ?? 0f);
            Apply();
        }
    }

    /// <summary>Starts or resumes. At the end it starts over (at the beginning, when <paramref name="backwards"/>, from the end).</summary>
    public void Play(bool backwards = false)
    {
        if (Timeline is not { } timeline) return;
        _bound = null; // entities may have come or gone since the last run
        _direction = backwards ? -1 : 1;
        if (!backwards && _time >= timeline.Length) _time = 0;
        if (backwards && _time <= 0) _time = timeline.Length;
        _atStart = true;
        IsPlaying = true;
        Apply();
    }

    /// <summary>Stops where it is; <see cref="Play"/> goes on from there.</summary>
    public void Pause() => IsPlaying = false;

    /// <summary>Moves the playhead by <paramref name="seconds"/> and sends the events on the way.</summary>
    public void Advance(float seconds)
    {
        if (!IsPlaying || Timeline is not { } timeline) return;
        float left = MathF.Max(0f, seconds);
        bool finished = false;
        while (IsPlaying && Timeline == timeline)
        {
            float end = _direction > 0 ? timeline.Length : 0f;
            float room = MathF.Abs(end - _time), from = _time;
            bool reached = left >= room;
            _time = reached ? end : _time + _direction * left;
            left -= room;
            SendEvents(timeline, from, _time);
            if (!reached || !IsPlaying) break;
            if (Wrap == TimelineWrap.Once)
            {
                IsPlaying = false;
                finished = true;
            }
            else if (Wrap == TimelineWrap.PingPong) _direction = -_direction;
            else
            {
                _time = timeline.Length - end;
                _atStart = true;
            }
            if (left <= 0) break;
        }
        Apply();
        if (finished) Finished?.Invoke();
    }

    void SendEvents(Timeline timeline, float from, float to)
    {
        bool atStart = _atStart;
        _atStart = false;
        if (Event is null || timeline.Events.Count == 0) return;
        bool forward = _direction > 0;
        for (int n = 0; n < timeline.Events.Count; n++)
        {
            var e = timeline.Events[forward ? n : timeline.Events.Count - 1 - n];
            bool passed = forward ? e.Time > from && e.Time <= to : e.Time < from && e.Time >= to;
            if (passed || atStart && e.Time == from) Event?.Invoke(e.Name);
        }
    }

    void Apply()
    {
        if (Timeline is not { } timeline) return;
        if (_bound != timeline)
        {
            _bound = timeline;
            var bindings = new List<TimelineBinding>();
            foreach (var track in timeline.Tracks)
            {
                if (TimelineBinding.Bind(Entity, track, out var problem) is { } b) bindings.Add(b);
                else Log.Warn($"Timeline on '{Entity.Name}': {problem}");
            }
            _bindings = [.. bindings];
            _applied = new object?[_bindings.Length];
        }
        for (int i = 0; i < _bindings.Length; i++)
        {
            var b = _bindings[i];
            if (!b.IsAlive) continue;
            var value = b.Sample(_time);
            // A resting field is left alone, so a script can take over between keys.
            if (_applied[i] is { } last && last.Equals(value)) continue;
            _applied[i] = value;
            b.Current = value;
        }
    }

    protected internal override void Start()
    {
        if (PlayOnStart) Play();
    }

    protected internal override void Update(GameTime time) => Advance(time.DeltaTime * Speed);
}
