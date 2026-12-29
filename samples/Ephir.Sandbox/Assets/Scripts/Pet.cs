using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Navigation;

namespace Ephir.Sandbox;

/// <summary>A slime that follows the hero around obstacles. If the hero climbs a block, it waits as close as it can get.</summary>
[ComponentMenu("Town/Pet")]
public sealed class Pet : Component
{
    [Tooltip("Who to follow. Empty: the entity with the Hero Controller.")] public Entity? Owner;
    [Range(0.5f, 5f)] public float FollowDistance = 1.3f;
    [Tooltip("Child with the sprite and its animator.")] public Entity? Body;

    NavAgent? _agent;
    SpriteRenderer? _sprite;
    SpriteAnimator? _animator;

    protected override void Start()
    {
        _agent = GetComponent<NavAgent>();
        _sprite = Body?.GetComponent<SpriteRenderer>();
        _animator = Body?.GetComponent<SpriteAnimator>();
        if (_animator is not null) _animator.Event += name => { if (name == "Hop") PlaySound("Sounds/slime_hop.wav", 0.45f, pitchVariation: 0.12f); };
        Refollow();
    }

    /// <summary>Starts following the owner again (after a teleport or a scene change, the old path is stale).</summary>
    public void Refollow()
    {
        _agent ??= GetComponent<NavAgent>();
        _agent?.Stop();
        var owner = Owner ?? Scene.FindComponents<HeroController>().FirstOrDefault()?.Entity;
        if (owner is not null) _agent?.Follow(owner, FollowDistance);
    }

    protected override void Update(GameTime time)
    {
        if (_agent is null) return;
        var velocity = _agent.Velocity;
        _animator?.SetFloat("Speed", velocity.Length());
        if (_sprite is not null && MainCamera is { } cam && MathF.Abs(Vector3.Dot(velocity, cam.Right)) > 0.05f)
            _sprite.FlipX = Vector3.Dot(velocity, cam.Right) < 0;
    }
}
