using System.Numerics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Animation;

/// <summary>Easing curves: how a tween's progress speeds up and slows down.</summary>
public enum Ease
{
    Linear,
    InQuad, OutQuad, InOutQuad,
    InCubic, OutCubic, InOutCubic,
    InSine, OutSine, InOutSine,
    InExpo, OutExpo,
    /// <summary>Pulls back before moving.</summary>
    InBack,
    /// <summary>Overshoots, then settles: pops and bounces in.</summary>
    OutBack,
    OutElastic,
    OutBounce,
}

public static class Easing
{
    /// <summary>Maps linear progress <paramref name="t"/> (0..1) through the curve. Back and elastic go past 0..1.</summary>
    public static float Evaluate(Ease ease, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        const float c1 = 1.70158f, c3 = c1 + 1f;
        switch (ease)
        {
            case Ease.InQuad: return t * t;
            case Ease.OutQuad: return 1 - (1 - t) * (1 - t);
            case Ease.InOutQuad: return t < 0.5f ? 2 * t * t : 1 - MathF.Pow(-2 * t + 2, 2) / 2;
            case Ease.InCubic: return t * t * t;
            case Ease.OutCubic: return 1 - MathF.Pow(1 - t, 3);
            case Ease.InOutCubic: return t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
            case Ease.InSine: return 1 - MathF.Cos(t * MathF.PI / 2);
            case Ease.OutSine: return MathF.Sin(t * MathF.PI / 2);
            case Ease.InOutSine: return -(MathF.Cos(MathF.PI * t) - 1) / 2;
            case Ease.InExpo: return t == 0 ? 0 : MathF.Pow(2, 10 * t - 10);
            case Ease.OutExpo: return t == 1 ? 1 : 1 - MathF.Pow(2, -10 * t);
            case Ease.InBack: return c3 * t * t * t - c1 * t * t;
            case Ease.OutBack: return 1 + c3 * MathF.Pow(t - 1, 3) + c1 * MathF.Pow(t - 1, 2);
            case Ease.OutElastic:
                return t is 0 or 1 ? t : MathF.Pow(2, -10 * t) * MathF.Sin((t * 10 - 0.75f) * (2 * MathF.PI / 3)) + 1;
            case Ease.OutBounce:
            {
                const float n = 7.5625f, d = 2.75f;
                if (t < 1 / d) return n * t * t;
                if (t < 2 / d) { t -= 1.5f / d; return n * t * t + 0.75f; }
                if (t < 2.5f / d) { t -= 2.25f / d; return n * t * t + 0.9375f; }
                t -= 2.625f / d;
                return n * t * t + 0.984375f;
            }
            default: return t;
        }
    }
}

/// <summary>
/// Animates a value over time in play mode: position, scale, rotation, sprite color, or anything through
/// <see cref="Value"/>. Tweens belong to an entity and stop when it's destroyed. Calls chain:
/// </summary>
/// <example><code>
/// Tween.Scale(Transform, Vector3.One * 1.2f, 0.1f).WithEase(Ease.OutQuad)
///      .Then(Tween.Scale(Transform, Vector3.One, 0.25f).WithEase(Ease.OutBack))
///      .OnComplete(() => Log.Info("popped"));
/// Tween.Move(door.Transform, new Vector3(0, 3, 0), 1.5f).WithDelay(0.5f);
/// Tween.Fade(sprite, 0f, 0.4f).OnComplete(() => Destroy(Entity));
/// </code></example>
public sealed class Tween
{
    readonly Func<Action<float>> _setup;
    Action<float>? _apply;
    float _elapsed, _delay;
    int _loops = 1, _loopIndex;
    bool _yoyo;
    Ease _ease = Ease.OutQuad;
    Action? _complete;
    Tween? _next;

    Tween(Entity owner, float duration, Func<Action<float>> setup)
    {
        Owner = owner;
        Duration = MathF.Max(0f, duration);
        _setup = setup;
    }

    /// <summary>The entity the tween belongs to; destroying it stops the tween.</summary>
    public Entity Owner { get; }
    public float Duration { get; }

    /// <summary>False once finished or killed.</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>Waiting for the tween before it in a <see cref="Then"/> chain.</summary>
    public bool IsWaiting { get; private set; }

    // ---------------------------------------------------------------- settings (chainable)

    public Tween WithEase(Ease ease) { _ease = ease; return this; }

    /// <summary>Wait this many seconds before starting (start values are read when it starts).</summary>
    public Tween WithDelay(float seconds) { _delay = MathF.Max(0f, seconds); return this; }

    /// <summary>Plays <paramref name="count"/> times (-1: forever). <paramref name="yoyo"/> plays every other loop backwards.</summary>
    public Tween Loop(int count = -1, bool yoyo = false) { _loops = count == 0 ? 1 : count; _yoyo = yoyo; return this; }

    public Tween OnComplete(Action action) { _complete += action; return this; }

    /// <summary>Starts <paramref name="next"/> when this tween (and anything already chained after it) finishes. Returns <paramref name="next"/>.</summary>
    public Tween Then(Tween next)
    {
        if (next == this) throw new ArgumentException("A tween can't follow itself.", nameof(next));
        next.IsWaiting = true;
        var tail = this;
        while (tail._next is not null) tail = tail._next;
        tail._next = next;
        return next;
    }

    /// <summary>Stops the tween (and those chained after it). With <paramref name="complete"/> it jumps to the end first.</summary>
    public void Kill(bool complete = false)
    {
        if (!IsActive) return;
        if (complete)
        {
            _apply ??= _setup();
            _apply(Easing.Evaluate(_ease, _yoyo && _loops > 0 && _loops % 2 == 0 ? 0f : 1f));
            _complete?.Invoke();
        }
        IsActive = false;
        _next?.Kill();
    }

    /// <summary>Advances by <paramref name="dt"/>. Returns false once the tween is finished.</summary>
    internal bool Step(float dt)
    {
        if (!IsActive) return false;
        if (Owner.IsDestroyed)
        {
            Kill();
            return false;
        }
        if (IsWaiting) return true;
        if (_delay > 0)
        {
            _delay -= dt;
            if (_delay > 0) return true;
            dt = -_delay;
        }
        _apply ??= _setup();
        _elapsed += dt;

        while (true)
        {
            float t = Duration <= 0 ? 1f : Math.Min(1f, _elapsed / Duration);
            bool backwards = _yoyo && _loopIndex % 2 == 1;
            _apply(Easing.Evaluate(_ease, backwards ? 1f - t : t));
            if (t < 1f) return true;

            _loopIndex++;
            if (_loops > 0 && _loopIndex >= _loops) break;
            _elapsed = Duration <= 0 ? 0 : _elapsed - Duration;
            if (Duration <= 0) return true; // a zero-length loop runs once per frame
        }

        IsActive = false;
        _complete?.Invoke();
        if (_next is not null) _next.IsWaiting = false;
        return false;
    }

    // ---------------------------------------------------------------- creating tweens

    static Tween Create(Entity owner, float duration, Func<Action<float>> setup)
    {
        var tween = new Tween(owner, duration, setup);
        owner.Scene.Tweens.Add(tween);
        return tween;
    }

    /// <summary>Moves to a local position.</summary>
    public static Tween Move(Transform target, Vector3 to, float duration) => Create(target.Entity, duration, () =>
    {
        var from = target.LocalPosition;
        return k => target.LocalPosition = Vector3.Lerp(from, to, k);
    });

    /// <summary>Moves by an offset from wherever it is when the tween starts.</summary>
    public static Tween MoveBy(Transform target, Vector3 offset, float duration) => Create(target.Entity, duration, () =>
    {
        var from = target.LocalPosition;
        return k => target.LocalPosition = from + offset * k;
    });

    /// <summary>Scales to a local scale.</summary>
    public static Tween Scale(Transform target, Vector3 to, float duration) => Create(target.Entity, duration, () =>
    {
        var from = target.LocalScale;
        return k => target.LocalScale = Vector3.Lerp(from, to, k);
    });

    /// <summary>Turns to local Euler angles in degrees (no wrapping: 0 → 360 spins a full turn).</summary>
    public static Tween Rotate(Transform target, Vector3 eulerTo, float duration) => Create(target.Entity, duration, () =>
    {
        var from = target.LocalEulerAngles;
        return k => target.LocalEulerAngles = Vector3.Lerp(from, eulerTo, k);
    });

    /// <summary>Squash-and-stretch kick: the scale jumps by <paramref name="amount"/>, wobbles and returns. Ignores the ease.</summary>
    public static Tween PunchScale(Transform target, Vector3 amount, float duration, int wobbles = 2) => Create(target.Entity, duration, () =>
    {
        var rest = target.LocalScale;
        return k => target.LocalScale = rest + amount * (MathF.Sin(k * MathF.PI * (2 * wobbles + 1)) * (1f - k));
    }).WithEase(Ease.Linear);

    /// <summary>Fades a sprite's tint alpha.</summary>
    public static Tween Fade(SpriteRenderer sprite, float alpha, float duration) => Create(sprite.Entity, duration, () =>
    {
        float from = sprite.Tint.A;
        return k => sprite.Tint = sprite.Tint with { A = from + (alpha - from) * k };
    });

    /// <summary>Blends a sprite's tint to a color (flash on hit: tint white, then back).</summary>
    public static Tween Tint(SpriteRenderer sprite, Color to, float duration) => Create(sprite.Entity, duration, () =>
    {
        var from = sprite.Tint;
        return k => sprite.Tint = new Color(from.R + (to.R - from.R) * k, from.G + (to.G - from.G) * k,
            from.B + (to.B - from.B) * k, from.A + (to.A - from.A) * k);
    });

    /// <summary>Any number: <c>Tween.Value(this, 0, 100, 1, v =&gt; Score = (int)v)</c>.</summary>
    public static Tween Value(Component owner, float from, float to, float duration, Action<float> set) =>
        Create(owner.Entity, duration, () => k => set(from + (to - from) * k));

    /// <summary>Does nothing for a while: chain it to wait, or use <see cref="OnComplete"/> as a timer.</summary>
    public static Tween Delay(Component owner, float seconds) => Create(owner.Entity, seconds, () => _ => { }).WithEase(Ease.Linear);

    /// <summary>Stops every tween of an entity.</summary>
    public static void KillAll(Entity owner, bool complete = false) => owner.Scene.Tweens.KillAll(owner, complete);
}

/// <summary>A scene's running tweens, advanced in play mode after the components' Update.</summary>
public sealed class TweenRunner
{
    readonly List<Tween> _tweens = [];
    readonly List<Tween> _added = [];
    bool _updating;

    /// <summary>Tweens that are running or waiting.</summary>
    public int Count => _tweens.Count + _added.Count;

    internal void Add(Tween tween)
    {
        if (_updating) _added.Add(tween);
        else _tweens.Add(tween);
    }

    public void Update(float dt)
    {
        _updating = true;
        try
        {
            for (int i = 0; i < _tweens.Count; i++)
            {
                var tween = _tweens[i];
                bool alive;
                try { alive = tween.Step(dt); }
                catch (Exception e)
                {
                    Log.Error($"Tween on {tween.Owner.Name} failed: {e.Message}");
                    tween.Kill();
                    alive = false;
                }
                if (!alive) _tweens.RemoveAt(i--);
            }
        }
        finally
        {
            _updating = false;
            _tweens.AddRange(_added); // tweens created during the update start next frame
            _added.Clear();
        }
    }

    public void KillAll(Entity owner, bool complete = false)
    {
        foreach (var t in _tweens.Concat(_added).Where(t => t.Owner == owner).ToArray()) t.Kill(complete);
    }

    public void Clear()
    {
        foreach (var t in _tweens.Concat(_added).ToArray()) t.Kill();
        _tweens.Clear();
        _added.Clear();
    }
}
