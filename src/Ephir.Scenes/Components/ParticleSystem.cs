using System.Numerics;
using Ephir.Render2D;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Components;

/// <summary>Where new particles start and which way they fly. Shapes are in the entity's local space (Y up).</summary>
public enum ParticleShape
{
    /// <summary>From the entity's position, in every direction.</summary>
    Point,
    /// <summary>Inside a ball of <see cref="ParticleSystem.Radius"/>, flying outward.</summary>
    Sphere,
    /// <summary>The upper half of a ball, flying outward and up (impacts, debris).</summary>
    Hemisphere,
    /// <summary>A flat disc on the ground (local XZ), flying outward along the ground (dust rings).</summary>
    Circle,
    /// <summary>From a disc of <see cref="ParticleSystem.Radius"/>, flying up within <see cref="ParticleSystem.ConeAngle"/> (fire, fountains).</summary>
    Cone,
    /// <summary>Inside a box of <see cref="ParticleSystem.BoxSize"/>, flying up (rain from above uses negative speed).</summary>
    Box,
}

public enum ParticleSpace
{
    /// <summary>Particles stay where they were born when the entity moves (trails, smoke).</summary>
    World,
    /// <summary>Particles move with the entity (auras, effects glued to a character).</summary>
    Local,
}

public enum ParticleBlend
{
    /// <summary>Normal transparency, sorted back to front: smoke, dust, debris.</summary>
    Alpha,
    /// <summary>Colors add up and glow: fire, sparks, magic.</summary>
    Additive,
}

public enum SheetAnimation
{
    /// <summary>Plays the sheet's frames over each particle's life (<see cref="ParticleSystem.SheetCycles"/> times).</summary>
    OverLifetime,
    /// <summary>Each particle shows one random frame (debris chips, leaves).</summary>
    RandomFrame,
}

/// <summary>One live particle. Position and velocity are in world space, or local space for <see cref="ParticleSpace.Local"/>.</summary>
public struct Particle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Age;
    public float Lifetime;
    public float Size;
    /// <summary>Radians, in the sprite's plane.</summary>
    public float Rotation;
    public float AngularVelocity;
    public int Frame;
}

/// <summary>
/// Emits 2D sprite particles into the 3D world: dust, sparks, smoke, fire, magic. Particles are textured quads that face
/// the camera (or lie on the ground) and can play a sprite sheet. They're drawn with instancing, sorted with other
/// particles, and hidden behind solid geometry.
/// </summary>
/// <remarks>
/// Plays in play mode (see <see cref="PlayOnStart"/>), and previews in the editor while the entity is selected.
/// For one-shot effects make a prefab with <see cref="Looping"/> off and <see cref="DestroyWhenDone"/> on, then
/// <c>Instantiate(HitEffect, position)</c>.
/// </remarks>
[ComponentMenu("Effects/Particle System")]
public sealed class ParticleSystem : Component, IRenderer, IHasBounds, IEditorPreview
{
    // ---------------------------------------------------------------- emission

    [Tooltip("Start emitting when play mode starts. Off: call Play() or Emit(n) from a script.")]
    public bool PlayOnStart = true;

    [Tooltip("Repeat every Duration seconds (Burst fires again each cycle). Off: emit for one Duration, then stop.")]
    public bool Looping = true;

    [Tooltip("Length of one emission cycle in seconds.")]
    [Range(0.05f, 30f)] public float Duration = 2f;

    [Tooltip("Particles per second while emitting.")]
    public float RateOverTime = 10f;

    [Tooltip("Particles per world unit the entity moves (footstep dust, trails).")]
    public float RateOverDistance;

    [Tooltip("Particles emitted at once at the start of each cycle (explosions, hits).")]
    public int Burst;

    [Range(1, 10000)] public int MaxParticles = 500;

    [Tooltip("In play mode, destroy the entity once it stopped emitting and every particle has died. For one-shot prefabs.")]
    public bool DestroyWhenDone;

    // ---------------------------------------------------------------- particles

    [Tooltip("Seconds each particle lives (random between min and max).")]
    public Vector2 Lifetime = new(1f, 1.5f);

    [Tooltip("Start speed in units per second (min, max), along the shape's direction.")]
    public Vector2 Speed = new(1f, 2f);

    [Tooltip("Start size in world units (min, max). Height of the quad; width follows the sheet frame's aspect.")]
    public Vector2 StartSize = new(0.2f, 0.3f);

    [Tooltip("Size at death, as a multiple of the start size (2 = grows to double, 0 = shrinks away).")]
    public float EndSize = 1f;

    [Tooltip("Start rotation in degrees (min, max).")]
    public Vector2 StartRotation;

    [Tooltip("Spin in degrees per second (min, max).")]
    public Vector2 RotationSpeed;

    [Tooltip("Downward acceleration in units/s². Negative makes particles rise (smoke, flames).")]
    public float Gravity;

    [Tooltip("Air resistance: how fast particles lose speed.")]
    [Range(0f, 10f)] public float Drag;

    [Tooltip("Color (and opacity) at birth, blended to End Color over the particle's life.")]
    public Color StartColor = Color.White;

    public Color EndColor = new(1f, 1f, 1f, 0f);

    [Tooltip("Fraction of the life spent fading in from transparent (soft smoke).")]
    [Range(0f, 1f)] public float FadeIn;

    // ---------------------------------------------------------------- shape

    public ParticleShape Shape = ParticleShape.Cone;

    [Tooltip("Radius of the sphere, hemisphere, circle or the cone's base.")]
    public float Radius = 0.1f;

    [Range(0f, 90f)] public float ConeAngle = 25f;

    public Vector3 BoxSize = Vector3.One;

    public ParticleSpace Space = ParticleSpace.World;

    // ---------------------------------------------------------------- look

    [Tooltip("Particle image or sprite sheet. Empty: a soft round dot.")]
    [Asset(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif")]
    public string Texture = "";

    public ParticleBlend Blend = ParticleBlend.Alpha;

    [Tooltip("Billboard: faces the camera. Ground: lies flat (rings, splats). Upright billboard: stands vertical.")]
    public SpriteFacing Facing = SpriteFacing.Billboard;

    [Tooltip("The texture is a grid of frames, read left to right, top to bottom.")]
    [Range(1, 16)] public int SheetColumns = 1;

    [Range(1, 16)] public int SheetRows = 1;

    public SheetAnimation SheetMode = SheetAnimation.OverLifetime;

    [Tooltip("How many times the frames play over one particle's life.")]
    public float SheetCycles = 1f;

    [Tooltip("Random seed. 0: different every time.")]
    public int Seed;

    // ---------------------------------------------------------------- runtime state

    Particle[] _particles = [];
    int _count;
    float _time, _emitDebt, _previewIdle;
    bool _emitting, _burstPending, _played;
    Vector3? _lastPosition;
    Random? _random;

    /// <summary>Live particles, for custom renderers or gameplay (e.g. counting sparks).</summary>
    public ReadOnlySpan<Particle> Particles => _particles.AsSpan(0, _count);

    public int ParticleCount => _count;

    /// <summary>True while new particles are being emitted.</summary>
    public bool IsEmitting => _emitting;

    /// <summary>True while emitting or while any particle is still alive.</summary>
    public bool IsAlive => _emitting || _count > 0;

    Random Rng => _random ??= Seed != 0 ? new Random(Seed) : new Random();

    // ---------------------------------------------------------------- control

    /// <summary>Starts (or restarts) emitting from the beginning of a cycle. Live particles are kept.</summary>
    public void Play()
    {
        _emitting = true;
        _played = true;
        _time = 0;
        _emitDebt = 0;
        _burstPending = true;
        _lastPosition = null;
    }

    /// <summary>Stops emitting; live particles finish their lives unless <paramref name="clear"/> is set.</summary>
    public void Stop(bool clear = false)
    {
        _emitting = false;
        if (clear) Clear();
    }

    /// <summary>Removes every live particle at once.</summary>
    public void Clear() => _count = 0;

    /// <summary>Emits <paramref name="count"/> particles now, playing or not (up to <see cref="MaxParticles"/>).</summary>
    public void Emit(int count)
    {
        EnsureCapacity();
        var world = Transform.WorldMatrix;
        var rotation = Transform.Rotation;
        for (int i = 0; i < count && _count < _particles.Length; i++)
            _particles[_count++] = Spawn(world, rotation);
        _played = true;
    }

    /// <summary>Advances the effect by <paramref name="dt"/> seconds: ages and moves particles, then emits new ones.</summary>
    public void Simulate(float dt)
    {
        if (dt <= 0) return;
        EnsureCapacity();

        float drag = 1f / (1f + Drag * dt);
        for (int i = 0; i < _count; i++)
        {
            ref var p = ref _particles[i];
            p.Age += dt;
            if (p.Age >= p.Lifetime)
            {
                _particles[i--] = _particles[--_count]; // swap-remove; order doesn't matter, the renderer sorts
                continue;
            }
            p.Velocity.Y -= Gravity * dt;
            p.Velocity *= drag;
            p.Position += p.Velocity * dt;
            p.Rotation += p.AngularVelocity * dt;
        }

        if (!_emitting) return;
        if (_burstPending)
        {
            _burstPending = false;
            if (Burst > 0) Emit(Burst);
        }

        _emitDebt += Math.Max(0f, RateOverTime) * dt;
        if (RateOverDistance > 0)
        {
            var position = Transform.Position;
            if (_lastPosition is { } last) _emitDebt += Vector3.Distance(position, last) * RateOverDistance;
            _lastPosition = position;
        }
        int due = (int)_emitDebt;
        _emitDebt -= due;
        if (due > 0) Emit(due);

        _time += dt;
        if (_time < Duration) return;
        if (Looping)
        {
            _time %= Math.Max(Duration, 0.0001f);
            _burstPending = true;
        }
        else _emitting = false;
    }

    /// <summary>
    /// Editor preview: simulates like play mode and restarts a finished one-shot effect after a short pause.
    /// The editor calls this every frame for the selected entity's particle systems.
    /// </summary>
    public void Preview(float dt)
    {
        if (!IsAlive)
        {
            _previewIdle += dt;
            if (_previewIdle < 0.4f && _played) return;
            _previewIdle = 0;
            Play();
        }
        Simulate(dt);
    }

    void IEditorPreview.StopPreview() => Stop(clear: true);

    // ---------------------------------------------------------------- lifecycle

    protected internal override void Start()
    {
        Clear(); // drop anything left over from an editor preview
        _emitting = false;
        _played = false;
        if (PlayOnStart) Play();
    }

    protected internal override void Update(GameTime time)
    {
        Simulate(time.DeltaTime);
        if (DestroyWhenDone && _played && !IsAlive) Destroy(Entity);
    }

    protected internal override void OnValidate()
    {
        _random = null; // a new seed takes effect
        EnsureCapacity();
    }

    void EnsureCapacity()
    {
        int max = Math.Clamp(MaxParticles, 1, 100_000);
        if (_particles.Length == max) return;
        var resized = new Particle[max];
        _count = Math.Min(_count, max);
        Array.Copy(_particles, resized, _count);
        _particles = resized;
    }

    // ---------------------------------------------------------------- spawning

    float Between(Vector2 range) => range.X + (range.Y - range.X) * Rng.NextSingle();

    Vector3 RandomDirection()
    {
        float z = Rng.NextSingle() * 2f - 1f;
        float a = Rng.NextSingle() * MathF.Tau;
        float r = MathF.Sqrt(Math.Max(0f, 1f - z * z));
        return new Vector3(r * MathF.Cos(a), z, r * MathF.Sin(a));
    }

    /// <summary>A start position and flight direction in local space, from <see cref="Shape"/>.</summary>
    internal (Vector3 Position, Vector3 Direction) SampleShape()
    {
        switch (Shape)
        {
            case ParticleShape.Sphere:
            case ParticleShape.Hemisphere:
            {
                var dir = RandomDirection();
                if (Shape == ParticleShape.Hemisphere) dir.Y = MathF.Abs(dir.Y);
                return (dir * (Radius * MathF.Cbrt(Rng.NextSingle())), dir);
            }
            case ParticleShape.Circle:
            {
                float a = Rng.NextSingle() * MathF.Tau;
                var dir = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                return (dir * (Radius * MathF.Sqrt(Rng.NextSingle())), dir);
            }
            case ParticleShape.Cone:
            {
                // Uniform over the cone's solid angle; the start point sits on the base disc in the same direction.
                float cosMax = MathF.Cos(Math.Clamp(ConeAngle, 0f, 90f) * MathF.PI / 180f);
                float cos = 1f - Rng.NextSingle() * (1f - cosMax);
                float sin = MathF.Sqrt(Math.Max(0f, 1f - cos * cos));
                float a = Rng.NextSingle() * MathF.Tau;
                var flat = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                return (flat * (Radius * MathF.Sqrt(Rng.NextSingle())), flat * sin + Vector3.UnitY * cos);
            }
            case ParticleShape.Box:
            {
                var p = new Vector3(Rng.NextSingle() - 0.5f, Rng.NextSingle() - 0.5f, Rng.NextSingle() - 0.5f) * BoxSize;
                return (p, Vector3.UnitY);
            }
            default:
                return (Vector3.Zero, RandomDirection());
        }
    }

    Particle Spawn(Matrix4x4 world, Quaternion rotation)
    {
        var (position, direction) = SampleShape();
        if (Space == ParticleSpace.World)
        {
            position = Vector3.Transform(position, world);
            direction = Vector3.Transform(direction, rotation);
        }
        const float deg = MathF.PI / 180f;
        int frames = Math.Max(1, SheetColumns) * Math.Max(1, SheetRows);
        return new Particle
        {
            Position = position,
            Velocity = direction * Between(Speed),
            Lifetime = Math.Max(0.01f, Between(Lifetime)),
            Size = Between(StartSize),
            Rotation = Between(StartRotation) * deg,
            AngularVelocity = Between(RotationSpeed) * deg,
            Frame = SheetMode == SheetAnimation.RandomFrame ? Rng.Next(frames) : 0,
        };
    }

    // ---------------------------------------------------------------- rendering

    static Color Lerp(Color a, Color b, float t) =>
        new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    public void Render(RenderContext ctx)
    {
        if (_count == 0) return;
        var feature = ctx.Feature<ParticleFeature>();
        var texture = ctx.Textures.Get(Texture) ?? feature.DefaultTexture;

        int cols = Math.Max(1, SheetColumns), rows = Math.Max(1, SheetRows), frames = cols * rows;
        float aspect = (texture.Width / (float)cols) / (texture.Height / (float)rows);
        var s = Transform.LossyScale;
        float scale = (MathF.Abs(s.X) + MathF.Abs(s.Y) + MathF.Abs(s.Z)) / 3f;
        bool local = Space == ParticleSpace.Local;
        var world = local ? Transform.WorldMatrix : Matrix4x4.Identity;

        foreach (ref readonly var p in Particles)
        {
            float t = p.Age / p.Lifetime;
            float size = p.Size * (1f + (EndSize - 1f) * t) * scale;
            if (size <= 0) continue;
            var color = Lerp(StartColor, EndColor, t);
            if (FadeIn > 0 && t < FadeIn) color = color with { A = color.A * (t / FadeIn) };
            if (color.A <= 0.001f) continue;

            int frame = SheetMode == SheetAnimation.OverLifetime
                ? Math.Min((int)(t * SheetCycles * frames) % frames, frames - 1)
                : p.Frame % frames;
            int col = frame % cols, row = frame / cols;
            var uv = new Vector4((float)col / cols, (float)row / rows, (float)(col + 1) / cols, (float)(row + 1) / rows);

            var position = local ? Vector3.Transform(p.Position, world) : p.Position;
            feature.Add(texture, Blend, position, new Vector2(size * aspect, size), p.Rotation, color, uv, Facing);
        }
    }

    public Bounds? GetBounds()
    {
        float r = Shape switch
        {
            ParticleShape.Box => Math.Max(BoxSize.X, Math.Max(BoxSize.Y, BoxSize.Z)) * 0.5f,
            ParticleShape.Point => 0f,
            _ => Radius,
        };
        var half = new Vector3(Math.Max(r, 0.25f));
        var p = Transform.Position;
        return new Bounds(p - half, p + half);
    }
}
