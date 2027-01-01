using System.Numerics;

namespace Ephir.Scenes.Components;

/// <summary>
/// Makes the <see cref="Light"/> on this entity waver like a flame: its brightness rises and falls at random, smoothly, and
/// it can wander a little so that shadows quiver. For torches, candles and campfires. Plays in play mode; the light's
/// own Intensity and position are where it wavers around.
/// </summary>
[ComponentMenu("Effects/Light Flicker")]
public sealed class LightFlicker : Component
{
    [Tooltip("How much the brightness wavers: 0 steady, 0.3 a torch, 0.6 a guttering candle.")]
    [Range(0f, 1f)] public float Amount = 0.3f;

    [Tooltip("How fast it wavers: 2 a slow campfire glow, 8 a torch, 15 a nervous candle.")]
    [Range(0.1f, 30f)] public float Speed = 8f;

    [Tooltip("How far the light drifts about in world units, so that the shadows it throws quiver. 0: it stays. A light with shadows that moves draws its shadows again every frame: it costs.")]
    [Range(0f, 0.5f)] public float Wander;

    [Tooltip("Random seed. 0: different for every light, so a row of torches doesn't flicker in step.")]
    public int Seed;

    Light? _light;
    float _baseIntensity, _time, _offset;
    Vector3 _basePosition;
    bool _started;

    protected internal override void Start()
    {
        _light = GetComponent<Light>();
        if (_light is not null) _baseIntensity = _light.Intensity;
        _basePosition = Transform.LocalPosition;
        _offset = Seed != 0 ? Seed * 7.31f : Random.Shared.NextSingle() * 1000f;
        _started = true;
    }

    protected internal override void Update(GameTime time)
    {
        if (!_started) return;
        _time += time.DeltaTime * Speed;
        if (_light is not null) _light.Intensity = _baseIntensity * Brightness(_time + _offset, Amount);
        if (Wander > 0)
            Transform.LocalPosition = _basePosition + Wander * new Vector3(
                Noise(_time * 0.7f + _offset + 11f) * 2f - 1f, Noise(_time * 0.6f + _offset + 23f) * 2f - 1f, Noise(_time * 0.7f + _offset + 37f) * 2f - 1f);
    }

    protected internal override void OnDestroy()
    {
        if (!_started) return;
        if (_light is not null) _light.Intensity = _baseIntensity;
        if (Wander > 0) Transform.LocalPosition = _basePosition;
    }

    /// <summary>A multiplier of the brightness around 1: mostly gentle waves, now and then a short dip, as flames do.</summary>
    internal static float Brightness(float t, float amount)
    {
        float wave = Noise(t) * 0.6f + Noise(t * 2.7f + 5f) * 0.3f + Noise(t * 6.1f + 9f) * 0.1f; // 0..1
        return MathF.Max(0f, 1f + amount * (wave * 2f - 1f));
    }

    /// <summary>Smooth 1D value noise in 0..1.</summary>
    internal static float Noise(float x)
    {
        int i = (int)MathF.Floor(x);
        float f = x - i;
        f = f * f * (3 - 2 * f);
        return Hash(i) + (Hash(i + 1) - Hash(i)) * f;
    }

    static float Hash(int i)
    {
        uint h = (uint)i * 2654435761u;
        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return (h & 0xffffff) / (float)0xffffff;
    }
}
