using System.Numerics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes;

/// <summary>A ready look for a <see cref="ParticleSystem"/>: what it is for and the settings it gives.</summary>
public sealed record ParticlePreset(string Name, string Description, Action<ParticleSystem> Apply);

/// <summary>What kind of fire <see cref="ParticlePresets.CreateFire"/> makes.</summary>
public enum FireKind
{
    /// <summary>A flame of a hand's size with smoke, embers and a flickering light: torches, braziers.</summary>
    Torch,
    /// <summary>A big fire on the ground with smoke, rising embers and a strong warm light.</summary>
    Campfire,
    /// <summary>A small, calm flame with a dim light.</summary>
    Candle,
}

/// <summary>
/// Ready particle effects (fire, smoke, embers, magic) and whole fires with a flickering light. All use the built-in images
/// (<see cref="ParticleImage"/>), so they need no files, and they stay cheap: a few dozen particles each.
/// </summary>
public static class ParticlePresets
{
    static readonly Gradient FlameColors = new([
        new(0.00f, new Color(1.0f, 0.8f, 0.45f, 0f)),
        new(0.10f, new Color(1.9f, 0.9f, 0.3f, 0.85f)),   // bright core, over 1 so that Bloom catches it
        new(0.40f, new Color(1.6f, 0.45f, 0.08f, 0.7f)),
        new(0.75f, new Color(0.9f, 0.18f, 0.03f, 0.3f)),
        new(1.00f, new Color(0.4f, 0.08f, 0.02f, 0f)),
    ]);

    static readonly Gradient SmokeColors = new([
        new(0.0f, new Color(0.18f, 0.16f, 0.15f, 0f)),
        new(0.2f, new Color(0.16f, 0.15f, 0.14f, 0.32f)),
        new(1.0f, new Color(0.22f, 0.21f, 0.2f, 0f)),
    ]);

    static readonly Gradient EmberColors = new([
        new(0.0f, new Color(2.2f, 1.3f, 0.5f, 1f)),
        new(0.6f, new Color(1.6f, 0.5f, 0.1f, 0.9f)),
        new(1.0f, new Color(0.6f, 0.1f, 0.0f, 0f)),
    ]);

    public static IReadOnlyList<ParticlePreset> All { get; } =
    [
        new("Torch Flame", "A hand-sized licking flame: torches, braziers, lanterns", p => Flame(p, 1f)),
        new("Campfire Flame", "A big fire on the ground", p =>
        {
            Flame(p, 2.6f);
            p.RateOverTime = 45;
            p.Radius = 0.35f;
        }),
        new("Candle Flame", "A small calm flame", p =>
        {
            Flame(p, 0.3f);
            p.RateOverTime = 14;
            p.Turbulence = 0.6f;
            p.ConeAngle = 2;
        }),
        new("Smoke", "Slow dark smoke that rises, spreads and curls", p => Smoke(p, 1f)),
        new("Embers", "Glowing sparks that rise from a fire and drift", p => Embers(p, 1f)),
        new("Sparks", "A burst of sparks that fall and bounce: hits, welding", p =>
        {
            Reset(p);
            p.Image = ParticleImage.Spark;
            p.Blend = ParticleBlend.Additive;
            p.Looping = false;
            p.RateOverTime = 0;
            p.Burst = 30;
            p.Shape = ParticleShape.Hemisphere;
            p.Radius = 0.05f;
            p.Speed = new(2f, 5f);
            p.Lifetime = new(0.4f, 0.9f);
            p.StartSize = new(0.03f, 0.06f);
            p.EndSize = 0.3f;
            p.Gravity = 9.8f;
            p.Collide = true;
            p.Bounce = 0.35f;
            p.ColorOverLife = EmberColors;
        }),
        new("Magic", "Soft glowing motes that swirl: spells, portals, pickups", p =>
        {
            Reset(p);
            p.Image = ParticleImage.SoftDot;
            p.Blend = ParticleBlend.Additive;
            p.RateOverTime = 25;
            p.Shape = ParticleShape.Sphere;
            p.Radius = 0.4f;
            p.Speed = new(0.05f, 0.2f);
            p.Lifetime = new(1f, 2f);
            p.StartSize = new(0.06f, 0.14f);
            p.EndSize = 0f;
            p.Turbulence = 1.5f;
            p.TurbulenceScale = 0.4f;
            p.Drag = 1f;
            p.ColorOverLife = new Gradient([new(0f, new Color(0.6f, 0.4f, 2f, 0f)), new(0.2f, new Color(0.7f, 0.5f, 2f, 1f)), new(1f, new Color(0.3f, 0.6f, 1.5f, 0f))]);
        }),
    ];

    /// <summary>Gives a particle system the look of the preset named so (case ignored). False when there is none.</summary>
    public static bool Apply(ParticleSystem system, string name)
    {
        if (All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } preset) return false;
        preset.Apply(system);
        return true;
    }

    /// <summary>
    /// A whole fire: flames, smoke, embers and a flickering point light, as one entity with children. Place it where the
    /// flame starts (the top of a torch, the middle of a fire pit).
    /// </summary>
    public static Entity CreateFire(Scene scene, FireKind kind, Entity? parent = null)
    {
        float size = kind switch { FireKind.Campfire => 2.6f, FireKind.Candle => 0.3f, _ => 1f };
        var fire = scene.CreateEntity(kind switch { FireKind.Campfire => "Campfire", FireKind.Candle => "Candle Flame", _ => "Torch Fire" }, parent);
        var flames = fire.AddComponent<ParticleSystem>();
        All.First(p => p.Name == kind switch { FireKind.Campfire => "Campfire Flame", FireKind.Candle => "Candle Flame", _ => "Torch Flame" }).Apply(flames);

        if (kind != FireKind.Candle)
        {
            var smoke = scene.CreateEntity("Smoke", fire);
            smoke.Transform.LocalPosition = new Vector3(0, 0.35f * size, 0);
            Smoke(smoke.AddComponent<ParticleSystem>(), size);
            var embers = scene.CreateEntity("Embers", fire);
            Embers(embers.AddComponent<ParticleSystem>(), size);
        }

        var glow = scene.CreateEntity("Light", fire);
        glow.Transform.LocalPosition = new Vector3(0, 0.2f * size, 0);
        var light = glow.AddComponent<Light>();
        light.Type = LightType.Point;
        light.Color = new Color(1f, 0.6f, 0.28f);
        light.Intensity = kind switch { FireKind.Campfire => 4f, FireKind.Candle => 0.8f, _ => 3f };
        light.Range = kind switch { FireKind.Campfire => 12f, FireKind.Candle => 3f, _ => 9f };
        light.Shadows = kind != FireKind.Candle;
        light.Baking = LightBaking.Realtime; // it flickers
        var flicker = glow.AddComponent<LightFlicker>();
        flicker.Amount = kind == FireKind.Candle ? 0.2f : 0.3f;
        flicker.Speed = kind switch { FireKind.Campfire => 5f, FireKind.Candle => 10f, _ => 8f };
        // No Wander: a light with shadows that moves redraws them every frame.
        return fire;
    }

    /// <summary>Back to the component's defaults, so that a preset never keeps settings of another.</summary>
    static void Reset(ParticleSystem p)
    {
        var fresh = new ParticleSystem();
        foreach (var m in Members.Of(typeof(ParticleSystem)))
            if (m.Name is not (nameof(Component.Enabled) or nameof(ParticleSystem.EmitOnDeath) or nameof(ParticleSystem.EmitOnHit) or nameof(ParticleSystem.Seed)))
                m.SetValue(p, m.GetValue(fresh));
    }

    static void Flame(ParticleSystem p, float size)
    {
        Reset(p);
        p.Image = ParticleImage.Flame;
        p.Blend = ParticleBlend.Additive;
        p.Softness = 0.08f * size;
        p.Facing = Render2D.SpriteFacing.UprightBillboard;
        p.RateOverTime = 28;
        p.MaxParticles = 120;
        p.Shape = ParticleShape.Cone;
        p.Radius = 0.06f * size;
        p.ConeAngle = 6;
        p.Speed = new(0.25f * size, 0.5f * size);
        p.Gravity = -1.2f * size; // flames rise faster and faster
        p.Drag = 1.5f;
        p.Lifetime = new(0.35f, 0.6f);
        p.StartSize = new(0.24f * size, 0.36f * size);
        p.SizeOverLife = new Curve([new(0f, 0.6f), new(0.25f, 1f), new(1f, 0.25f)], smooth: true);
        p.StartRotation = new(-8f, 8f);
        p.ColorOverLife = FlameColors;
        p.Turbulence = 2.5f;
        p.TurbulenceScale = 0.12f * size;
        p.TurbulenceSpeed = 3f;
    }

    static void Smoke(ParticleSystem p, float size)
    {
        Reset(p);
        p.Image = ParticleImage.Smoke;
        p.Blend = ParticleBlend.Alpha;
        p.Softness = 0.3f;
        p.RateOverTime = 6 * MathF.Sqrt(size);
        p.MaxParticles = 80;
        p.Shape = ParticleShape.Cone;
        p.Radius = 0.08f * size;
        p.ConeAngle = 10;
        p.Speed = new(0.3f * size, 0.5f * size);
        p.Gravity = -0.25f;
        p.Drag = 0.6f;
        p.Lifetime = new(2f, 3.2f);
        p.StartSize = new(0.2f * size, 0.35f * size);
        p.EndSize = 3.5f;
        p.StartRotation = new(0f, 360f);
        p.RotationSpeed = new(-25f, 25f);
        p.ColorOverLife = SmokeColors;
        p.Turbulence = 0.5f;
        p.TurbulenceScale = 0.6f * size;
        p.TurbulenceSpeed = 0.6f;
    }

    static void Embers(ParticleSystem p, float size)
    {
        Reset(p);
        p.Image = ParticleImage.Spark;
        p.Blend = ParticleBlend.Additive;
        p.RateOverTime = 3 * size;
        p.MaxParticles = 40;
        p.Shape = ParticleShape.Cone;
        p.Radius = 0.08f * size;
        p.ConeAngle = 20;
        p.Speed = new(0.4f * size, 1f * size);
        p.Gravity = -0.4f;
        p.Drag = 0.8f;
        p.Lifetime = new(0.8f, 1.8f);
        p.StartSize = new(0.025f, 0.045f);
        p.EndSize = 0.4f;
        p.ColorOverLife = EmberColors;
        p.Turbulence = 2f;
        p.TurbulenceScale = 0.25f;
        p.TurbulenceSpeed = 1.5f;
    }
}
