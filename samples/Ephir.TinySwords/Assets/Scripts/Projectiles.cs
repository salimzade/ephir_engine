using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>Flies at a goblin and turns with it.</summary>
[ComponentMenu("Tiny Swords/Arrow")]
public sealed class Arrow : Component
{
    [Range(2f, 40f)] public float Speed = 15f;

    Health? _target;
    float _damage;
    Vector2 _goal;

    public void Shoot(Health target, float damage)
    {
        (_target, _damage, _goal) = (target, damage, target.Center);
        Turn(_goal - Transform.Position.Xy());
    }

    protected override void Update(GameTime time)
    {
        if (_target is { IsDead: false, Entity.IsDestroyed: false }) _goal = _target.Center;
        var here = Transform.Position.Xy();
        var d = _goal - here;
        float step = Speed * time.DeltaTime;
        if (d.Length() <= step + 0.05f)
        {
            if (_target is { IsDead: false, Entity.IsDestroyed: false })
            {
                _target.Damage(_damage, here);
                PlaySound("Sounds/hit.wav", 0.35f, 0.15f);
            }
            Destroy(Entity);
            return;
        }
        Turn(d);
        Transform.Position = new Vector3(here + Vector2.Normalize(d) * step, 4f);
    }

    void Turn(Vector2 d) => Transform.LocalEulerAngles = new Vector3(0, 0, MathF.Atan2(d.Y, d.X) * 180f / MathF.PI);
}

/// <summary>Flies in an arc, lies there for a moment, and blows up. Quick heroes get away.</summary>
[ComponentMenu("Tiny Swords/Dynamite")]
public sealed class Dynamite : Component
{
    [Range(0.1f, 3f)] public float FlightTime = 0.75f;
    [Range(0f, 3f)] public float FuseTime = 0.35f;
    [Range(0f, 4f)] public float ArcHeight = 1.4f;
    public Prefab? Explosion = new("Prefabs/Explosion.prefab");

    Vector2 _from, _to;
    float _time, _damage;

    public void Throw(Vector2 to, float damage) => (_from, _to, _damage) = (Transform.Position.Xy(), to, damage);

    protected override void Update(GameTime time)
    {
        _time += time.DeltaTime;
        float t = MathF.Min(1, _time / FlightTime);
        var ground = Vector2.Lerp(_from, _to, t);
        Transform.Position = new Vector3(ground + new Vector2(0, 4 * ArcHeight * t * (1 - t)), Flat.Depth(ground.Y) + 0.1f);
        if (t < 1) Transform.LocalEulerAngles = new Vector3(0, 0, _time * 700f);
        if (_time < FlightTime + FuseTime) return;
        Destroy(Entity);
        if (Explosion is null) return;
        var blast = Instantiate(Explosion, Flat.At(_to, 0.3f));
        blast.Transform.LocalScale *= 0.7f;
        blast.GetComponent<Explosion>()?.Go(_damage, 0.7f);
    }
}

/// <summary>Hurts everyone around it, goblins too.</summary>
[ComponentMenu("Tiny Swords/Explosion")]
public sealed class Explosion : Component
{
    [Range(0.5f, 6f)] public float Radius = 1.7f;

    public void Go(float damage, float scale = 1f)
    {
        var here = Transform.Position.Xy();
        float radius = Radius * scale;
        foreach (var other in Scene.FindComponents<Health>().ToArray())
        {
            if (other.IsDead || !other.IsActive) continue;
            var castle = other.GetComponent<Castle>();
            float distance = castle?.DistanceTo(here) ?? Vector2.Distance(other.Transform.Position.Xy(), here);
            if (distance <= radius) other.Damage(damage, here);
        }
        PlaySound("Sounds/explosion.wav", scale, 0.12f);
        ShakeCamera(0.45f * scale);
    }
}
