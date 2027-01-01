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

/// <summary>A built-in particle image, used when <see cref="ParticleSystem.Texture"/> is empty. Made in code: no files.</summary>
public enum ParticleImage
{
    /// <summary>A soft round dot: dust, magic, glow.</summary>
    SoftDot,
    /// <summary>A tongue of flame, round below and pointed above: fire, torches, candles.</summary>
    Flame,
    /// <summary>A soft, uneven puff: smoke, steam, clouds.</summary>
    Smoke,
    /// <summary>A small hard point with a glow: sparks, embers.</summary>
    Spark,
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

    [Tooltip("Size over the particle's life, as a multiple of the start size. Replaces End Size.")]
    public Curve? SizeOverLife;

    [Tooltip("Start rotation in degrees (min, max).")]
    public Vector2 StartRotation;

    [Tooltip("Spin in degrees per second (min, max).")]
    public Vector2 RotationSpeed;

    [Tooltip("Downward acceleration in units/s². Negative makes particles rise (smoke, flames).")]
    public float Gravity;

    [Tooltip("Air resistance: how fast particles lose speed.")]
    [Range(0f, 10f)] public float Drag;

    [Tooltip("Multiplies the particle's movement over its life (1 = as is, 0 = standing still).")]
    public Curve? SpeedOverLife;

    [Tooltip("A swirling push in units/s², different in every spot and changing over time: flames lick, smoke curls, embers drift. 0: off.")]
    public float Turbulence;

    [Tooltip("Size of the swirls in world units: small for flickering flames, large for slow smoke.")]
    public float TurbulenceScale = 0.5f;

    [Tooltip("How fast the swirls change.")]
    public float TurbulenceSpeed = 1f;

    [Tooltip("Color (and opacity) at birth, blended to End Color over the particle's life.")]
    public Color StartColor = Color.White;

    public Color EndColor = new(1f, 1f, 1f, 0f);

    [Tooltip("Color and opacity over the particle's life. Replaces Start Color and End Color.")]
    public Gradient? ColorOverLife;

    [Tooltip("Fraction of the life spent fading in from transparent (soft smoke).")]
    [Range(0f, 1f)] public float FadeIn;

    // ---------------------------------------------------------------- shape

    public ParticleShape Shape = ParticleShape.Cone;

    [Tooltip("Radius of the sphere, hemisphere, circle or the cone's base.")]
    public float Radius = 0.1f;

    [Range(0f, 90f)] public float ConeAngle = 25f;

    public Vector3 BoxSize = Vector3.One;

    public ParticleSpace Space = ParticleSpace.World;

    // ---------------------------------------------------------------- collisions and sub-emitters

    [Tooltip("Bounce off colliders (not triggers). Costs a raycast per particle and frame.")]
    public bool Collide;

    [Tooltip("Speed kept when bouncing: 0 = stays on the surface, 1 = bounces back at full speed.")]
    [Range(0f, 1f)] public float Bounce = 0.4f;

    [Tooltip("Speed along the surface lost at each bounce, and while lying on it.")]
    [Range(0f, 1f)] public float SurfaceFriction = 0.3f;

    [Tooltip("Share of its lifetime a particle loses at each bounce. 1 = dies on contact (rain, bullets).")]
    [Range(0f, 1f)] public float LifeLostOnHit;

    [Tooltip("An entity (usually a child) whose Particle System emits its Burst where a particle dies: sparks, splashes.")]
    public Entity? EmitOnDeath;

    [Tooltip("An entity (usually a child) whose Particle System emits its Burst where a particle hits something. Needs Collide.")]
    public Entity? EmitOnHit;

    [Tooltip("Share of the particle's velocity passed on to the particles emitted on its death or hit.")]
    [Range(0f, 1f)] public float InheritVelocity;

    // ---------------------------------------------------------------- look

    [Tooltip("Particle image or sprite sheet. Empty: the built-in Image.")]
    [Asset(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif")]
    public string Texture = "";

    [Tooltip("A built-in image, for when no Texture is set: Soft Dot, Flame, Smoke or Spark.")]
    [VisibleIf(nameof(Texture), "")]
    public ParticleImage Image = ParticleImage.SoftDot;

    public ParticleBlend Blend = ParticleBlend.Alpha;

    [Tooltip("Fade out within this distance (world units) in front of solid things, so smoke doesn't end in a hard line. 0: off.")]
    [Range(0f, 2f)] public float Softness;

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
    float _time, _emitDebt, _previewIdle, _swirlTime;
    bool _emitting, _burstPending, _played;
    bool _isSubEmitter, _previewDriven;
    Vector3? _lastPosition;
    Random? _random;

    /// <summary>Live particles, for custom renderers or gameplay (e.g. counting sparks).</summary>
    public ReadOnlySpan<Particle> Particles => _particles.AsSpan(0, _count);

    public int ParticleCount => _count;

    /// <summary>True while new particles are being emitted.</summary>
    public bool IsEmitting => _emitting;

    /// <summary>True while emitting or while any particle is still alive.</summary>
    public bool IsAlive => _emitting || _count > 0;

    /// <summary>Like <see cref="IsAlive"/>, including the systems this one emits from when particles die or hit.</summary>
    bool IsEffectAlive => IsAlive || SubEmitter(EmitOnDeath) is { IsAlive: true } || SubEmitter(EmitOnHit) is { IsAlive: true };

    ParticleSystem? SubEmitter(Entity? entity) =>
        entity is { IsDestroyed: false } && entity.GetComponent<ParticleSystem>() is { } ps && ps != this ? ps : null;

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

    /// <summary>
    /// Emits <paramref name="count"/> particles as if the entity stood at <paramref name="position"/> (world space),
    /// each with <paramref name="extraVelocity"/> added.
    /// </summary>
    public void EmitAt(Vector3 position, int count, Vector3 extraVelocity = default)
    {
        int first = _count;
        Emit(count);
        var offset = position - Transform.Position;
        if (Space == ParticleSpace.Local)
        {
            if (!Matrix4x4.Invert(Transform.WorldMatrix, out var inverse)) return;
            offset = Vector3.TransformNormal(offset, inverse);
            extraVelocity = Vector3.Transform(extraVelocity, Quaternion.Inverse(Transform.Rotation));
        }
        for (int i = first; i < _count; i++)
        {
            _particles[i].Position += offset;
            _particles[i].Velocity += extraVelocity;
        }
    }

    /// <summary>Advances the effect by <paramref name="dt"/> seconds: ages and moves particles, then emits new ones.</summary>
    public void Simulate(float dt)
    {
        if (dt <= 0) return;
        EnsureCapacity();

        var onDeath = SubEmitter(EmitOnDeath);
        var onHit = SubEmitter(EmitOnHit);
        onDeath?.BecomeSubEmitter();
        onHit?.BecomeSubEmitter();
        if (Collide && _count > 0)
        {
            using var _ = Scene.Physics.BeginQueries(); // one snapshot of the scene for all rays
            Advance(dt, onDeath, onHit);
        }
        else Advance(dt, onDeath, onHit);
        EmitDue(dt);
    }

    /// <summary>A system other particles emit from doesn't play on its own.</summary>
    void BecomeSubEmitter()
    {
        if (_isSubEmitter) return;
        _isSubEmitter = true;
        Stop(clear: true);
    }

    void Advance(float dt, ParticleSystem? onDeath, ParticleSystem? onHit)
    {
        float drag = 1f / (1f + Drag * dt);
        _swirlTime += dt * TurbulenceSpeed;
        float swirl = Turbulence * dt, frequency = 1f / MathF.Max(TurbulenceScale, 0.01f);
        for (int i = 0; i < _count; i++)
        {
            ref var p = ref _particles[i];
            p.Age += dt;
            if (p.Age < p.Lifetime)
            {
                p.Velocity.Y -= Gravity * dt;
                if (swirl != 0) p.Velocity += Swirl(p.Position * frequency, _swirlTime + p.Lifetime * 17.3f) * swirl;
                p.Velocity *= drag;
                var step = p.Velocity * dt;
                if (SpeedOverLife is { } speed) step *= speed.Evaluate(p.Age / p.Lifetime);
                if (Collide) MoveAndBounce(ref p, step, dt, onHit);
                else p.Position += step;
                p.Rotation += p.AngularVelocity * dt;
            }
            if (p.Age < p.Lifetime) continue;
            var dead = p;
            _particles[i--] = _particles[--_count]; // swap-remove; order doesn't matter, the renderer sorts
            if (onDeath is { IsActive: true }) EmitFrom(onDeath, ToWorld(dead.Position), VelocityToWorld(dead.Velocity));
        }
    }

    /// <summary>
    /// A smooth flow of about unit strength that changes with <paramref name="t"/>. Each part of it doesn't depend on its
    /// own axis, so nothing gathers in one spot or thins out (no sinks, no sources): it only stirs.
    /// </summary>
    internal static Vector3 Swirl(Vector3 p, float t) => new(
        MathF.Sin(p.Y * 1.00f + t * 1.31f + 1.7f) * 0.6f + MathF.Sin(p.Z * 2.13f - t * 0.93f) * 0.4f,
        MathF.Sin(p.Z * 1.07f + t * 1.13f + 4.1f) * 0.6f + MathF.Sin(p.X * 2.31f + t * 0.71f) * 0.4f,
        MathF.Sin(p.X * 0.97f + t * 1.71f + 2.3f) * 0.6f + MathF.Sin(p.Y * 2.53f - t * 1.19f) * 0.4f);

    Vector3 ToWorld(Vector3 position) => Space == ParticleSpace.Local ? Vector3.Transform(position, Transform.WorldMatrix) : position;
    Vector3 VelocityToWorld(Vector3 v) => Space == ParticleSpace.Local ? Vector3.Transform(v, Transform.Rotation) : v;

    void EmitFrom(ParticleSystem system, Vector3 position, Vector3 velocity) =>
        system.EmitAt(position, Math.Max(1, system.Burst), velocity * InheritVelocity);

    /// <summary>Moves a particle by <paramref name="step"/>, bouncing off the first collider on the way.</summary>
    void MoveAndBounce(ref Particle p, Vector3 step, float dt, ParticleSystem? onHit)
    {
        bool local = Space == ParticleSpace.Local;
        var from = ToWorld(p.Position);
        var move = local ? Vector3.TransformNormal(step, Transform.WorldMatrix) : step;
        float distance = move.Length();
        float radius = SizeOf(p, p.Age / p.Lifetime) * WorldScale() * 0.25f; // images rarely fill their quad
        // A hit at no distance means the particle started inside something: let it fly out.
        if (distance < 1e-6f || !Scene.Physics.Raycast(from, move, out var hit, distance + radius) || hit.Distance < 1e-4f)
        {
            p.Position += step;
            return;
        }

        var position = hit.Point + hit.Normal * radius;
        var velocity = VelocityToWorld(p.Velocity);
        float into = -Vector3.Dot(velocity, hit.Normal);
        var along = velocity + hit.Normal * into;
        if (into > MathF.Max(0.3f, MathF.Abs(Gravity) * dt * 1.5f))
        {
            velocity = along * (1f - SurfaceFriction) + hit.Normal * (into * Bounce);
            p.AngularVelocity *= 1f - SurfaceFriction;
            p.Age += p.Lifetime * LifeLostOnHit;
            if (onHit is { IsActive: true }) EmitFrom(onHit, position, velocity);
        }
        else
        {
            // Lying on the surface: only gravity presses it down.
            float slow = MathF.Exp(-10f * SurfaceFriction * dt);
            velocity = along * slow;
            p.AngularVelocity *= slow;
            // Slide, but not into the next collider: from inside it the particle would fall through the floor.
            var slide = velocity * dt;
            float length = slide.Length();
            if (length > 1e-6f)
            {
                if (Scene.Physics.Raycast(position, slide, out var wall, length + radius))
                    velocity -= wall.Normal * MathF.Min(0f, Vector3.Dot(velocity, wall.Normal));
                else position += slide;
            }
            if (LifeLostOnHit >= 1f) p.Age = p.Lifetime;
        }

        if (local)
        {
            if (!Matrix4x4.Invert(Transform.WorldMatrix, out var inverse)) return;
            position = Vector3.Transform(position, inverse);
            velocity = Vector3.Transform(velocity, Quaternion.Inverse(Transform.Rotation));
        }
        p.Position = position;
        p.Velocity = velocity;
    }

    void EmitDue(float dt)
    {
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
        // The parent system comes first and decides when this one emits. Selected on its own, it plays by itself.
        SubEmitter(EmitOnDeath)?.DriveNextPreview();
        SubEmitter(EmitOnHit)?.DriveNextPreview();
        if (_previewDriven)
        {
            _previewDriven = false;
            Simulate(dt);
            return;
        }
        if (!IsEffectAlive)
        {
            _previewIdle += dt;
            if (_previewIdle < 0.4f && _played) return;
            _previewIdle = 0;
            Play();
        }
        Simulate(dt);
    }

    void DriveNextPreview() => _previewDriven = true;

    void IEditorPreview.StopPreview()
    {
        Stop(clear: true);
        _isSubEmitter = _previewDriven = false;
    }

    // ---------------------------------------------------------------- lifecycle

    protected internal override void Start()
    {
        Clear(); // drop anything left over from an editor preview
        _emitting = false;
        _played = false;
        SubEmitter(EmitOnDeath)?.BecomeSubEmitter();
        SubEmitter(EmitOnHit)?.BecomeSubEmitter();
        if (PlayOnStart && !_isSubEmitter) Play();
    }

    protected internal override void Update(GameTime time)
    {
        Simulate(time.DeltaTime);
        if (DestroyWhenDone && !_isSubEmitter && _played && !IsEffectAlive) Destroy(Entity);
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

    /// <summary>A particle's height at <paramref name="t"/> of its life, before the entity's scale.</summary>
    float SizeOf(in Particle p, float t) => p.Size * (SizeOverLife?.Evaluate(t) ?? 1f + (EndSize - 1f) * t);

    float WorldScale()
    {
        var s = Transform.LossyScale;
        return (MathF.Abs(s.X) + MathF.Abs(s.Y) + MathF.Abs(s.Z)) / 3f;
    }

    public void Render(RenderContext ctx)
    {
        if (_count == 0) return;
        var feature = ctx.Feature<ParticleFeature>();
        var texture = (Texture.Length > 0 ? ctx.Textures.Get(Texture) : null) ?? feature.BuiltIn(Image);

        int cols = Math.Max(1, SheetColumns), rows = Math.Max(1, SheetRows), frames = cols * rows;
        float aspect = (texture.Width / (float)cols) / (texture.Height / (float)rows);
        float scale = WorldScale();
        bool local = Space == ParticleSpace.Local;
        var world = local ? Transform.WorldMatrix : Matrix4x4.Identity;

        foreach (ref readonly var p in Particles)
        {
            float t = p.Age / p.Lifetime;
            float size = SizeOf(p, t) * scale;
            if (size <= 0) continue;
            var color = ColorOverLife?.Evaluate(t) ?? Gradient.Lerp(StartColor, EndColor, t);
            if (FadeIn > 0 && t < FadeIn) color = color with { A = color.A * (t / FadeIn) };
            if (color.A <= 0.001f) continue;

            int frame = SheetMode == SheetAnimation.OverLifetime
                ? Math.Min((int)(t * SheetCycles * frames) % frames, frames - 1)
                : p.Frame % frames;
            int col = frame % cols, row = frame / cols;
            var uv = new Vector4((float)col / cols, (float)row / rows, (float)(col + 1) / cols, (float)(row + 1) / rows);

            var position = local ? Vector3.Transform(p.Position, world) : p.Position;
            feature.Add(texture, Blend, position, new Vector2(size * aspect, size), p.Rotation, color, uv, Facing, Softness);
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
